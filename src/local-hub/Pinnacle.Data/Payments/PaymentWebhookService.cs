/*
 * Copyright (c) 2026 PINNACLE Software Technologies Pvt. Ltd. All Rights Reserved.
 * Proprietary and Confidential. This software, including its native executables, source code, database schemas,
 * Protobuf protocols, hardware driver abstractions, UI/UX designs, icons, documentation, and cryptographic
 * licensing mechanisms ("PINNACLE Platform"), is protected under applicable national copyright laws (including the
 * Indian Copyright Act, 1957, the U.S. Copyright Act / DMCA, and international treaties under the Berne
 * Convention and WIPO).
 *
 * Strict Prohibitions: Except as explicitly authorized in a signed commercial license agreement with PINNACLE,
 * no party may copy, reproduce, distribute, sublicense, rent, lease, decompile, disassemble, reverse-engineer,
 * bypass licensing/TPM/Ed25519 protections, scrape protocols, or create derivative works from any part of the
 * PINNACLE Platform. Unauthorized use, piracy, or infringement will be prosecuted to the fullest extent of civil and
 * criminal law.
 */

using System.Data;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Npgsql;
using Pinnacle.Domain.Security;
using Pinnacle.Hal.Contracts;
using Pinnacle.Hal.Payments;
using Pinnacle.Security.Webhooks;

namespace Pinnacle.Data.Payments;

public sealed class WebhookSecurityException : Exception
{
    public int HttpStatusCode { get; }
    public string ErrorCode { get; }

    public WebhookSecurityException(int httpStatusCode, string errorCode, string message)
        : base(message)
    {
        HttpStatusCode = httpStatusCode;
        ErrorCode = errorCode;
    }
}

public sealed record WebhookProcessResult(
    int HttpStatusCode,
    string Status,
    Guid? UpdatedTransactionId,
    string? GatewayReference,
    string? MaskedLast4,
    bool AutoSettledInvoice = false,
    Guid? RecordedPaymentId = null);

public sealed record TerminalIntentCreatedResult(
    Guid TerminalTxnId,
    Guid InvoiceId,
    string ProviderId,
    string Status,
    string? DynamicQrPayload,
    string? GatewayReference,
    string? MaskedLast4,
    DateTimeOffset ExpiresAtUtc,
    bool ReplayedFromIdempotency);

public sealed record OfflineUtrFallbackRequest(
    Guid IdempotencyKey,
    Guid TenantId,
    Guid OutletId,
    Guid TerminalTxnId,
    Guid ShiftId,
    AuthorizationSubject Actor,
    Guid ActorDeviceId,
    string UtrReference,
    string Reason,
    DateTimeOffset TrustedStoreTimestampUtc);

public sealed record OfflineUtrFallbackResult(
    Guid TerminalTxnId,
    Guid PaymentId,
    string UtrReference,
    bool AutoSettledInvoice);

/// <summary>
/// Persists PCI-DSS v4.0 scope-minimized P2PE payment terminal intents and verifies HMAC/Ed25519 webhooks against replay attacks.
/// </summary>
public sealed class PaymentWebhookService
{
    private readonly string _connectionString;

    public PaymentWebhookService(string connectionString) => _connectionString = connectionString;

    public async Task ApplyPaymentMigrationsAsync(string migrationsDir, CancellationToken ct = default)
    {
        var files = new[]
        {
            "001_OutletCoreSchema.sql",
            "002_MenuAndOrdersSchema.sql",
            "003_AdvancedPosAndCreditNotes.sql",
            "004_PaymentTerminalsAndWebhooks.sql",
            "017_Phase1FloorPaymentsAndFailover.sql"
        };
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        foreach (var f in files)
        {
            var sql = await File.ReadAllTextAsync(Path.Combine(migrationsDir, f), ct);
            await using var cmd = new NpgsqlCommand(sql, conn);
            await cmd.ExecuteNonQueryAsync(ct);
        }
    }

    public async Task<Guid> InitiateTerminalIntentAsync(
        Guid idempotencyKey,
        Guid outletId,
        Guid invoiceId,
        string providerId,
        long amountMinor,
        string currencyCode,
        PaymentTerminalRegistry registry,
        CancellationToken ct = default)
    {
        var res = await InitiateTerminalIntentWithQrAsync(
            idempotencyKey, outletId, invoiceId, providerId, amountMinor, currencyCode, registry,
            shiftId: null, awaitWebhookCallback: false, qrTtl: TimeSpan.FromMinutes(10), ct);
        return res.TerminalTxnId;
    }

