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

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Npgsql;
using Pinnacle.Domain.Security;

namespace Pinnacle.Data.EBills;

public interface IEbillMessagingProvider
{
    Task SendDigitalReceiptAsync(string channel, string destinationMaskedOrToken, string receiptSummaryUrl, byte[] pdfBytes, CancellationToken ct = default);
}

public sealed record CanonicalEBillDocument(
    Guid InvoiceId,
    string OutletLegalName,
    string TaxRegistrationId,
    string FoodSafetyLicenseId,
    string InvoiceNumber,
    DateTimeOffset IssuedAtUtc,
    string CurrencyCode,
    long SubtotalMinor,
    long DiscountMinor,
    long TaxTotalMinor,
    long GrandTotalMinor,
    string HsnSummary,
    string InvoiceHashSha256);

public sealed record LocalQrEBillResult(
    string LocalQrUrl,
    string SignedToken,
    DateTimeOffset ExpiresAtUtc,
    byte[] StatutoryPdfBytes);

/// <summary>
/// Section 10.8 E-Bill &amp; Statutory PDF Generator (Offline Local QR Default + Strict Consent/Opt-In Gated Dispatch).
/// </summary>
public sealed class EBillService
{
    private readonly string _connectionString;
    private readonly byte[] _ebillHmacKey32;

    public EBillService(string connectionString, byte[] ebillHmacKey32)
    {
        if (ebillHmacKey32.Length < 32) throw new ArgumentException("E-Bill HMAC key must be 32 bytes.", nameof(ebillHmacKey32));
        _connectionString = connectionString;
        _ebillHmacKey32 = ebillHmacKey32;
    }

