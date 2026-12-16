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
using System.Text.Json;
using Npgsql;
using Pinnacle.Data.EBills;
using Pinnacle.Data.Khata;
using Pinnacle.Data.Ledger;
using Pinnacle.Data.Pos;
using Pinnacle.Domain.Security;
using Pinnacle.Domain.Tax;
using Pinnacle.Security.Privacy;

namespace Pinnacle.Data.Customers;

public sealed record GuestBillLineSummary(
    string ItemName,
    int Quantity,
    long UnitPriceMinor,
    int TaxRateBps,
    string HsnSacCode);

public sealed record GuestRunningBillView(
    Guid OrderId,
    string OrderNumber,
    string TableLabel,
    string Status,
    long SubtotalMinor,
    long TaxTotalMinor,
    long GrandTotalMinor,
    long ReservationDepositAppliedMinor,
    long NetPayableMinor,
    IReadOnlyList<GuestBillLineSummary> Lines);

public sealed record PayAtTableSelfCheckoutRequest(
    Guid IdempotencyKey,
    Guid TenantId,
    Guid OutletId,
    Guid OrderId,
    Guid ShiftId,
    string SeriesPrefix,
    string JurisdictionPackId,
    string CurrencyCode,
    string OutletLegalName,
    string TaxRegistrationLabel,
    string FoodSafetyLicenseLabel,
    IReadOnlyList<SplitTenderAllocation> GuestSplitTenders,
    Guid? ReservationIdToApply = null,
    B2bGstinDetails? B2bDetails = null);

public sealed record PayAtTableCheckoutResult(
    IssuedInvoiceRecord Invoice,
    LocalQrEBillResult EBill,
    long DepositAppliedMinor,
    long PaidOnlineMinor);

public interface IWhatsAppBusinessProvider
{
    string ProviderName { get; }
    Task<string> SendTemplateMessageAsync(string campaignType, string maskedRecipient, string bodyText, CancellationToken ct = default);
}

public sealed class InMemoryWhatsAppBusinessAdapter : IWhatsAppBusinessProvider
{
    public string ProviderName => "WHATSAPP_CLOUD_SANDBOX";
    public List<(string Campaign, string Recipient, string Body, string MsgId)> SentMessages { get; } = new();

    public Task<string> SendTemplateMessageAsync(string campaignType, string maskedRecipient, string bodyText, CancellationToken ct = default)
    {
        var id = $"wamid.{UuidV7.NewGuid():N}"[..24];
        SentMessages.Add((campaignType, maskedRecipient, bodyText, id));
        return Task.FromResult(id);
    }
}

public sealed record WhatsAppCampaignResult(
    bool Sent,
    string Code,
    string CampaignType,
    Guid? DispatchId,
    string? ProviderMessageId,
    string RecipientMasked);

public sealed record WaitlistOrReservationRecord(
    Guid ReservationId,
    Guid OutletId,
    string GuestNameMasked,
    int PartySize,
    DateTimeOffset ReservedForUtc,
    string Status,
    int QuotedWaitMinutes,
    long DepositAmountMinor,
    DateTimeOffset? ReadyPingedAtUtc,
    Guid? AppliedToInvoiceId);

/// <summary>
/// Phase 3 (#15, #16, #18): Guest QR Pay-at-Table Self-Checkout, Privacy-Safe WhatsApp Automation,
/// and Host-Stand Waitlist + Deposit-Backed Reservations with Deferred Revenue Ledger tracking.
/// </summary>
public sealed class GrowthEngagementService
{
    private readonly string _connectionString;

    public GrowthEngagementService(string connectionString)
    {
        _connectionString = connectionString;
    }