    public async Task<TerminalIntentCreatedResult> InitiateTerminalIntentWithQrAsync(
        Guid idempotencyKey,
        Guid outletId,
        Guid invoiceId,
        string providerId,
        long amountMinor,
        string currencyCode,
        PaymentTerminalRegistry registry,
        Guid? shiftId = null,
        bool awaitWebhookCallback = true,
        TimeSpan? qrTtl = null,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        await using (var dup = new NpgsqlCommand(
            @"SELECT terminal_txn_id, provider_id, status, qr_payload, gateway_reference, masked_last4, COALESCE(qr_expires_at_utc, updated_at_utc)
              FROM public.payment_terminal_intents
              WHERE idempotency_key = @ik AND outlet_id = @oid;",
            conn))
        {
            dup.Parameters.AddWithValue("ik", idempotencyKey);
            dup.Parameters.AddWithValue("oid", outletId);
            await using var r = await dup.ExecuteReaderAsync(ct);
            if (await r.ReadAsync(ct))
            {
                return new TerminalIntentCreatedResult(
                    r.GetGuid(0),
                    invoiceId,
                    r.GetString(1),
                    r.GetString(2),
                    r.IsDBNull(3) ? null : r.GetString(3),
                    r.IsDBNull(4) ? null : r.GetString(4),
                    r.IsDBNull(5) ? null : r.GetString(5),
                    r.GetFieldValue<DateTimeOffset>(6),
                    ReplayedFromIdempotency: true);
            }
        }

        var driver = registry.Resolve(providerId);
        var txnId = UuidV7.NewGuid();
        var saleRes = await driver.ProcessSaleAsync(new TerminalSaleRequest(txnId, providerId, amountMinor, currencyCode), ct);
        var last4 = PciDataGuard.SanitizeMaskedLast4(saleRes.MaskedLast4);
        var qrPayload = !string.IsNullOrWhiteSpace(saleRes.DynamicQrPayload)
            ? saleRes.DynamicQrPayload
            : (saleRes.GatewayReference.StartsWith("upi://", StringComparison.Ordinal) ? saleRes.GatewayReference : null);

        var initialStatus = awaitWebhookCallback || !saleRes.Approved ? "PENDING" : "CAPTURED";
        var expiresAt = DateTimeOffset.UtcNow.Add(qrTtl ?? TimeSpan.FromMinutes(10));
        var hasPhase1Cols = await HasPhase1PaymentColumnsAsync(conn, ct);

        var sql = hasPhase1Cols
            ? @"INSERT INTO public.payment_terminal_intents
                (terminal_txn_id, idempotency_key, outlet_id, invoice_id, provider_id, amount_minor, currency_code, status, qr_payload, gateway_reference, masked_last4, shift_id, qr_expires_at_utc)
                VALUES (@tid, @ik, @oid, @iid, @pid, @amt, @curr, @st, @qr, @gw, @l4, @sid, @exp)
                ON CONFLICT (idempotency_key) DO NOTHING;"
            : @"INSERT INTO public.payment_terminal_intents
                (terminal_txn_id, idempotency_key, outlet_id, invoice_id, provider_id, amount_minor, currency_code, status, qr_payload, gateway_reference, masked_last4)
                VALUES (@tid, @ik, @oid, @iid, @pid, @amt, @curr, @st, @qr, @gw, @l4)
                ON CONFLICT (idempotency_key) DO NOTHING;";

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("tid", txnId);
        cmd.Parameters.AddWithValue("ik", idempotencyKey);
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.AddWithValue("iid", invoiceId);
        cmd.Parameters.AddWithValue("pid", providerId);
        cmd.Parameters.AddWithValue("amt", amountMinor);
        cmd.Parameters.AddWithValue("curr", currencyCode);
        cmd.Parameters.AddWithValue("st", initialStatus);
        cmd.Parameters.AddWithValue("qr", (object?)qrPayload ?? DBNull.Value);
        cmd.Parameters.AddWithValue("gw", saleRes.GatewayReference);
        cmd.Parameters.AddWithValue("l4", (object?)last4 ?? DBNull.Value);
        if (hasPhase1Cols)
        {
            cmd.Parameters.AddWithValue("sid", (object?)shiftId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("exp", expiresAt.UtcDateTime);
        }
        await cmd.ExecuteNonQueryAsync(ct);

        return new TerminalIntentCreatedResult(txnId, invoiceId, providerId, initialStatus, qrPayload, saleRes.GatewayReference, last4, expiresAt, ReplayedFromIdempotency: false);
    }

    public async Task<WebhookProcessResult> ProcessHmacWebhookAsync(
        string providerId,
        Guid outletId,
        string eventId,
        byte[] sharedSecret,
        string? signatureHeader,
        byte[] rawBody,
        Guid? terminalTxnId,
        string gatewayReference,
        string? maskedLast4,
        DateTimeOffset utcNow,
        CancellationToken ct = default)
    {
        var sigCheck = WebhookSignatureValidator.VerifyHmacSha256(sharedSecret, signatureHeader, rawBody, utcNow);
        if (!sigCheck.Valid)
        {
            throw new WebhookSecurityException(sigCheck.HttpStatusCode, sigCheck.ErrorCode, sigCheck.Message);
        }

        return await CommitVerifiedWebhookAsync(
            providerId, outletId, eventId, utcNow.ToUnixTimeSeconds(), sigCheck.PayloadSha256Hex,
            rawBody, terminalTxnId, gatewayReference, maskedLast4, ct);
    }

    public async Task<WebhookProcessResult> ProcessEd25519WebhookAsync(
        string providerId,
        Guid outletId,
        string eventId,
        byte[] ed25519PublicKey32,
        long timestampUnixSeconds,
        string? signatureBase64,
        byte[] rawBody,
        Guid? terminalTxnId,
        string gatewayReference,
        string? maskedLast4,
        DateTimeOffset utcNow,
        CancellationToken ct = default)
    {
        var sigCheck = WebhookSignatureValidator.VerifyEd25519(ed25519PublicKey32, timestampUnixSeconds, signatureBase64, rawBody, utcNow);
        if (!sigCheck.Valid)
        {
            throw new WebhookSecurityException(sigCheck.HttpStatusCode, sigCheck.ErrorCode, sigCheck.Message);
        }

        return await CommitVerifiedWebhookAsync(
            providerId, outletId, eventId, timestampUnixSeconds, sigCheck.PayloadSha256Hex,
            rawBody, terminalTxnId, gatewayReference, maskedLast4, ct);
    }

    private async Task<WebhookProcessResult> CommitVerifiedWebhookAsync(
        string providerId,
        Guid outletId,
        string eventId,
        long tsUnix,
        string payloadSha256,
        byte[] rawBody,
        Guid? terminalTxnId,
        string gatewayReference,
        string? maskedLast4,
        CancellationToken ct)
    {
        // Reject unmasked card numbers even inside signed webhook payloads
        try
        {
            PciDataGuard.AssertNoUnmaskedPan(Encoding.UTF8.GetString(rawBody));
            maskedLast4 = PciDataGuard.SanitizeMaskedLast4(maskedLast4);
        }
        catch (InvalidOperationException ex)
        {
            throw new WebhookSecurityException(400, "PCI_VIOLATION_REJECTED", ex.Message);
        }

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        await using (var dupCmd = new NpgsqlCommand(
            @"INSERT INTO public.payment_webhook_events (provider_id, event_id, outlet_id, timestamp_unix, payload_sha256, status)
              VALUES (@pid, @eid, @oid, @ts, @sha, 'ACCEPTED')
              ON CONFLICT (provider_id, event_id) DO NOTHING;",
            conn, tx))
        {
            dupCmd.Parameters.AddWithValue("pid", providerId);
            dupCmd.Parameters.AddWithValue("eid", eventId);
            dupCmd.Parameters.AddWithValue("oid", outletId);
            dupCmd.Parameters.AddWithValue("ts", tsUnix);
            dupCmd.Parameters.AddWithValue("sha", payloadSha256);
            var inserted = await dupCmd.ExecuteNonQueryAsync(ct);
            if (inserted == 0)
            {
                throw new WebhookSecurityException(409, "WEBHOOK_REPLAYED", $"Duplicate webhook event '{eventId}' from '{providerId}' rejected (409 Conflict).");
            }
        }

        Guid? recordedPaymentId = null;
        var autoSettled = false;

        if (terminalTxnId.HasValue)
        {
            await using var updIntent = new NpgsqlCommand(
                @"UPDATE public.payment_terminal_intents
                  SET status = 'CAPTURED', gateway_reference = @gw, masked_last4 = COALESCE(@l4, masked_last4), updated_at_utc = NOW()
                  WHERE terminal_txn_id = @tid AND outlet_id = @oid;",
                conn, tx);
            updIntent.Parameters.AddWithValue("gw", gatewayReference);
            updIntent.Parameters.AddWithValue("l4", (object?)maskedLast4 ?? DBNull.Value);
            updIntent.Parameters.AddWithValue("tid", terminalTxnId.Value);
            updIntent.Parameters.AddWithValue("oid", outletId);
            await updIntent.ExecuteNonQueryAsync(ct);

            if (await HasPhase1PaymentColumnsAsync(conn, ct, tx))
            {
                Guid invoiceId = Guid.Empty;
                long intentAmount = 0;
                string intentProvider = providerId;
                Guid? intentShiftId = null;

                await using (var qIntent = new NpgsqlCommand(
                    "SELECT invoice_id, amount_minor, provider_id, shift_id FROM public.payment_terminal_intents WHERE terminal_txn_id = @tid AND outlet_id = @oid;",
                    conn, tx))
                {
                    qIntent.Parameters.AddWithValue("tid", terminalTxnId.Value);
                    qIntent.Parameters.AddWithValue("oid", outletId);
                    await using var ir = await qIntent.ExecuteReaderAsync(ct);
                    if (await ir.ReadAsync(ct))
                    {
                        invoiceId = ir.GetGuid(0);
                        intentAmount = ir.GetInt64(1);
                        intentProvider = ir.GetString(2);
                        intentShiftId = ir.IsDBNull(3) ? null : ir.GetGuid(3);
                    }
                }

                if (intentShiftId.HasValue && invoiceId != Guid.Empty)
                {
                    var payId = UuidV7.NewGuid();
                    var tenderMode = intentProvider == "MANUAL_DYNAMIC_UPI" ? "DYNAMIC_UPI_QR" : "EDC_P2PE_TERMINAL";
                    await using (var insPay = new NpgsqlCommand(
                        @"INSERT INTO public.payments
                          (payment_id, outlet_id, invoice_id, shift_id, tender_mode, amount_minor, gateway_reference, masked_last4, terminal_txn_id, is_offline_utr_fallback, verified_by_webhook)
                          VALUES (@pid, @oid, @iid, @sid, @tm, @amt, @gw, @l4, @tid, FALSE, TRUE)
                          ON CONFLICT (outlet_id, terminal_txn_id) WHERE terminal_txn_id IS NOT NULL DO NOTHING;",
                        conn, tx))
                    {
                        insPay.Parameters.AddWithValue("pid", payId);
                        insPay.Parameters.AddWithValue("oid", outletId);
                        insPay.Parameters.AddWithValue("iid", invoiceId);
                        insPay.Parameters.AddWithValue("sid", intentShiftId.Value);
                        insPay.Parameters.AddWithValue("tm", tenderMode);
                        insPay.Parameters.AddWithValue("amt", intentAmount);
                        insPay.Parameters.AddWithValue("gw", gatewayReference);
                        insPay.Parameters.AddWithValue("l4", (object?)maskedLast4 ?? DBNull.Value);
                        insPay.Parameters.AddWithValue("tid", terminalTxnId.Value);
                        if (await insPay.ExecuteNonQueryAsync(ct) == 1)
                        {
                            recordedPaymentId = payId;
                        }
                    }

                    autoSettled = await TrySettleOrderIfInvoicePaidAsync(conn, tx, outletId, invoiceId, ct);
                }
            }
        }

        await tx.CommitAsync(ct);
        return new WebhookProcessResult(200, "CAPTURED", terminalTxnId, gatewayReference, maskedLast4, autoSettled, recordedPaymentId);
    }

    public async Task<OfflineUtrFallbackResult> RecordOfflineUtrFallbackAsync(
        OfflineUtrFallbackRequest req,
        CancellationToken ct = default)
    {
        var decision = RbacPolicyEngine.Evaluate(req.Actor, req.OutletId, Permissions.OrderSettleInvoice, req.TrustedStoreTimestampUtc);
        if (!decision.Allowed)
            throw new UnauthorizedAccessException($"{decision.DenialCode}: {decision.Message}");

        var normalizedUtr = (req.UtrReference ?? string.Empty).Trim().ToUpperInvariant();
        if (!Regex.IsMatch(normalizedUtr, "^[A-Z0-9-]{8,40}$"))
            throw new ArgumentException("INVALID_UTR_FORMAT: UTR reference must be 8..40 alphanumeric characters.", nameof(req));
        if (string.IsNullOrWhiteSpace(req.Reason))
            throw new ArgumentException("UTR_FALLBACK_REASON_REQUIRED: Offline fallback settlement requires an audit reason.", nameof(req));

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        Guid invoiceId;
        long amountMinor;
        await using (var qIntent = new NpgsqlCommand(
            @"SELECT invoice_id, amount_minor, status
              FROM public.payment_terminal_intents
              WHERE terminal_txn_id = @tid AND outlet_id = @oid
              FOR UPDATE;",
            conn, tx))
        {
            qIntent.Parameters.AddWithValue("tid", req.TerminalTxnId);
            qIntent.Parameters.AddWithValue("oid", req.OutletId);
            await using var r = await qIntent.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct))
                throw new InvalidOperationException("TERMINAL_INTENT_NOT_FOUND");
            invoiceId = r.GetGuid(0);
            amountMinor = r.GetInt64(1);
        }