    public async Task<LocalQrEBillResult> GenerateOfflineLocalQrEBillAsync(
        Guid tenantId,
        Guid outletId,
        Guid invoiceId,
        Guid actorUserId,
        Guid actorDeviceId,
        CanonicalEBillDocument doc,
        DateTimeOffset utcNow,
        bool isReissue = false,
        CancellationToken ct = default)
    {
        var tokenId = UuidV7.NewGuid();
        var exp = utcNow.AddMinutes(30);
        var expUnix = exp.ToUnixTimeSeconds();
        var rawToken = $"{tokenId:N}.{outletId:N}.{invoiceId:N}.{expUnix}";
        using var hmac = new HMACSHA256(_ebillHmacKey32);
        var sig = Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes(rawToken))).ToLowerInvariant()[..24];
        var signedToken = $"{rawToken}.{sig}";
        var url = $"https://pinnacle-hub.local/ebill/{invoiceId:D}?tok={signedToken}";

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        await using (var ins = new NpgsqlCommand(
            @"INSERT INTO public.ebill_tokens (token_id, outlet_id, invoice_id, signed_token, expires_at_utc)
              VALUES (@tid, @oid, @iid, @tok, @exp);",
            conn))
        {
            ins.Parameters.AddWithValue("tid", tokenId);
            ins.Parameters.AddWithValue("oid", outletId);
            ins.Parameters.AddWithValue("iid", invoiceId);
            ins.Parameters.AddWithValue("tok", signedToken);
            ins.Parameters.AddWithValue("exp", exp);
            await ins.ExecuteNonQueryAsync(ct);
        }

        if (isReissue)
        {
            await using var audit = new NpgsqlCommand(
                @"INSERT INTO public.audit_events (event_id, tenant_id, outlet_id, actor_user_id, actor_device_id, action, resource_type, resource_id, details_json)
                  VALUES (@eid, @tid, @oid, @act, @dev, 'RECEIPT_REISSUE', 'INVOICE', @iid, @det::jsonb);",
                conn);
            audit.Parameters.AddWithValue("eid", UuidV7.NewGuid());
            audit.Parameters.AddWithValue("tid", tenantId);
            audit.Parameters.AddWithValue("oid", outletId);
            audit.Parameters.AddWithValue("act", actorUserId);
            audit.Parameters.AddWithValue("dev", actorDeviceId);
            audit.Parameters.AddWithValue("iid", invoiceId.ToString());
            audit.Parameters.AddWithValue("det", JsonSerializer.Serialize(new { doc.InvoiceNumber }));
            await audit.ExecuteNonQueryAsync(ct);
        }

        var pdf = RenderStatutoryPdfBytes(doc, url);
        return new LocalQrEBillResult(url, signedToken, exp, pdf);
    }

    public async Task<bool> DispatchOptInDigitalEBillAsync(
        Guid outletId,
        Guid customerId,
        Guid invoiceId,
        string channel,
        bool ownerMessagingOptInEnabled,
        CanonicalEBillDocument doc,
        IEbillMessagingProvider messagingProvider,
        DateTimeOffset utcNow,
        CancellationToken ct = default)
    {
        if (!ownerMessagingOptInEnabled)
        {
            throw new InvalidOperationException("MESSAGING_OPT_IN_DISABLED: Owner messaging opt-in required before sending WhatsApp/SMS/Email receipts.");
        }

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var consentCmd = new NpgsqlCommand(
            "SELECT granted FROM public.customer_consents WHERE customer_id = @cid AND consent_type = 'DIGITAL_RECEIPT';",
            conn);
        consentCmd.Parameters.AddWithValue("cid", customerId);
        var consentGranted = await consentCmd.ExecuteScalarAsync(ct) is bool g && g;

        if (!consentGranted)
        {
            throw new InvalidOperationException("CUSTOMER_CONSENT_REQUIRED: Customer DIGITAL_RECEIPT consent missing.");
        }

        var localQr = await GenerateOfflineLocalQrEBillAsync(
            Guid.Empty, outletId, invoiceId, Guid.Empty, Guid.Empty, doc, utcNow, isReissue: false, ct);
        await messagingProvider.SendDigitalReceiptAsync(channel, $"cust:{customerId:N}", localQr.LocalQrUrl, localQr.StatutoryPdfBytes, ct);
        return true;
    }

    /// <summary>
    /// Renders a valid single-page PDF-1.4 binary document containing statutory GSTIN/Tax ID, FSSAI, HSN, totals &amp; invoice_hash.
    /// </summary>
    public static byte[] RenderStatutoryPdfBytes(CanonicalEBillDocument doc, string verificationUrl)
    {
        var lines = new[]
        {
            $"PINNACLE STATUTORY E-BILL",
            $"Outlet: {EscapePdf(doc.OutletLegalName)}",
            $"Tax/GSTIN: {EscapePdf(doc.TaxRegistrationId)}  |  FSSAI: {EscapePdf(doc.FoodSafetyLicenseId)}",
            $"Invoice No: {EscapePdf(doc.InvoiceNumber)}  Date: {doc.IssuedAtUtc:yyyy-MM-dd HH:mm}Z",
            $"HSN/SAC: {EscapePdf(doc.HsnSummary)}",
            $"Subtotal: {FormatMinor(doc.SubtotalMinor)}  Discount: {FormatMinor(doc.DiscountMinor)} {doc.CurrencyCode}",
            $"Tax Total: {FormatMinor(doc.TaxTotalMinor)}  Grand Total: {FormatMinor(doc.GrandTotalMinor)} {doc.CurrencyCode}",
            $"Hash SHA-256: {doc.InvoiceHashSha256}",
            $"Verify/Feedback: {EscapePdf(verificationUrl)}"
        };

        var streamSb = new StringBuilder("BT /F1 11 Tf 48 760 Td 16 TL ");
        foreach (var l in lines)
        {
            streamSb.Append($"({l}) Tj T* ");
        }
        streamSb.Append("ET");
        var streamContent = streamSb.ToString();

        var objects = new List<string>
        {
            "1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n",
            "2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n",
            "3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>\nendobj\n",
            $"4 0 obj\n<< /Length {Encoding.ASCII.GetByteCount(streamContent)} >>\nstream\n{streamContent}\nendstream\nendobj\n",
            "5 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>\nendobj\n"
        };

        var pdfSb = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int> { 0 };
        foreach (var obj in objects)
        {
            offsets.Add(Encoding.ASCII.GetByteCount(pdfSb.ToString()));
            pdfSb.Append(obj);
        }

        var xrefStart = Encoding.ASCII.GetByteCount(pdfSb.ToString());
        pdfSb.AppendLine($"xref\n0 {offsets.Count}");
        pdfSb.AppendLine("0000000000 65535 f ");
        for (var i = 1; i < offsets.Count; i++)
        {
            pdfSb.AppendLine($"{offsets[i]:D10} 00000 n ");
        }

        pdfSb.Append($"trailer\n<< /Size {offsets.Count} /Root 1 0 R >>\nstartxref\n{xrefStart}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(pdfSb.ToString());
    }

    private static string FormatMinor(long minor) =>
        (minor / 100.0m).ToString("0.00", CultureInfo.InvariantCulture);

    private static string EscapePdf(string text) =>
        text.Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)");
}
