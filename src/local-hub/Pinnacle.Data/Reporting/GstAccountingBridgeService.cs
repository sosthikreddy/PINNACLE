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
using System.Security;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Npgsql;

namespace Pinnacle.Data.Reporting;

public sealed record Gstr1B2bEntry(string InvoiceNumber, DateTimeOffset IssuedAtUtc, string Gstin, string LegalName, long TaxableMinor, long TaxTotalMinor, long GrandTotalMinor);
public sealed record Gstr1HsnSummaryEntry(string HsnSacCode, int TotalQuantity, long TaxableMinor, long TaxTotalMinor, long TotalGrossMinor);
public sealed record Gstr1FilingSummary(
    Guid OutletId,
    DateTimeOffset FromUtc,
    DateTimeOffset ToUtc,
    IReadOnlyList<Gstr1B2bEntry> B2bSection4A,
    long B2cSmallTaxableMinor,
    long B2cSmallTaxMinor,
    int CreditNotesCount,
    long CreditNotesRefundMinor,
    IReadOnlyList<Gstr1HsnSummaryEntry> HsnSummarySection12);

/// <summary>
/// Phase 2 #11: B2B GSTIN validation and 1-click TallyPrime XML, Zoho Books CSV &amp; GSTR-1 statutory summaries.
/// </summary>
public sealed class GstAccountingBridgeService
{
    private static readonly Regex GstinRegex = new("^[0-9]{2}[A-Z]{5}[0-9]{4}[A-Z][1-9A-Z]Z[0-9A-Z]$", RegexOptions.Compiled);
    private readonly string _connectionString;

    public GstAccountingBridgeService(string connectionString) => _connectionString = connectionString;

    public static bool IsValidGstin(string? gstin) =>
        !string.IsNullOrWhiteSpace(gstin) && GstinRegex.IsMatch(gstin.Trim().ToUpperInvariant());

    public async Task<string> ExportTallyPrimeXmlAsync(Guid outletId, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default)
    {
        var invoices = await QueryInvoicesWithTaxAsync(outletId, fromUtc, toUtc, ct);
        var sb = new StringBuilder();
        sb.AppendLine("<ENVELOPE>");
        sb.AppendLine("  <HEADER><TALLYREQUEST>Import Data</TALLYREQUEST></HEADER>");
        sb.AppendLine("  <BODY><IMPORTDATA><REQUESTDESC><REPORTNAME>Vouchers</REPORTNAME></REQUESTDESC><REQUESTDATA>");

        foreach (var inv in invoices)
        {
            var dateStr = inv.IssuedAtUtc.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            var partyName = SecurityElement.Escape(inv.B2bLegalName ?? "Cash / Counter Walk-In")!;
            var invNumEsc = SecurityElement.Escape(inv.InvoiceNumber)!;
            var gstinEsc = SecurityElement.Escape(inv.B2bGstin ?? string.Empty)!;
            var grandMajor = (inv.GrandTotalMinor / 100.0m).ToString("0.00", CultureInfo.InvariantCulture);
            var subMajor = (inv.SubtotalMinor / 100.0m).ToString("0.00", CultureInfo.InvariantCulture);
            var cgstMinor = inv.TaxTotalMinor / 2;
            var sgstMinor = inv.TaxTotalMinor - cgstMinor;
            var cgstMajor = (cgstMinor / 100.0m).ToString("0.00", CultureInfo.InvariantCulture);
            var sgstMajor = (sgstMinor / 100.0m).ToString("0.00", CultureInfo.InvariantCulture);

            sb.AppendLine("    <TALLYMESSAGE xmlns:UDF=\"TallyUDF\">");
            sb.AppendLine($"      <VOUCHER VCHTYPE=\"Sales\" ACTION=\"Create\">");
            sb.AppendLine($"        <DATE>{dateStr}</DATE>");
            sb.AppendLine($"        <VOUCHERNUMBER>{invNumEsc}</VOUCHERNUMBER>");
            sb.AppendLine($"        <PARTYLEDGERNAME>{partyName}</PARTYLEDGERNAME>");
            if (!string.IsNullOrEmpty(gstinEsc))
                sb.AppendLine($"        <PARTYGSTIN>{gstinEsc}</PARTYGSTIN>");
            sb.AppendLine($"        <ALLLEDGERENTRIES.LIST><LEDGERNAME>{partyName}</LEDGERNAME><ISDEEMEDPOSITIVE>Yes</ISDEEMEDPOSITIVE><AMOUNT>-{grandMajor}</AMOUNT></ALLLEDGERENTRIES.LIST>");
            sb.AppendLine($"        <ALLLEDGERENTRIES.LIST><LEDGERNAME>Restaurant Sales</LEDGERNAME><ISDEEMEDPOSITIVE>No</ISDEEMEDPOSITIVE><AMOUNT>{subMajor}</AMOUNT></ALLLEDGERENTRIES.LIST>");
            if (cgstMinor > 0)
                sb.AppendLine($"        <ALLLEDGERENTRIES.LIST><LEDGERNAME>Output CGST</LEDGERNAME><ISDEEMEDPOSITIVE>No</ISDEEMEDPOSITIVE><AMOUNT>{cgstMajor}</AMOUNT></ALLLEDGERENTRIES.LIST>");
            if (sgstMinor > 0)
                sb.AppendLine($"        <ALLLEDGERENTRIES.LIST><LEDGERNAME>Output SGST</LEDGERNAME><ISDEEMEDPOSITIVE>No</ISDEEMEDPOSITIVE><AMOUNT>{sgstMajor}</AMOUNT></ALLLEDGERENTRIES.LIST>");
            sb.AppendLine("      </VOUCHER>");
            sb.AppendLine("    </TALLYMESSAGE>");
        }

        sb.AppendLine("  </REQUESTDATA></IMPORTDATA></BODY>");
        sb.AppendLine("</ENVELOPE>");
        return sb.ToString();
    }