        await using (var dupUtr = new NpgsqlCommand(
            @"SELECT COUNT(*)::int FROM public.payments WHERE outlet_id = @oid AND UPPER(gateway_reference) = @utr;",
            conn, tx))
        {
            dupUtr.Parameters.AddWithValue("oid", req.OutletId);
            dupUtr.Parameters.AddWithValue("utr", normalizedUtr);
            if (Convert.ToInt32(await dupUtr.ExecuteScalarAsync(ct)) > 0)
                throw new InvalidOperationException($"DUPLICATE_UTR_REFERENCE: UTR '{normalizedUtr}' was already used.");
        }

        await using (var upd = new NpgsqlCommand(
            @"UPDATE public.payment_terminal_intents
              SET status = 'CAPTURED_OFFLINE_UTR',
                  gateway_reference = @utr,
                  fallback_utr_reference = @utr,
                  fallback_recorded_by_user_id = @uid,
                  fallback_reason = @rsn,
                  shift_id = COALESCE(shift_id, @sid),
                  updated_at_utc = NOW()
              WHERE terminal_txn_id = @tid AND outlet_id = @oid;",
            conn, tx))
        {
            upd.Parameters.AddWithValue("utr", normalizedUtr);
            upd.Parameters.AddWithValue("uid", req.Actor.UserId);
            upd.Parameters.AddWithValue("rsn", req.Reason.Trim());
            upd.Parameters.AddWithValue("sid", req.ShiftId);
            upd.Parameters.AddWithValue("tid", req.TerminalTxnId);
            upd.Parameters.AddWithValue("oid", req.OutletId);
            await upd.ExecuteNonQueryAsync(ct);
        }

