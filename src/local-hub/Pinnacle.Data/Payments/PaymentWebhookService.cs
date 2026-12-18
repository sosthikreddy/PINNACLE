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
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Npgsql;
using NpgsqlTypes;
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
    Guid? RecordedPaymentId = null,
    bool DuplicateIdempotentReplay = false,
    string? EventId = null);

public sealed record ProviderWebhookConfigInput(
    Guid OutletId,
    string ProviderId,
    string MerchantVpaOrMid,
    string SignatureScheme,
    byte[]? HmacSecretBytes,
    string? Ed25519PublicKeyBase64,
    int ReplayWindowSeconds = 300,
    bool IsEnabled = true);

public sealed record VerifiedProviderWebhookRequest(
    string ProviderId,
    Guid ExpectedTenantId,
    Guid ExpectedOutletId,
    string? EventIdHeader,
    string? SignatureHeader,
    long? TimestampHeaderUnix,
    byte[] RawBody,
    DateTimeOffset UtcNow,
    string? GatewayReferenceHint = null);

public sealed record PaymentWebhookAuditEntry(
    Guid AuditId,
    Guid OutletId,
    string ProviderId,
    string? EventId,
    Guid? TerminalTxnId,
    Guid? InvoiceId,
    string VerificationOutcome,
    int HttpStatus,
    string? PayloadSha256,
    string Detail,
    DateTimeOffset ReceivedAtUtc);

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
    private readonly byte[] _configKey32;

    public PaymentWebhookService(string connectionString, byte[]? configEncryptionKey32 = null)
    {
        _connectionString = connectionString;
        _configKey32 = configEncryptionKey32 is { Length: >= 32 }
            ? SHA256.HashData([.. Encoding.UTF8.GetBytes("paywh:"), .. configEncryptionKey32[..32]])
            : SHA256.HashData(Encoding.UTF8.GetBytes($"paywh:{connectionString}"));
    }

    public async Task ApplyPaymentMigrationsAsync(string migrationsDir, CancellationToken ct = default)
    {
        var files = new[]
        {
            "001_OutletCoreSchema.sql",
            "002_MenuAndOrdersSchema.sql",
            "003_AdvancedPosAndCreditNotes.sql",
            "004_PaymentTerminalsAndWebhooks.sql",
            "017_Phase1FloorPaymentsAndFailover.sql",
            "025_PaymentWebhookProviderSecretsAndAudit.sql"
        };
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        foreach (var f in files)
        {
            var fullPath = Path.Combine(migrationsDir, f);
            if (!File.Exists(fullPath)) continue;
            var sql = await File.ReadAllTextAsync(fullPath, ct);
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
        await RecordWebhookHistoryBestEffortAsync(outletId, providerId, eventId, terminalTxnId, null, "CAPTURED", 200, payloadSha256, $"Settled gatewayRef={gatewayReference}", ct);
        return new WebhookProcessResult(200, "CAPTURED", terminalTxnId, gatewayReference, maskedLast4, autoSettled, recordedPaymentId, EventId: eventId);
    }

    public async Task ConfigureProviderWebhookAsync(ProviderWebhookConfigInput input, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(input.ProviderId)) throw new ArgumentException("ProviderId is required.");
        var scheme = string.IsNullOrWhiteSpace(input.SignatureScheme) ? "HMAC_SHA256" : input.SignatureScheme.Trim().ToUpperInvariant();
        if (scheme is not ("HMAC_SHA256" or "ED25519"))
            throw new ArgumentException("SignatureScheme must be HMAC_SHA256 or ED25519.");
        if (input.ReplayWindowSeconds < 30 || input.ReplayWindowSeconds > 900)
            throw new ArgumentException("ReplayWindowSeconds must be between 30 and 900 seconds.");

        byte[]? encryptedSecret = null;
        if (scheme == "HMAC_SHA256")
        {
            if (input.HmacSecretBytes is not { Length: >= 16 })
                throw new ArgumentException("HMAC secret must be at least 16 bytes.");
            encryptedSecret = EncryptSecret(input.HmacSecretBytes);
        }
        else
        {
            if (string.IsNullOrWhiteSpace(input.Ed25519PublicKeyBase64) ||
                Convert.FromBase64String(input.Ed25519PublicKeyBase64).Length != 32)
                throw new ArgumentException("Valid 32-byte base64 Ed25519 public key is required.");
        }

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            """
            INSERT INTO public.payment_provider_configs
            (outlet_id, provider_id, merchant_vpa_or_mid, is_enabled, requires_online_relay, signature_scheme, webhook_secret_enc, ed25519_public_key_b64, replay_window_seconds, updated_at_utc)
            VALUES (@oid, @pid, @mid, @en, TRUE, @sch, @sec, @pub, @rw, NOW())
            ON CONFLICT (outlet_id, provider_id) DO UPDATE SET
                merchant_vpa_or_mid = EXCLUDED.merchant_vpa_or_mid,
                is_enabled = EXCLUDED.is_enabled,
                signature_scheme = EXCLUDED.signature_scheme,
                webhook_secret_enc = COALESCE(EXCLUDED.webhook_secret_enc, public.payment_provider_configs.webhook_secret_enc),
                ed25519_public_key_b64 = COALESCE(EXCLUDED.ed25519_public_key_b64, public.payment_provider_configs.ed25519_public_key_b64),
                replay_window_seconds = EXCLUDED.replay_window_seconds,
                updated_at_utc = NOW();
            """,
            conn);
        cmd.Parameters.AddWithValue("oid", input.OutletId);
        cmd.Parameters.AddWithValue("pid", input.ProviderId.Trim().ToUpperInvariant());
        cmd.Parameters.AddWithValue("mid", input.MerchantVpaOrMid.Trim());
        cmd.Parameters.AddWithValue("en", input.IsEnabled);
        cmd.Parameters.AddWithValue("sch", scheme);
        cmd.Parameters.Add(new NpgsqlParameter("sec", NpgsqlDbType.Bytea) { Value = (object?)encryptedSecret ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("pub", NpgsqlDbType.Text) { Value = (object?)input.Ed25519PublicKeyBase64?.Trim() ?? DBNull.Value });
        cmd.Parameters.AddWithValue("rw", input.ReplayWindowSeconds);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<WebhookProcessResult> ProcessVerifiedProviderWebhookAsync(
        VerifiedProviderWebhookRequest req,
        CancellationToken ct = default)
    {
        var provider = req.ProviderId.Trim().ToUpperInvariant();
        string? parsedEventId = string.IsNullOrWhiteSpace(req.EventIdHeader) ? null : req.EventIdHeader.Trim();
        Guid? parsedTxnId = null;
        Guid? parsedInvoiceId = null;
        string? payloadSha = null;

        try
        {
            var cfg = await LoadProviderVerificationConfigAsync(req.ExpectedOutletId, provider, ct);
            if (cfg is null || !cfg.IsEnabled)
            {
                throw new WebhookSecurityException(401, "WEBHOOK_SECRET_NOT_CONFIGURED",
                    $"No enabled webhook verification key is configured for provider '{provider}' on this outlet.");
            }

            var window = TimeSpan.FromSeconds(Math.Clamp(cfg.ReplayWindowSeconds, 30, 900));
            WebhookValidationOutcome sigOutcome;
            long tsUnix = req.UtcNow.ToUnixTimeSeconds();

            if (string.Equals(cfg.SignatureScheme, "ED25519", StringComparison.Ordinal))
            {
                if (!req.TimestampHeaderUnix.HasValue)
                {
                    throw new WebhookSecurityException(401, "MISSING_WEBHOOK_TIMESTAMP", "Ed25519 webhooks require X-Webhook-Timestamp header.");
                }
                tsUnix = req.TimestampHeaderUnix.Value;
                sigOutcome = WebhookSignatureValidator.VerifyEd25519(
                    cfg.Ed25519PublicKey32!, tsUnix, req.SignatureHeader, req.RawBody, req.UtcNow, window);
            }
            else
            {
                sigOutcome = WebhookSignatureValidator.VerifyHmacSha256(
                    cfg.HmacSecret!, req.SignatureHeader, req.RawBody, req.UtcNow, window);
                if (sigOutcome.Valid && TryExtractHmacTimestamp(req.SignatureHeader, out var parsedTs))
                {
                    tsUnix = parsedTs;
                }
            }

            if (!sigOutcome.Valid)
            {
                throw new WebhookSecurityException(sigOutcome.HttpStatusCode, sigOutcome.ErrorCode, sigOutcome.Message);
            }

            payloadSha = sigOutcome.PayloadSha256Hex;
            var bodyStr = Encoding.UTF8.GetString(req.RawBody);
            try
            {
                PciDataGuard.AssertNoUnmaskedPan(bodyStr);
            }
            catch (InvalidOperationException ex)
            {
                throw new WebhookSecurityException(400, "PCI_VIOLATION_REJECTED", ex.Message);
            }

            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(bodyStr);
            }
            catch
            {
                throw new WebhookSecurityException(400, "INVALID_WEBHOOK_JSON", "Webhook body must be valid JSON.");
            }

            using (doc)
            {
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    throw new WebhookSecurityException(400, "INVALID_WEBHOOK_JSON", "Webhook JSON root must be an object.");
                }

                parsedEventId ??= ReadJsonString(root, "event_id") ?? ReadJsonString(root, "id");
                if (string.IsNullOrWhiteSpace(parsedEventId))
                {
                    throw new WebhookSecurityException(400, "MISSING_EVENT_ID", "Webhook event identifier is required for replay defense.");
                }

                var evName = (ReadJsonString(root, "event") ?? ReadJsonString(root, "status") ?? string.Empty).Trim();
                if (evName.Equals("payment.failed", StringComparison.OrdinalIgnoreCase) ||
                    evName.Equals("FAILED", StringComparison.OrdinalIgnoreCase) ||
                    evName.Equals("DECLINED", StringComparison.OrdinalIgnoreCase) ||
                    evName.Equals("CANCELLED", StringComparison.OrdinalIgnoreCase))
                {
                    await RecordWebhookHistoryBestEffortAsync(
                        req.ExpectedOutletId, provider, parsedEventId, parsedTxnId, parsedInvoiceId,
                        "IGNORED_NON_CAPTURE", 200, payloadSha, $"Non-capture status '{evName}' ignored without settling.", ct);
                    return new WebhookProcessResult(200, "IGNORED_NON_CAPTURE", null, null, null, AutoSettledInvoice: false, RecordedPaymentId: null, DuplicateIdempotentReplay: false, EventId: parsedEventId);
                }

                if (!evName.Equals("payment.captured", StringComparison.OrdinalIgnoreCase) &&
                    !evName.Equals("CAPTURED", StringComparison.OrdinalIgnoreCase) &&
                    !evName.Equals("PAID", StringComparison.OrdinalIgnoreCase) &&
                    !evName.Equals("SUCCEEDED", StringComparison.OrdinalIgnoreCase) &&
                    !evName.Equals("order.paid", StringComparison.OrdinalIgnoreCase))
                {
                    throw new WebhookSecurityException(422, "UNSUPPORTED_WEBHOOK_EVENT", $"Webhook event '{evName}' does not represent a captured payment.");
                }

                if (!TryReadJsonGuid(root, out var claimTxnId, "terminal_txn_id", "txn_id"))
                {
                    throw new WebhookSecurityException(400, "MISSING_TERMINAL_TXN_ID", "Webhook payload must specify terminal_txn_id.");
                }
                parsedTxnId = claimTxnId;

                if (!TryReadJsonGuid(root, out var claimTenantId, "tenant_id"))
                {
                    throw new WebhookSecurityException(400, "MISSING_TENANT_ID", "Webhook payload must include tenant_id.");
                }
                if (claimTenantId != req.ExpectedTenantId)
                {
                    throw new WebhookSecurityException(403, "CROSS_TENANT_WEBHOOK_REJECTED", "Webhook tenant_id does not match this outlet's tenant.");
                }

                if (!TryReadJsonGuid(root, out var claimOutletId, "outlet_id"))
                {
                    throw new WebhookSecurityException(400, "MISSING_OUTLET_ID", "Webhook payload must include outlet_id.");
                }
                if (claimOutletId != req.ExpectedOutletId)
                {
                    throw new WebhookSecurityException(403, "CROSS_OUTLET_WEBHOOK_REJECTED", "Webhook outlet_id does not match target outlet.");
                }

                if (TryReadJsonGuid(root, out var optInvId, "invoice_id"))
                {
                    parsedInvoiceId = optInvId;
                }

                if (!TryReadJsonInt64(root, out var claimAmountMinor, "amount_minor") || claimAmountMinor <= 0)
                {
                    throw new WebhookSecurityException(400, "INVALID_WEBHOOK_AMOUNT", "Webhook payload must include positive amount_minor.");
                }

                var claimCurrency = (ReadJsonString(root, "currency") ?? ReadJsonString(root, "currency_code") ?? string.Empty).Trim().ToUpperInvariant();
                if (claimCurrency.Length != 3)
                {
                    throw new WebhookSecurityException(400, "INVALID_WEBHOOK_CURRENCY", "Webhook payload must include 3-letter ISO currency.");
                }

                string? maskedLast4;
                try
                {
                    maskedLast4 = PciDataGuard.SanitizeMaskedLast4(ReadJsonString(root, "last4") ?? ReadJsonString(root, "masked_last4"));
                }
                catch (InvalidOperationException ex)
                {
                    throw new WebhookSecurityException(400, "PCI_VIOLATION_REJECTED", ex.Message);
                }

                var gwRef = ReadJsonString(root, "gateway_reference")
                    ?? ReadJsonString(root, "rrn")
                    ?? ReadJsonString(root, "utr")
                    ?? req.GatewayReferenceHint
                    ?? $"WH-{parsedEventId}";
                if (gwRef.Length > 64) gwRef = gwRef[..64];

                return await ExecuteStrictProviderCaptureWithRetryAsync(
                    provider, req.ExpectedTenantId, req.ExpectedOutletId, parsedEventId, tsUnix,
                    payloadSha!, claimTxnId, parsedInvoiceId, claimAmountMinor, claimCurrency,
                    gwRef, maskedLast4, ct);
            }
        }
        catch (WebhookSecurityException wex)
        {
            await RecordWebhookHistoryBestEffortAsync(
                req.ExpectedOutletId, provider, parsedEventId, parsedTxnId, parsedInvoiceId,
                $"REJECTED:{wex.ErrorCode}", wex.HttpStatusCode, payloadSha, wex.Message, ct);
            throw;
        }
    }

    public async Task<IReadOnlyList<PaymentWebhookAuditEntry>> ListWebhookHistoryAsync(
        Guid outletId,
        Guid? terminalTxnId = null,
        int limit = 50,
        CancellationToken ct = default)
    {
        var list = new List<PaymentWebhookAuditEntry>();
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            """
            SELECT audit_id, outlet_id, provider_id, event_id, terminal_txn_id, invoice_id,
                   verification_outcome, http_status, payload_sha256, detail, received_at_utc
            FROM public.payment_webhook_history
            WHERE outlet_id = @oid
              AND (@tid::uuid IS NULL OR terminal_txn_id = @tid)
            ORDER BY received_at_utc DESC
            LIMIT @lim;
            """,
            conn);
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.Add(new NpgsqlParameter("tid", NpgsqlDbType.Uuid) { Value = (object?)terminalTxnId ?? DBNull.Value });
        cmd.Parameters.AddWithValue("lim", Math.Clamp(limit, 1, 200));
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            list.Add(new PaymentWebhookAuditEntry(
                r.GetGuid(0),
                r.GetGuid(1),
                r.GetString(2),
                r.IsDBNull(3) ? null : r.GetString(3),
                r.IsDBNull(4) ? null : r.GetGuid(4),
                r.IsDBNull(5) ? null : r.GetGuid(5),
                r.GetString(6),
                r.GetInt32(7),
                r.IsDBNull(8) ? null : r.GetString(8),
                r.GetString(9),
                r.GetFieldValue<DateTimeOffset>(10)));
        }
        return list;
    }

    public async Task VerifyCapturedIntentsForGuestCheckoutAsync(
        Guid tenantId,
        Guid outletId,
        IReadOnlyList<Guid> terminalTxnIds,
        long requiredOnlineAmountMinor,
        Guid consumeForInvoiceId,
        CancellationToken ct = default)
    {
        if (requiredOnlineAmountMinor <= 0) return;
        if (terminalTxnIds.Count == 0)
        {
            throw new WebhookSecurityException(402, "PAYMENT_VERIFICATION_REQUIRED",
                "Guest pay-at-table online tenders require verified CAPTURED payment_terminal_intents.");
        }

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        long capturedSum = 0;
        var seen = new HashSet<Guid>();
        foreach (var tid in terminalTxnIds)
        {
            if (!seen.Add(tid)) continue;
            await using var cmd = new NpgsqlCommand(
                """
                SELECT t.amount_minor, t.status, t.consumed_by_invoice_id, i.tenant_id
                FROM public.payment_terminal_intents t
                JOIN public.invoices i ON i.invoice_id = t.invoice_id
                WHERE t.terminal_txn_id = @tid AND t.outlet_id = @oid
                FOR UPDATE OF t;
                """,
                conn, tx);
            cmd.Parameters.AddWithValue("tid", tid);
            cmd.Parameters.AddWithValue("oid", outletId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct))
            {
                throw new WebhookSecurityException(404, "TERMINAL_TXN_NOT_FOUND", $"Verified payment intent {tid} was not found for this outlet.");
            }
            var amt = r.GetInt64(0);
            var st = r.GetString(1);
            Guid? consumedBy = r.IsDBNull(2) ? null : r.GetGuid(2);
            var invTenant = r.GetGuid(3);
            await r.CloseAsync();

            if (invTenant != tenantId)
            {
                throw new WebhookSecurityException(403, "CROSS_TENANT_PAYMENT_FORBIDDEN", "Payment intent belongs to another tenant.");
            }
            if (st is not ("CAPTURED" or "CAPTURED_OFFLINE_UTR"))
            {
                throw new WebhookSecurityException(402, "PAYMENT_NOT_CAPTURED", $"Payment intent {tid} status is '{st}', not CAPTURED.");
            }
            if (consumedBy.HasValue && consumedBy.Value != consumeForInvoiceId)
            {
                throw new WebhookSecurityException(409, "PAYMENT_INTENT_ALREADY_REDEEMED", $"Payment intent {tid} has already settled another invoice.");
            }

            capturedSum += amt;
        }

        if (capturedSum < requiredOnlineAmountMinor)
        {
            throw new WebhookSecurityException(402, "INSUFFICIENT_VERIFIED_PAYMENT",
                $"Verified captured amount {capturedSum} is less than payable {requiredOnlineAmountMinor}.");
        }

        foreach (var tid in seen)
        {
            await using var mark = new NpgsqlCommand(
                "UPDATE public.payment_terminal_intents SET consumed_by_invoice_id = @cid, updated_at_utc = NOW() WHERE terminal_txn_id = @tid AND outlet_id = @oid;",
                conn, tx);
            mark.Parameters.AddWithValue("cid", consumeForInvoiceId);
            mark.Parameters.AddWithValue("tid", tid);
            mark.Parameters.AddWithValue("oid", outletId);
            await mark.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
    }

    private async Task<WebhookProcessResult> ExecuteStrictProviderCaptureWithRetryAsync(
        string providerId,
        Guid expectedTenantId,
        Guid expectedOutletId,
        string eventId,
        long tsUnix,
        string payloadSha256,
        Guid terminalTxnId,
        Guid? claimInvoiceId,
        long claimAmountMinor,
        string claimCurrency,
        string gatewayReference,
        string? maskedLast4,
        CancellationToken ct)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                await using var conn = new NpgsqlConnection(_connectionString);
                await conn.OpenAsync(ct);
                await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

                await using (var dupCmd = new NpgsqlCommand(
                    """
                    INSERT INTO public.payment_webhook_events
                    (provider_id, event_id, outlet_id, timestamp_unix, payload_sha256, status, terminal_txn_id, invoice_id, amount_minor, currency_code)
                    VALUES (@pid, @eid, @oid, @ts, @sha, 'ACCEPTED', @tid, @iid, @amt, @curr)
                    ON CONFLICT (provider_id, event_id) DO NOTHING;
                    """,
                    conn, tx))
                {
                    dupCmd.Parameters.AddWithValue("pid", providerId);
                    dupCmd.Parameters.AddWithValue("eid", eventId);
                    dupCmd.Parameters.AddWithValue("oid", expectedOutletId);
                    dupCmd.Parameters.AddWithValue("ts", tsUnix);
                    dupCmd.Parameters.AddWithValue("sha", payloadSha256);
                    dupCmd.Parameters.AddWithValue("tid", terminalTxnId);
                    dupCmd.Parameters.Add(new NpgsqlParameter("iid", NpgsqlDbType.Uuid) { Value = (object?)claimInvoiceId ?? DBNull.Value });
                    dupCmd.Parameters.AddWithValue("amt", claimAmountMinor);
                    dupCmd.Parameters.AddWithValue("curr", claimCurrency);
                    var inserted = await dupCmd.ExecuteNonQueryAsync(ct);
                    if (inserted == 0)
                    {
                        string existingSha;
                        Guid existingOutlet;
                        await using (var exCmd = new NpgsqlCommand(
                            "SELECT payload_sha256, outlet_id FROM public.payment_webhook_events WHERE provider_id = @pid AND event_id = @eid;",
                            conn, tx))
                        {
                            exCmd.Parameters.AddWithValue("pid", providerId);
                            exCmd.Parameters.AddWithValue("eid", eventId);
                            await using var er = await exCmd.ExecuteReaderAsync(ct);
                            if (!await er.ReadAsync(ct))
                            {
                                throw new WebhookSecurityException(409, "WEBHOOK_REPLAYED", "Concurrent webhook conflict.");
                            }
                            existingSha = er.GetString(0);
                            existingOutlet = er.GetGuid(1);
                        }

                        if (!string.Equals(existingSha, payloadSha256, StringComparison.OrdinalIgnoreCase) || existingOutlet != expectedOutletId)
                        {
                            throw new WebhookSecurityException(409, "WEBHOOK_EVENT_ID_CONFLICT",
                                $"Event '{eventId}' from '{providerId}' does not match previously stored payload/outlet.");
                        }

                        string? curGw = null;
                        string? curLast4 = maskedLast4;
                        await using (var curCmd = new NpgsqlCommand(
                            "SELECT gateway_reference, masked_last4 FROM public.payment_terminal_intents WHERE terminal_txn_id = @tid;",
                            conn, tx))
                        {
                            curCmd.Parameters.AddWithValue("tid", terminalTxnId);
                            await using var cr = await curCmd.ExecuteReaderAsync(ct);
                            if (await cr.ReadAsync(ct))
                            {
                                curGw = cr.IsDBNull(0) ? null : cr.GetString(0);
                                curLast4 ??= cr.IsDBNull(1) ? null : cr.GetString(1);
                            }
                        }

                        await InsertHistoryAsync(conn, tx, expectedOutletId, providerId, eventId, terminalTxnId, claimInvoiceId,
                            "IDEMPOTENT_REPLAY", 200, payloadSha256, $"Idempotent duplicate delivery of {eventId}.", ct);
                        await tx.CommitAsync(ct);
                        return new WebhookProcessResult(200, "CAPTURED", terminalTxnId, curGw ?? gatewayReference, curLast4,
                            AutoSettledInvoice: true, RecordedPaymentId: null, DuplicateIdempotentReplay: true, EventId: eventId);
                    }
                }

                Guid dbOutletId;
                Guid dbInvoiceId;
                string dbProviderId;
                long dbAmountMinor;
                string dbCurrency;
                string dbStatus;
                Guid? dbShiftId;
                Guid dbTenantId;
                await using (var qIntent = new NpgsqlCommand(
                    """
                    SELECT t.outlet_id, t.invoice_id, t.provider_id, t.amount_minor, t.currency_code, t.status, t.shift_id, i.tenant_id
                    FROM public.payment_terminal_intents t
                    JOIN public.invoices i ON i.invoice_id = t.invoice_id
                    WHERE t.terminal_txn_id = @tid
                    FOR UPDATE OF t;
                    """,
                    conn, tx))
                {
                    qIntent.Parameters.AddWithValue("tid", terminalTxnId);
                    await using var ir = await qIntent.ExecuteReaderAsync(ct);
                    if (!await ir.ReadAsync(ct))
                    {
                        throw new WebhookSecurityException(404, "TERMINAL_TXN_NOT_FOUND", $"Terminal transaction {terminalTxnId} does not exist.");
                    }
                    dbOutletId = ir.GetGuid(0);
                    dbInvoiceId = ir.GetGuid(1);
                    dbProviderId = ir.GetString(2);
                    dbAmountMinor = ir.GetInt64(3);
                    dbCurrency = ir.GetString(4);
                    dbStatus = ir.GetString(5);
                    dbShiftId = ir.IsDBNull(6) ? null : ir.GetGuid(6);
                    dbTenantId = ir.GetGuid(7);
                }

                if (dbOutletId != expectedOutletId)
                {
                    throw new WebhookSecurityException(403, "CROSS_OUTLET_WEBHOOK_REJECTED", "Payment intent belongs to another outlet.");
                }
                if (dbTenantId != expectedTenantId)
                {
                    throw new WebhookSecurityException(403, "CROSS_TENANT_WEBHOOK_REJECTED", "Payment invoice belongs to another tenant.");
                }
                if (claimInvoiceId.HasValue && claimInvoiceId.Value != dbInvoiceId)
                {
                    throw new WebhookSecurityException(422, "INVOICE_MISMATCH_REJECTED", "Webhook invoice_id does not match terminal intent invoice.");
                }
                if (!string.Equals(providerId, dbProviderId, StringComparison.OrdinalIgnoreCase))
                {
                    throw new WebhookSecurityException(422, "PROVIDER_MISMATCH_REJECTED", $"Webhook provider '{providerId}' does not match intent provider '{dbProviderId}'.");
                }
                if (claimAmountMinor != dbAmountMinor)
                {
                    throw new WebhookSecurityException(422, "AMOUNT_MISMATCH_REJECTED", $"Webhook amount {claimAmountMinor} != expected intent amount {dbAmountMinor}.");
                }
                if (!string.Equals(claimCurrency, dbCurrency, StringComparison.OrdinalIgnoreCase))
                {
                    throw new WebhookSecurityException(422, "CURRENCY_MISMATCH_REJECTED", $"Webhook currency '{claimCurrency}' != expected '{dbCurrency}'.");
                }
                if (dbStatus is "CAPTURED" or "CAPTURED_OFFLINE_UTR")
                {
                    throw new WebhookSecurityException(409, "PAYMENT_ALREADY_CAPTURED", $"Terminal transaction {terminalTxnId} was already settled under another event.");
                }

                await using (var updIntent = new NpgsqlCommand(
                    """
                    UPDATE public.payment_terminal_intents
                    SET status = 'CAPTURED',
                        gateway_reference = @gw,
                        masked_last4 = COALESCE(@l4, masked_last4),
                        settled_event_id = @eid,
                        settled_at_utc = NOW(),
                        updated_at_utc = NOW()
                    WHERE terminal_txn_id = @tid AND outlet_id = @oid;
                    """,
                    conn, tx))
                {
                    updIntent.Parameters.AddWithValue("gw", gatewayReference);
                    updIntent.Parameters.AddWithValue("l4", (object?)maskedLast4 ?? DBNull.Value);
                    updIntent.Parameters.AddWithValue("eid", eventId);
                    updIntent.Parameters.AddWithValue("tid", terminalTxnId);
                    updIntent.Parameters.AddWithValue("oid", expectedOutletId);
                    await updIntent.ExecuteNonQueryAsync(ct);
                }

                if (!dbShiftId.HasValue)
                {
                    await using var sCmd = new NpgsqlCommand(
                        "SELECT shift_id FROM public.register_shifts WHERE outlet_id = @oid AND status = 'OPEN' ORDER BY opened_at_utc DESC LIMIT 1;",
                        conn, tx);
                    sCmd.Parameters.AddWithValue("oid", expectedOutletId);
                    dbShiftId = await sCmd.ExecuteScalarAsync(ct) as Guid?;
                }

                Guid? recordedPaymentId = null;
                var autoSettled = false;
                if (dbShiftId.HasValue)
                {
                    var payId = UuidV7.NewGuid();
                    var tenderMode = dbProviderId == "MANUAL_DYNAMIC_UPI" ? "DYNAMIC_UPI_QR" : "EDC_P2PE_TERMINAL";
                    await using (var insPay = new NpgsqlCommand(
                        """
                        INSERT INTO public.payments
                        (payment_id, outlet_id, invoice_id, shift_id, tender_mode, amount_minor, gateway_reference, masked_last4, terminal_txn_id, is_offline_utr_fallback, verified_by_webhook)
                        VALUES (@pid, @oid, @iid, @sid, @tm, @amt, @gw, @l4, @tid, FALSE, TRUE)
                        ON CONFLICT (outlet_id, terminal_txn_id) WHERE terminal_txn_id IS NOT NULL DO NOTHING;
                        """,
                        conn, tx))
                    {
                        insPay.Parameters.AddWithValue("pid", payId);
                        insPay.Parameters.AddWithValue("oid", expectedOutletId);
                        insPay.Parameters.AddWithValue("iid", dbInvoiceId);
                        insPay.Parameters.AddWithValue("sid", dbShiftId.Value);
                        insPay.Parameters.AddWithValue("tm", tenderMode);
                        insPay.Parameters.AddWithValue("amt", dbAmountMinor);
                        insPay.Parameters.AddWithValue("gw", gatewayReference);
                        insPay.Parameters.AddWithValue("l4", (object?)maskedLast4 ?? DBNull.Value);
                        insPay.Parameters.AddWithValue("tid", terminalTxnId);
                        if (await insPay.ExecuteNonQueryAsync(ct) == 1)
                        {
                            recordedPaymentId = payId;
                        }
                    }

                    autoSettled = await TrySettleOrderIfInvoicePaidAsync(conn, tx, expectedOutletId, dbInvoiceId, ct);
                }

                await InsertHistoryAsync(conn, tx, expectedOutletId, providerId, eventId, terminalTxnId, dbInvoiceId,
                    "CAPTURED", 200, payloadSha256, $"Verified capture amount={dbAmountMinor} {dbCurrency} gwRef={gatewayReference}", ct);

                await tx.CommitAsync(ct);
                return new WebhookProcessResult(200, "CAPTURED", terminalTxnId, gatewayReference, maskedLast4, autoSettled, recordedPaymentId, DuplicateIdempotentReplay: false, EventId: eventId);
            }
            catch (PostgresException pex) when (pex.SqlState == "40001" && attempt < 4)
            {
                await Task.Delay(15 + attempt * 20, ct);
            }
        }

        throw new WebhookSecurityException(409, "WEBHOOK_CONCURRENCY_RETRY_EXHAUSTED", "Could not serialize concurrent webhook deliveries.");
    }

    private sealed record ResolvedProviderVerificationConfig(
        string SignatureScheme,
        byte[]? HmacSecret,
        byte[]? Ed25519PublicKey32,
        int ReplayWindowSeconds,
        bool IsEnabled);

    private async Task<ResolvedProviderVerificationConfig?> LoadProviderVerificationConfigAsync(
        Guid outletId,
        string providerId,
        CancellationToken ct)
    {
        try
        {
            await using var conn = new NpgsqlConnection(_connectionString);
            await conn.OpenAsync(ct);
            await using var cmd = new NpgsqlCommand(
                """
                SELECT signature_scheme, webhook_secret_enc, ed25519_public_key_b64, replay_window_seconds, is_enabled
                FROM public.payment_provider_configs
                WHERE outlet_id = @oid AND provider_id = @pid;
                """,
                conn);
            cmd.Parameters.AddWithValue("oid", outletId);
            cmd.Parameters.AddWithValue("pid", providerId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (await r.ReadAsync(ct))
            {
                var scheme = r.IsDBNull(0) ? "HMAC_SHA256" : r.GetString(0);
                var enc = r.IsDBNull(1) ? null : r.GetFieldValue<byte[]>(1);
                var pubB64 = r.IsDBNull(2) ? null : r.GetString(2);
                var window = r.IsDBNull(3) ? 300 : r.GetInt32(3);
                var enabled = r.GetBoolean(4);

                byte[]? hmac = enc is { Length: > 28 } ? DecryptSecret(enc) : null;
                byte[]? pub = !string.IsNullOrWhiteSpace(pubB64) ? Convert.FromBase64String(pubB64) : null;
                if (hmac is not null || pub is not null)
                {
                    return new ResolvedProviderVerificationConfig(scheme, hmac, pub, window, enabled);
                }
            }
        }
        catch
        {
            // Fall through cleanly to explicit environment variable configuration lookup
        }

        var normalized = Regex.Replace(providerId.ToUpperInvariant(), "[^A-Z0-9]+", "_");
        var envPub = Environment.GetEnvironmentVariable($"PINNACLE_WEBHOOK_ED25519_PUB_{normalized}");
        if (!string.IsNullOrWhiteSpace(envPub))
        {
            return new ResolvedProviderVerificationConfig("ED25519", null, Convert.FromBase64String(envPub.Trim()), 300, true);
        }

        var envSecret = Environment.GetEnvironmentVariable($"PINNACLE_WEBHOOK_SECRET_{normalized}");
        if (!string.IsNullOrWhiteSpace(envSecret))
        {
            byte[] keyBytes = envSecret.StartsWith("base64:", StringComparison.OrdinalIgnoreCase)
                ? Convert.FromBase64String(envSecret["base64:".Length..].Trim())
                : envSecret.StartsWith("hex:", StringComparison.OrdinalIgnoreCase)
                    ? Convert.FromHexString(envSecret["hex:".Length..].Trim())
                    : Encoding.UTF8.GetBytes(envSecret.Trim());
            return new ResolvedProviderVerificationConfig("HMAC_SHA256", keyBytes, null, 300, true);
        }

        return null;
    }

    private byte[] EncryptSecret(byte[] plaintext)
    {
        var nonce = RandomNumberGenerator.GetBytes(12);
        var cipher = new byte[plaintext.Length];
        var tag = new byte[16];
        using var aes = new AesGcm(_configKey32, 16);
        aes.Encrypt(nonce, plaintext, cipher, tag);
        var blob = new byte[12 + 16 + cipher.Length];
        Buffer.BlockCopy(nonce, 0, blob, 0, 12);
        Buffer.BlockCopy(tag, 0, blob, 12, 16);
        Buffer.BlockCopy(cipher, 0, blob, 28, cipher.Length);
        return blob;
    }

    private byte[] DecryptSecret(byte[] blob)
    {
        var nonce = blob.AsSpan(0, 12);
        var tag = blob.AsSpan(12, 16);
        var cipher = blob.AsSpan(28);
        var plain = new byte[cipher.Length];
        using var aes = new AesGcm(_configKey32, 16);
        aes.Decrypt(nonce, cipher, tag, plain);
        return plain;
    }

    private static bool TryExtractHmacTimestamp(string? header, out long tsUnix)
    {
        tsUnix = 0;
        if (string.IsNullOrWhiteSpace(header)) return false;
        foreach (var part in header.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (part.StartsWith("t=", StringComparison.OrdinalIgnoreCase) && long.TryParse(part[2..], out tsUnix))
            {
                return true;
            }
        }
        return false;
    }

    private static string? ReadJsonString(JsonElement obj, string prop)
        => obj.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;

    private static bool TryReadJsonGuid(JsonElement obj, out Guid value, params string[] names)
    {
        foreach (var n in names)
        {
            if (obj.TryGetProperty(n, out var el) && el.ValueKind == JsonValueKind.String && Guid.TryParse(el.GetString(), out value))
            {
                return true;
            }
        }
        value = Guid.Empty;
        return false;
    }

    private static bool TryReadJsonInt64(JsonElement obj, out long value, params string[] names)
    {
        foreach (var n in names)
        {
            if (obj.TryGetProperty(n, out var el))
            {
                if (el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out value)) return true;
                if (el.ValueKind == JsonValueKind.String && long.TryParse(el.GetString(), out value)) return true;
            }
        }
        value = 0;
        return false;
    }

    private static async Task InsertHistoryAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction? tx,
        Guid outletId,
        string providerId,
        string? eventId,
        Guid? txnId,
        Guid? invoiceId,
        string outcome,
        int httpStatus,
        string? payloadSha256,
        string detail,
        CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            """
            INSERT INTO public.payment_webhook_history
            (audit_id, outlet_id, provider_id, event_id, terminal_txn_id, invoice_id, verification_outcome, http_status, payload_sha256, detail)
            VALUES (@aid, @oid, @pid, @eid, @tid, @iid, @out, @st, @sha, @det);
            """,
            conn, tx);
        cmd.Parameters.AddWithValue("aid", UuidV7.NewGuid());
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.AddWithValue("pid", providerId);
        cmd.Parameters.Add(new NpgsqlParameter("eid", NpgsqlDbType.Text) { Value = (object?)eventId ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("tid", NpgsqlDbType.Uuid) { Value = (object?)txnId ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("iid", NpgsqlDbType.Uuid) { Value = (object?)invoiceId ?? DBNull.Value });
        cmd.Parameters.AddWithValue("out", outcome);
        cmd.Parameters.AddWithValue("st", httpStatus);
        cmd.Parameters.Add(new NpgsqlParameter("sha", NpgsqlDbType.Text) { Value = (object?)payloadSha256 ?? DBNull.Value });
        cmd.Parameters.AddWithValue("det", detail.Length > 500 ? detail[..500] : detail);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private async Task RecordWebhookHistoryBestEffortAsync(
        Guid outletId,
        string providerId,
        string? eventId,
        Guid? txnId,
        Guid? invoiceId,
        string outcome,
        int httpStatus,
        string? payloadSha256,
        string detail,
        CancellationToken ct)
    {
        try
        {
            await using var conn = new NpgsqlConnection(_connectionString);
            await conn.OpenAsync(ct);
            await InsertHistoryAsync(conn, null, outletId, providerId, eventId, txnId, invoiceId, outcome, httpStatus, payloadSha256, detail, ct);
        }
        catch
        {
            // Keep compatible if an older migration subset omitted payment_webhook_history
        }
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