    public async Task<GuestRunningBillView> GetRunningTableBillAsync(
        Guid outletId,
        Guid orderId,
        Guid? reservationId = null,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        string orderNum;
        string tableLabel = "Walk-in";
        string status;
        await using (var oCmd = new NpgsqlCommand(
            """
            SELECT o.order_number, COALESCE(t.table_code, 'Table'), o.status
            FROM public.pos_orders o
            LEFT JOIN public.dining_tables t ON t.table_id = o.table_id
            WHERE o.outlet_id = @oid AND o.order_id = @ord;
            """,
            conn))
        {
            oCmd.Parameters.AddWithValue("oid", outletId);
            oCmd.Parameters.AddWithValue("ord", orderId);
            await using var r = await oCmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct))
            {
                throw new InvalidOperationException("ORDER_NOT_FOUND");
            }
            orderNum = r.GetString(0);
            tableLabel = r.GetString(1);
            status = r.GetString(2);
        }

        var lines = new List<GuestBillLineSummary>();
        var taxInputs = new List<TaxCalculationLineInput>();
        await using (var lCmd = new NpgsqlCommand(
            """
            SELECT item_name_snapshot, quantity, unit_price_minor, tax_rate_bps, hsn_sac_code
            FROM public.pos_order_lines
            WHERE order_id = @ord;
            """,
            conn))
        {
            lCmd.Parameters.AddWithValue("ord", orderId);
            await using var lr = await lCmd.ExecuteReaderAsync(ct);
            while (await lr.ReadAsync(ct))
            {
                var name = lr.GetString(0);
                var qty = lr.GetInt32(1);
                var price = lr.GetInt64(2);
                var rate = lr.GetInt32(3);
                var hsn = lr.GetString(4);
                lines.Add(new GuestBillLineSummary(name, qty, price, rate, hsn));
                var taxRule = new TaxRuleGroup("GST", false, new[]
                {
                    new TaxComponentRule("CGST", "CGST", rate / 2),
                    new TaxComponentRule("SGST", "SGST", rate - (rate / 2))
                });
                taxInputs.Add(new TaxCalculationLineInput(name, hsn, qty, price, 0, false, taxRule));
            }
        }

        var computed = taxInputs.Select(JurisdictionTaxEngine.ComputeLine).ToList();
        var sub = computed.Sum(x => x.TaxableMinor);
        var tax = computed.Sum(x => x.TaxTotalMinor);
        var grand = computed.Sum(x => x.LineGrossTotalMinor);

        long depositCredit = 0;
        if (reservationId.HasValue)
        {
            await using var dCmd = new NpgsqlCommand(
                """
                SELECT deposit_amount_minor
                FROM public.guest_reservations
                WHERE outlet_id = @oid AND reservation_id = @rid AND applied_to_invoice_id IS NULL;
                """,
                conn);
            dCmd.Parameters.AddWithValue("oid", outletId);
            dCmd.Parameters.AddWithValue("rid", reservationId.Value);
            depositCredit = await dCmd.ExecuteScalarAsync(ct) is long dep ? Math.Min(dep, grand) : 0;
        }

        return new GuestRunningBillView(orderId, orderNum, tableLabel, status, sub, tax, grand, depositCredit, Math.Max(0, grand - depositCredit), lines);
    }

    public async Task<PayAtTableCheckoutResult> SelfCheckoutPayAtTableAsync(
        PayAtTableSelfCheckoutRequest req,
        InvoiceLedgerService invoiceLedger,
        EBillService ebillService,
        DateTimeOffset utcNow,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        var running = await GetRunningTableBillAsync(req.OutletId, req.OrderId, req.ReservationIdToApply, ct);
        if (string.Equals(running.Status, "CLOSED", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("ORDER_ALREADY_CLOSED");
        }
        if (running.Lines.Count == 0)
        {
            throw new InvalidOperationException("EMPTY_ORDER_CANNOT_CHECKOUT");
        }

        var allocations = new List<SplitTenderAllocation>(req.GuestSplitTenders);
        long depositApplied = 0;
        if (req.ReservationIdToApply.HasValue && running.ReservationDepositAppliedMinor > 0)
        {
            depositApplied = running.ReservationDepositAppliedMinor;
            allocations.Add(new SplitTenderAllocation("ADVANCE_DEPOSIT", depositApplied, $"RES-{req.ReservationIdToApply:N}"[..16], null));
        }

        var paidOnline = req.GuestSplitTenders.Sum(t => t.AmountMinor);
        if (paidOnline + depositApplied != running.GrandTotalMinor)
        {
            throw new InvalidOperationException($"PAY_AT_TABLE_TOTAL_MISMATCH: Paid {paidOnline + depositApplied} != GrandTotal {running.GrandTotalMinor}.");
        }

        var taxInputs = running.Lines
            .Select(l => new TaxCalculationLineInput(
                l.ItemName,
                l.HsnSacCode,
                l.Quantity,
                l.UnitPriceMinor,
                0,
                false,
                new TaxRuleGroup("GST", false, new[]
                {
                    new TaxComponentRule("CGST", "CGST", l.TaxRateBps / 2),
                    new TaxComponentRule("SGST", "SGST", l.TaxRateBps - (l.TaxRateBps / 2))
                })))
            .ToList();

        var invoice = await invoiceLedger.IssueClosedInvoiceAsync(
            new IssueInvoiceRequest(
                req.TenantId,
                req.OutletId,
                req.OrderId,
                req.ShiftId,
                Guid.Empty,
                Guid.Empty,
                req.SeriesPrefix,
                req.JurisdictionPackId,
                req.CurrencyCode,
                taxInputs,
                req.B2bDetails),
            ct);

        await using (var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct))
        {
            foreach (var tender in allocations)
            {
                await using var pCmd = new NpgsqlCommand(
                    """
                    INSERT INTO public.payments (payment_id, outlet_id, invoice_id, shift_id, tender_mode, amount_minor, gateway_reference, masked_last4)
                    VALUES (@pid, @oid, @iid, @sid, @mode, @amt, @gw, @l4);
                    """,
                    conn,
                    tx);
                pCmd.Parameters.AddWithValue("pid", UuidV7.NewGuid());
                pCmd.Parameters.AddWithValue("oid", req.OutletId);
                pCmd.Parameters.AddWithValue("iid", invoice.InvoiceId);
                pCmd.Parameters.AddWithValue("sid", req.ShiftId);
                pCmd.Parameters.AddWithValue("mode", tender.TenderMode);
                pCmd.Parameters.AddWithValue("amt", tender.AmountMinor);
                pCmd.Parameters.AddWithValue("gw", tender.GatewayRef);
                pCmd.Parameters.AddWithValue("l4", (object?)tender.MaskedLast4 ?? DBNull.Value);
                await pCmd.ExecuteNonQueryAsync(ct);
            }

            await using (var closeCmd = new NpgsqlCommand(
                "UPDATE public.pos_orders SET status = 'CLOSED', grand_total_minor = @gt WHERE order_id = @ord;",
                conn,
                tx))
            {
                closeCmd.Parameters.AddWithValue("gt", invoice.GrandTotalMinor);
                closeCmd.Parameters.AddWithValue("ord", req.OrderId);
                await closeCmd.ExecuteNonQueryAsync(ct);
            }

            await using (var freeTable = new NpgsqlCommand(
                """
                UPDATE public.dining_tables
                SET status = 'VACANT'
                WHERE table_id = (SELECT table_id FROM public.pos_orders WHERE order_id = @ord);
                """,
                conn,
                tx))
            {
                freeTable.Parameters.AddWithValue("ord", req.OrderId);
                await freeTable.ExecuteNonQueryAsync(ct);
            }

            if (req.ReservationIdToApply.HasValue && depositApplied > 0)
            {
                await using var resUp = new NpgsqlCommand(
                    """
                    UPDATE public.guest_reservations
                    SET status = 'COMPLETED', applied_to_invoice_id = @iid
                    WHERE reservation_id = @rid;
                    """,
                    conn,
                    tx);
                resUp.Parameters.AddWithValue("iid", invoice.InvoiceId);
                resUp.Parameters.AddWithValue("rid", req.ReservationIdToApply.Value);
                await resUp.ExecuteNonQueryAsync(ct);

                await using var defCmd = new NpgsqlCommand(
                    """
                    INSERT INTO public.deferred_revenue_ledger (
                        entry_id, outlet_id, instrument_type, instrument_id, invoice_id, entry_type, amount_minor, idempotency_key)
                    VALUES (@eid, @oid, 'RESERVATION_DEPOSIT', @rid, @iid, 'REALIZED_REDEEMED', @amt, @ik)
                    ON CONFLICT (idempotency_key) DO NOTHING;
                    """,
                    conn,
                    tx);
                defCmd.Parameters.AddWithValue("eid", UuidV7.NewGuid());
                defCmd.Parameters.AddWithValue("oid", req.OutletId);
                defCmd.Parameters.AddWithValue("rid", req.ReservationIdToApply.Value);
                defCmd.Parameters.AddWithValue("iid", invoice.InvoiceId);
                defCmd.Parameters.AddWithValue("amt", depositApplied);
                defCmd.Parameters.AddWithValue("ik", req.IdempotencyKey);
                await defCmd.ExecuteNonQueryAsync(ct);
            }

            await tx.CommitAsync(ct);
        }

        var ebillDoc = new CanonicalEBillDocument(
            invoice.InvoiceId,
            req.OutletLegalName,
            req.TaxRegistrationLabel,
            req.FoodSafetyLicenseLabel,
            invoice.InvoiceNumber,
            utcNow,
            req.CurrencyCode,
            invoice.SubtotalMinor,
            invoice.DiscountMinor,
            invoice.TaxTotalMinor,
            invoice.GrandTotalMinor,
            string.Join(",", running.Lines.Select(l => l.HsnSacCode).Distinct()),
            invoice.InvoiceHash);

        var ebill = await ebillService.GenerateOfflineLocalQrEBillAsync(
            req.TenantId, req.OutletId, invoice.InvoiceId, Guid.Empty, Guid.Empty, ebillDoc, utcNow, false, ct);

        return new PayAtTableCheckoutResult(invoice, ebill, depositApplied, paidOnline);
    }

    public async Task<WhatsAppCampaignResult> DispatchWhatsAppAutomationAsync(
        Guid idempotencyKey,
        Guid outletId,
        Guid customerId,
        string campaignType,
        string messageText,
        bool ownerMessagingOptInEnabled,
        IWhatsAppBusinessProvider provider,
        KhataLedgerService? khataService = null,
        CancellationToken ct = default)
    {
        if (!ownerMessagingOptInEnabled)
        {
            return new WhatsAppCampaignResult(false, "WHATSAPP_OWNER_OPT_IN_DISABLED", campaignType, null, null, "***");
        }

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        await using (var dup = new NpgsqlCommand(
            "SELECT dispatch_id, provider_message_id, recipient_masked FROM public.whatsapp_dispatch_logs WHERE idempotency_key = @ik;",
            conn))
        {
            dup.Parameters.AddWithValue("ik", idempotencyKey);
            await using var dr = await dup.ExecuteReaderAsync(ct);
            if (await dr.ReadAsync(ct))
            {
                return new WhatsAppCampaignResult(true, "WHATSAPP_IDEMPOTENT_REPLAY", campaignType, dr.GetGuid(0), dr.IsDBNull(1) ? null : dr.GetString(1), dr.GetString(2));
            }
        }

        string? maskedPhone = null;
        bool isAnon = false;
        await using (var cCmd = new NpgsqlCommand(
            "SELECT masked_phone, is_anonymized FROM public.customers WHERE customer_id = @cid AND outlet_id = @oid;",
            conn))
        {
            cCmd.Parameters.AddWithValue("cid", customerId);
            cCmd.Parameters.AddWithValue("oid", outletId);
            await using var cr = await cCmd.ExecuteReaderAsync(ct);
            if (!await cr.ReadAsync(ct))
            {
                return new WhatsAppCampaignResult(false, "CUSTOMER_NOT_FOUND", campaignType, null, null, "***");
            }
            maskedPhone = cr.GetString(0);
            isAnon = cr.GetBoolean(1);
        }

        if (isAnon)
        {
            return new WhatsAppCampaignResult(false, "CUSTOMER_ERASED_PRIVACY_BLOCKED", campaignType, null, null, maskedPhone);
        }

        var normalizedCampaign = campaignType.ToUpperInvariant();
        if (normalizedCampaign == "KHATA_REMINDER" && khataService is not null)
        {
            if (!await khataService.CanSendKhataReminderAsync(customerId, ownerMessagingOptInEnabled, ct))
            {
                return new WhatsAppCampaignResult(false, "KHATA_CONSENT_DENIED", normalizedCampaign, null, null, maskedPhone);
            }
        }
        else
        {
            var requiredConsent = normalizedCampaign == "EBILL" ? "DIGITAL_RECEIPT" : "MARKETING_WHATSAPP";
            await using var consCmd = new NpgsqlCommand(
                "SELECT granted FROM public.customer_consents WHERE customer_id = @cid AND consent_type = @ct;",
                conn);
            consCmd.Parameters.AddWithValue("cid", customerId);
            consCmd.Parameters.AddWithValue("ct", requiredConsent);
            var granted = await consCmd.ExecuteScalarAsync(ct) is bool g && g;
            if (!granted)
            {
                return new WhatsAppCampaignResult(false, $"CONSENT_MISSING_{requiredConsent}", normalizedCampaign, null, null, maskedPhone);
            }
        }

        var msgId = await provider.SendTemplateMessageAsync(normalizedCampaign, maskedPhone, messageText, ct);
        var dispatchId = UuidV7.NewGuid();
        await using (var ins = new NpgsqlCommand(
            """
            INSERT INTO public.whatsapp_dispatch_logs (
                dispatch_id, outlet_id, customer_id, campaign_type, recipient_masked, consent_verified, provider_message_id, status, idempotency_key)
            VALUES (@did, @oid, @cid, @cmp, @rec, TRUE, @mid, 'SENT', @ik);
            """,
            conn))
        {
            ins.Parameters.AddWithValue("did", dispatchId);
            ins.Parameters.AddWithValue("oid", outletId);
            ins.Parameters.AddWithValue("cid", customerId);
            ins.Parameters.AddWithValue("cmp", normalizedCampaign);
            ins.Parameters.AddWithValue("rec", maskedPhone);
            ins.Parameters.AddWithValue("mid", msgId);
            ins.Parameters.AddWithValue("ik", idempotencyKey);
            await ins.ExecuteNonQueryAsync(ct);
        }

        return new WhatsAppCampaignResult(true, "WHATSAPP_SENT", normalizedCampaign, dispatchId, msgId, maskedPhone);
    }

    public async Task<WaitlistOrReservationRecord> JoinWaitlistOrCreateReservationAsync(
        Guid outletId,
        string guestFullName,
        int partySize,
        DateTimeOffset reservedForUtc,
        int quotedWaitMinutes,
        long depositAmountMinor = 0,
        string? depositPaymentRef = null,
        bool isWaitlistWalkIn = true,
        CancellationToken ct = default)
    {
        var masked = PiiMasker.MaskName(guestFullName);
        var reservationId = UuidV7.NewGuid();
        var status = isWaitlistWalkIn ? "WAITLISTED" : "CONFIRMED";

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        await using (var cmd = new NpgsqlCommand(
            """
            INSERT INTO public.guest_reservations (
                reservation_id, outlet_id, guest_name_masked, party_size, reserved_for_utc,
                status, quoted_wait_minutes, deposit_amount_minor, deposit_payment_ref)
            VALUES (@rid, @oid, @gnm, @psz, @rfu, @st, @qwm, @dep, @dpr);
            """,
            conn,
            tx))
        {
            cmd.Parameters.AddWithValue("rid", reservationId);
            cmd.Parameters.AddWithValue("oid", outletId);
            cmd.Parameters.AddWithValue("gnm", masked);
            cmd.Parameters.AddWithValue("psz", partySize);
            cmd.Parameters.AddWithValue("rfu", reservedForUtc);
            cmd.Parameters.AddWithValue("st", status);
            cmd.Parameters.AddWithValue("qwm", quotedWaitMinutes);
            cmd.Parameters.AddWithValue("dep", depositAmountMinor);
            cmd.Parameters.AddWithValue("dpr", (object?)depositPaymentRef ?? DBNull.Value);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        if (depositAmountMinor > 0)
        {
            await using var defCmd = new NpgsqlCommand(
                """
                INSERT INTO public.deferred_revenue_ledger (
                    entry_id, outlet_id, instrument_type, instrument_id, invoice_id, entry_type, amount_minor, idempotency_key)
                VALUES (@eid, @oid, 'RESERVATION_DEPOSIT', @rid, NULL, 'DEFERRED_ISSUED', @amt, @ik);
                """,
                conn,
                tx);
            defCmd.Parameters.AddWithValue("eid", UuidV7.NewGuid());
            defCmd.Parameters.AddWithValue("oid", outletId);
            defCmd.Parameters.AddWithValue("rid", reservationId);
            defCmd.Parameters.AddWithValue("amt", depositAmountMinor);
            defCmd.Parameters.AddWithValue("ik", UuidV7.NewGuid());
            await defCmd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return new WaitlistOrReservationRecord(reservationId, outletId, masked, partySize, reservedForUtc, status, quotedWaitMinutes, depositAmountMinor, null, null);
    }

    public async Task<WaitlistOrReservationRecord> PingWaitlistTableReadyAsync(
        Guid outletId,
        Guid reservationId,
        DateTimeOffset utcNow,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            """
            UPDATE public.guest_reservations
            SET status = 'TABLE_READY_PINGED', ready_pinged_at_utc = @now
            WHERE outlet_id = @oid AND reservation_id = @rid
            RETURNING guest_name_masked, party_size, reserved_for_utc, status, quoted_wait_minutes, deposit_amount_minor, ready_pinged_at_utc, applied_to_invoice_id;
            """,
            conn);
        cmd.Parameters.AddWithValue("now", utcNow);
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.AddWithValue("rid", reservationId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct))
        {
            throw new InvalidOperationException("RESERVATION_NOT_FOUND");
        }
        return new WaitlistOrReservationRecord(
            reservationId,
            outletId,
            r.GetString(0),
            r.GetInt32(1),
            r.GetFieldValue<DateTimeOffset>(2),
            r.GetString(3),
            r.GetInt32(4),
            r.GetInt64(5),
            r.IsDBNull(6) ? null : r.GetFieldValue<DateTimeOffset>(6),
            r.IsDBNull(7) ? null : r.GetGuid(7));
    }

    public async Task<IReadOnlyList<WaitlistOrReservationRecord>> ListWaitlistAndReservationsAsync(
        Guid outletId,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        var list = new List<WaitlistOrReservationRecord>();
        await using var cmd = new NpgsqlCommand(
            """
            SELECT reservation_id, guest_name_masked, party_size, reserved_for_utc, status,
                   quoted_wait_minutes, deposit_amount_minor, ready_pinged_at_utc, applied_to_invoice_id
            FROM public.guest_reservations
            WHERE outlet_id = @oid
            ORDER BY reserved_for_utc ASC;
            """,
            conn);
        cmd.Parameters.AddWithValue("oid", outletId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            list.Add(new WaitlistOrReservationRecord(
                r.GetGuid(0),
                outletId,
                r.GetString(1),
                r.GetInt32(2),
                r.GetFieldValue<DateTimeOffset>(3),
                r.GetString(4),
                r.GetInt32(5),
                r.GetInt64(6),
                r.IsDBNull(7) ? null : r.GetFieldValue<DateTimeOffset>(7),
                r.IsDBNull(8) ? null : r.GetGuid(8)));
        }
        return list;
    }
}