        var paymentId = UuidV7.NewGuid();
        await using (var insPay = new NpgsqlCommand(
            @"INSERT INTO public.payments
              (payment_id, outlet_id, invoice_id, shift_id, tender_mode, amount_minor, gateway_reference, terminal_txn_id, is_offline_utr_fallback, verified_by_webhook)
              VALUES (@pid, @oid, @iid, @sid, 'DYNAMIC_UPI_QR', @amt, @utr, @tid, TRUE, FALSE)
              ON CONFLICT (outlet_id, terminal_txn_id) WHERE terminal_txn_id IS NOT NULL DO NOTHING;",
            conn, tx))
        {
            insPay.Parameters.AddWithValue("pid", paymentId);
            insPay.Parameters.AddWithValue("oid", req.OutletId);
            insPay.Parameters.AddWithValue("iid", invoiceId);
            insPay.Parameters.AddWithValue("sid", req.ShiftId);
            insPay.Parameters.AddWithValue("amt", amountMinor);
            insPay.Parameters.AddWithValue("utr", normalizedUtr);
            insPay.Parameters.AddWithValue("tid", req.TerminalTxnId);
            await insPay.ExecuteNonQueryAsync(ct);
        }

        await using (var aud = new NpgsqlCommand(
            @"INSERT INTO public.audit_events
              (event_id, tenant_id, outlet_id, actor_user_id, actor_device_id, action, resource_type, resource_id, details_json, occurred_at_utc)
              VALUES (@eid, @tid, @oid, @uid, @did, 'PAYMENT_OFFLINE_UTR_RECORDED', 'PaymentTerminalIntent', @rid, @det::jsonb, @ts);",
            conn, tx))
        {
            aud.Parameters.AddWithValue("eid", UuidV7.NewGuid());
            aud.Parameters.AddWithValue("tid", req.TenantId);
            aud.Parameters.AddWithValue("oid", req.OutletId);
            aud.Parameters.AddWithValue("uid", req.Actor.UserId);
            aud.Parameters.AddWithValue("did", req.ActorDeviceId);
            aud.Parameters.AddWithValue("rid", req.TerminalTxnId.ToString("D"));
            aud.Parameters.AddWithValue("det", JsonSerializer.Serialize(new
            {
                utrReference = normalizedUtr,
                invoiceId,
                amountMinor,
                reason = req.Reason.Trim(),
                trustedStoreTimestampUtc = req.TrustedStoreTimestampUtc
            }));
            aud.Parameters.AddWithValue("ts", req.TrustedStoreTimestampUtc.UtcDateTime);
            await aud.ExecuteNonQueryAsync(ct);
        }

