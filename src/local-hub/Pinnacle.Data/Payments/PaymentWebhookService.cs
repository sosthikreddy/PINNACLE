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
    string? MaskedLast4);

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
            "004_PaymentTerminalsAndWebhooks.sql"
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
        var driver = registry.Resolve(providerId);
        var txnId = UuidV7.NewGuid();
        var saleRes = await driver.ProcessSaleAsync(new TerminalSaleRequest(txnId, providerId, amountMinor, currencyCode), ct);
        var last4 = PciDataGuard.SanitizeMaskedLast4(saleRes.MaskedLast4);

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            @"INSERT INTO public.payment_terminal_intents
              (terminal_txn_id, idempotency_key, outlet_id, invoice_id, provider_id, amount_minor, currency_code, status, qr_payload, gateway_reference, masked_last4)
              VALUES (@tid, @ik, @oid, @iid, @pid, @amt, @curr, @st, @qr, @gw, @l4)
              ON CONFLICT (idempotency_key) DO NOTHING;",
            conn);
        cmd.Parameters.AddWithValue("tid", txnId);
        cmd.Parameters.AddWithValue("ik", idempotencyKey);
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.AddWithValue("iid", invoiceId);
        cmd.Parameters.AddWithValue("pid", providerId);
        cmd.Parameters.AddWithValue("amt", amountMinor);
        cmd.Parameters.AddWithValue("curr", currencyCode);
        cmd.Parameters.AddWithValue("st", saleRes.Approved ? "CAPTURED" : "PENDING");
        cmd.Parameters.AddWithValue("qr", saleRes.GatewayReference.StartsWith("upi://", StringComparison.Ordinal) ? saleRes.GatewayReference : (object)DBNull.Value);
        cmd.Parameters.AddWithValue("gw", saleRes.GatewayReference);
        cmd.Parameters.AddWithValue("l4", (object?)last4 ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync(ct);
        return txnId;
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
        }

        await tx.CommitAsync(ct);
        return new WebhookProcessResult(200, "CAPTURED", terminalTxnId, gatewayReference, maskedLast4);
    }
}