    public async Task<string> ExportZohoBooksCsvAsync(Guid outletId, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default)
    {
        var sb = new StringBuilder("Invoice Date,Invoice Number,Customer Name,GST Treatment,GSTIN,Item Name,HSN/SAC,Quantity,SubTotal,TaxTotal,Total\n");
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        await using var cmd = new NpgsqlCommand(
            @"SELECT i.issued_at_utc, i.invoice_number, COALESCE(i.customer_b2b_legal_name, 'Walk-In Guest'),
                     COALESCE(i.customer_b2b_gstin, ''), l.item_name, l.hsn_sac_code, l.quantity,
                     l.taxable_minor, l.tax_total_minor, l.line_gross_total_minor
              FROM public.invoices i
              JOIN public.invoice_lines l ON l.invoice_id = i.invoice_id
              WHERE i.outlet_id = @oid AND i.issued_at_utc >= @f AND i.issued_at_utc <= @t
              ORDER BY i.issued_at_utc ASC, i.sequence_no ASC;",
            conn);
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.AddWithValue("f", fromUtc.UtcDateTime);
        cmd.Parameters.AddWithValue("t", toUtc.UtcDateTime);

        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var dt = r.GetFieldValue<DateTimeOffset>(0).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var gstin = r.GetString(3);
            var treatment = string.IsNullOrEmpty(gstin) ? "consumer" : "business_gst";
            var sub = (r.GetInt64(7) / 100.0m).ToString("0.00", CultureInfo.InvariantCulture);
            var tax = (r.GetInt64(8) / 100.0m).ToString("0.00", CultureInfo.InvariantCulture);
            var tot = (r.GetInt64(9) / 100.0m).ToString("0.00", CultureInfo.InvariantCulture);
            sb.AppendLine($"{dt},{Csv(r.GetString(1))},{Csv(r.GetString(2))},{treatment},{Csv(gstin)},{Csv(r.GetString(4))},{Csv(r.GetString(5))},{r.GetInt32(6)},{sub},{tax},{tot}");
        }