        var autoSettled = await TrySettleOrderIfInvoicePaidAsync(conn, tx, req.OutletId, invoiceId, ct);
        await tx.CommitAsync(ct);
        return new OfflineUtrFallbackResult(req.TerminalTxnId, paymentId, normalizedUtr, autoSettled);
    }

    public async Task<TerminalIntentCreatedResult?> GetTerminalIntentStatusAsync(
        Guid outletId,
        Guid terminalTxnId,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            @"SELECT terminal_txn_id, invoice_id, provider_id, status, qr_payload, gateway_reference, masked_last4, COALESCE(qr_expires_at_utc, updated_at_utc)
              FROM public.payment_terminal_intents
              WHERE outlet_id = @oid AND terminal_txn_id = @tid;",
            conn);
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.AddWithValue("tid", terminalTxnId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return null;
        return new TerminalIntentCreatedResult(
            r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3),
            r.IsDBNull(4) ? null : r.GetString(4),
            r.IsDBNull(5) ? null : r.GetString(5),
            r.IsDBNull(6) ? null : r.GetString(6),
            r.GetFieldValue<DateTimeOffset>(7),
            ReplayedFromIdempotency: false);
    }

    private static async Task<bool> TrySettleOrderIfInvoicePaidAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid outletId, Guid invoiceId, CancellationToken ct)
    {
        Guid orderId;
        long grandTotal;
        await using (var invCmd = new NpgsqlCommand(
            "SELECT order_id, grand_total_minor FROM public.invoices WHERE outlet_id = @oid AND invoice_id = @iid;",
            conn, tx))
        {
            invCmd.Parameters.AddWithValue("oid", outletId);
            invCmd.Parameters.AddWithValue("iid", invoiceId);
            await using var r = await invCmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) return false;
            orderId = r.GetGuid(0);
            grandTotal = r.GetInt64(1);
        }

        long paidSum;
        await using (var sumCmd = new NpgsqlCommand(
            "SELECT COALESCE(SUM(amount_minor), 0)::bigint FROM public.payments WHERE outlet_id = @oid AND invoice_id = @iid;",
            conn, tx))
        {
            sumCmd.Parameters.AddWithValue("oid", outletId);
            sumCmd.Parameters.AddWithValue("iid", invoiceId);
            paidSum = (long)(await sumCmd.ExecuteScalarAsync(ct) ?? 0L);
        }

        if (paidSum >= grandTotal)
        {
            await using var updOrd = new NpgsqlCommand(
                "UPDATE public.pos_orders SET status = 'SETTLED' WHERE outlet_id = @oid AND order_id = @ord AND status <> 'SETTLED';",
                conn, tx);
            updOrd.Parameters.AddWithValue("oid", outletId);
            updOrd.Parameters.AddWithValue("ord", orderId);
            await updOrd.ExecuteNonQueryAsync(ct);
            return true;
        }

        return false;
    }

    private static async Task<bool> HasPhase1PaymentColumnsAsync(NpgsqlConnection conn, CancellationToken ct, NpgsqlTransaction? tx = null)
    {
        await using var cmd = new NpgsqlCommand(
            "SELECT EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema = 'public' AND table_name = 'payment_terminal_intents' AND column_name = 'shift_id');",
            conn, tx);
        return Convert.ToBoolean(await cmd.ExecuteScalarAsync(ct));
    }
}