        return sb.ToString();
    }

    public async Task<Gstr1FilingSummary> BuildGstr1SummaryAsync(Guid outletId, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default)
    {
        var invoices = await QueryInvoicesWithTaxAsync(outletId, fromUtc, toUtc, ct);
        var b2b = new List<Gstr1B2bEntry>();
        long b2csSub = 0, b2csTax = 0;

        foreach (var inv in invoices)
        {
            if (!string.IsNullOrWhiteSpace(inv.B2bGstin))
            {
                b2b.Add(new Gstr1B2bEntry(inv.InvoiceNumber, inv.IssuedAtUtc, inv.B2bGstin!, inv.B2bLegalName ?? "Registered Buyer", inv.SubtotalMinor, inv.TaxTotalMinor, inv.GrandTotalMinor));
            }
            else
            {
                b2csSub += inv.SubtotalMinor;
                b2csTax += inv.TaxTotalMinor;
            }
        }

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        int cnCount = 0;
        long cnRefund = 0;
        await using (var cnCmd = new NpgsqlCommand(
            "SELECT COUNT(*)::int, COALESCE(SUM(refund_total_minor), 0)::bigint FROM public.credit_notes WHERE outlet_id = @oid AND issued_at_utc >= @f AND issued_at_utc <= @t;",
            conn))
        {
            cnCmd.Parameters.AddWithValue("oid", outletId);
            cnCmd.Parameters.AddWithValue("f", fromUtc.UtcDateTime);
            cnCmd.Parameters.AddWithValue("t", toUtc.UtcDateTime);
            await using var r = await cnCmd.ExecuteReaderAsync(ct);
            if (await r.ReadAsync(ct))
            {
                cnCount = r.GetInt32(0);
                cnRefund = r.GetInt64(1);
            }
        }

        var hsnList = new List<Gstr1HsnSummaryEntry>();
        await using (var hsnCmd = new NpgsqlCommand(
            @"SELECT l.hsn_sac_code, COALESCE(SUM(l.quantity), 0)::int, COALESCE(SUM(l.taxable_minor), 0)::bigint,
                     COALESCE(SUM(l.tax_total_minor), 0)::bigint, COALESCE(SUM(l.line_gross_total_minor), 0)::bigint
              FROM public.invoice_lines l
              JOIN public.invoices i ON i.invoice_id = l.invoice_id
              WHERE i.outlet_id = @oid AND i.issued_at_utc >= @f AND i.issued_at_utc <= @t
              GROUP BY l.hsn_sac_code
              ORDER BY l.hsn_sac_code ASC;",
            conn))
        {
            hsnCmd.Parameters.AddWithValue("oid", outletId);
            hsnCmd.Parameters.AddWithValue("f", fromUtc.UtcDateTime);
            hsnCmd.Parameters.AddWithValue("t", toUtc.UtcDateTime);
            await using var r = await hsnCmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
                hsnList.Add(new Gstr1HsnSummaryEntry(r.GetString(0), r.GetInt32(1), r.GetInt64(2), r.GetInt64(3), r.GetInt64(4)));
        }

        return new Gstr1FilingSummary(outletId, fromUtc, toUtc, b2b, b2csSub, b2csTax, cnCount, cnRefund, hsnList);
    }

    private async Task<List<(string InvoiceNumber, DateTimeOffset IssuedAtUtc, long SubtotalMinor, long TaxTotalMinor, long GrandTotalMinor, string? B2bGstin, string? B2bLegalName)>> QueryInvoicesWithTaxAsync(
        Guid outletId, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct)
    {
        var list = new List<(string, DateTimeOffset, long, long, long, string?, string?)>();
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            @"SELECT invoice_number, issued_at_utc, subtotal_minor, tax_total_minor, grand_total_minor, customer_b2b_gstin, customer_b2b_legal_name
              FROM public.invoices
              WHERE outlet_id = @oid AND issued_at_utc >= @f AND issued_at_utc <= @t
              ORDER BY issued_at_utc ASC, sequence_no ASC;",
            conn);
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.AddWithValue("f", fromUtc.UtcDateTime);
        cmd.Parameters.AddWithValue("t", toUtc.UtcDateTime);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            list.Add((r.GetString(0), r.GetFieldValue<DateTimeOffset>(1), r.GetInt64(2), r.GetInt64(3), r.GetInt64(4),
                r.IsDBNull(5) ? null : r.GetString(5), r.IsDBNull(6) ? null : r.GetString(6)));
        }
        return list;
    }

    private static string Csv(string val) =>
        val.Contains(',') || val.Contains('"') ? $"\"{val.Replace("\"", "\"\"")}\"" : val;
}
