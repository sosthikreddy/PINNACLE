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
using Npgsql;
using Pinnacle.Domain.Security;

namespace Pinnacle.Data.Khata;

public sealed record KhataAccountState(
    Guid KhataAccountId,
    Guid OutletId,
    Guid CustomerId,
    long CreditLimitMinor,
    long CurrentBalanceMinor,
    int PaymentTermsDays,
    string Status);

public sealed record KhataRepaymentReceipt(
    Guid EntryId,
    string ReceiptNumber,
    long AmountPaidMinor,
    long BalanceAfterMinor,
    bool ReplayedFromIdempotency);

public sealed record KhataAgingSummary(
    long Bucket0To15DaysMinor,
    long Bucket16To30DaysMinor,
    long Bucket31To60DaysMinor,
    long Bucket60PlusDaysMinor)
{
    public long TotalOutstandingMinor =>
        Bucket0To15DaysMinor + Bucket16To30DaysMinor + Bucket31To60DaysMinor + Bucket60PlusDaysMinor;
}

public sealed record KhataCustomerAgingRow(
    Guid KhataAccountId,
    Guid CustomerId,
    string MaskedName,
    string MaskedPhone,
    long CreditLimitMinor,
    long CurrentBalanceMinor,
    long Bucket0To15DaysMinor,
    long Bucket16To30DaysMinor,
    long Bucket31To60DaysMinor,
    long Bucket60PlusDaysMinor,
    string Status);

public sealed record ShiftRevenueAndDrawerReconciliation(
    Guid ShiftId,
    long OpeningFloatMinor,
    long TodaySalesRevenueMinor,
    long TodayCashSalesMinor,
    long KhataCashCollectionsMinor,
    long KhataNonCashCollectionsMinor,
    long CashRefundsTodayMinor,
    long ExpectedCashDrawerMinor,
    long CountedCashDrawerMinor,
    long DrawerVarianceMinor,
    long PettyCashPayoutsMinor = 0,
    long CashAdvanceDepositsMinor = 0);

/// <summary>
/// Section 10.4 Serializable double-entry Khata credit ledger separating Today Sales Revenue from Prior-Day Khata Collections.
/// </summary>
public sealed class KhataLedgerService
{
    private readonly string _connectionString;

    public KhataLedgerService(string connectionString) => _connectionString = connectionString;

    public async Task ApplyKhataMigrationsAsync(string migrationsDir, CancellationToken ct = default)
    {
        var files = new[]
        {
            "001_OutletCoreSchema.sql",
            "002_MenuAndOrdersSchema.sql",
            "003_AdvancedPosAndCreditNotes.sql",
            "005_CrmLoyaltyAndCustomerAuth.sql",
            "006_KhataLedgerAndShiftReconciliation.sql"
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

    public async Task<KhataAccountState> OpenAccountAsync(
        Guid outletId,
        Guid customerId,
        long creditLimitMinor,
        int paymentTermsDays = 30,
        CancellationToken ct = default)
    {
        var accId = UuidV7.NewGuid();
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            @"INSERT INTO public.khata_accounts (khata_account_id, outlet_id, customer_id, credit_limit_minor, payment_terms_days)
              VALUES (@id, @oid, @cid, @lim, @days)
              ON CONFLICT (outlet_id, customer_id) DO UPDATE SET credit_limit_minor = EXCLUDED.credit_limit_minor, updated_at_utc = NOW()
              RETURNING khata_account_id, outlet_id, customer_id, credit_limit_minor, current_balance_minor, payment_terms_days, status;",
            conn);
        cmd.Parameters.AddWithValue("id", accId);
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.AddWithValue("cid", customerId);
        cmd.Parameters.AddWithValue("lim", creditLimitMinor);
        cmd.Parameters.AddWithValue("days", paymentTermsDays);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        await r.ReadAsync(ct);
        return new KhataAccountState(r.GetGuid(0), r.GetGuid(1), r.GetGuid(2), r.GetInt64(3), r.GetInt64(4), r.GetInt32(5), r.GetString(6));
    }

    public async Task<long> PostBillToKhataAsync(
        Guid idempotencyKey,
        Guid outletId,
        Guid khataAccountId,
        Guid invoiceId,
        long debitAmountMinor,
        AuthorizationSubject actor,
        DateTimeOffset invoicedAtUtc,
        CancellationToken ct = default)
    {
        if (debitAmountMinor <= 0) throw new ArgumentOutOfRangeException(nameof(debitAmountMinor));

        var baseDecision = RbacPolicyEngine.Evaluate(actor, outletId, Permissions.KhataPostDebit, DateTimeOffset.UtcNow);
        if (!baseDecision.Allowed) throw new UnauthorizedAccessException($"{baseDecision.DenialCode}: {baseDecision.Message}");

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        await using (var dup = new NpgsqlCommand("SELECT balance_after_minor FROM public.khata_ledger_entries WHERE idempotency_key = @ik;", conn, tx))
        {
            dup.Parameters.AddWithValue("ik", idempotencyKey);
            if (await dup.ExecuteScalarAsync(ct) is long prevBal)
            {
                await tx.CommitAsync(ct);
                return prevBal;
            }
        }

        long limit, balance;
        string status;
        await using (var sel = new NpgsqlCommand(
            "SELECT credit_limit_minor, current_balance_minor, status FROM public.khata_accounts WHERE khata_account_id = @aid AND outlet_id = @oid FOR UPDATE;",
            conn, tx))
        {
            sel.Parameters.AddWithValue("aid", khataAccountId);
            sel.Parameters.AddWithValue("oid", outletId);
            await using var r = await sel.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) throw new InvalidOperationException("Khata account not found.");
            limit = r.GetInt64(0);
            balance = r.GetInt64(1);
            status = r.GetString(2);
        }

        if (status == "FROZEN") throw new InvalidOperationException("KHATA_ACCOUNT_FROZEN: Account is frozen.");

        var newBalance = checked(balance + debitAmountMinor);
        var isOverLimit = newBalance > limit;
        if (isOverLimit)
        {
            var ovrDecision = RbacPolicyEngine.Evaluate(actor, outletId, Permissions.KhataPostOverLimit, DateTimeOffset.UtcNow);
            if (!ovrDecision.Allowed)
            {
                throw new UnauthorizedAccessException($"KHATA_OVER_LIMIT_OVERRIDE_REQUIRED: {ovrDecision.Message}");
            }
        }

        var nextStatus = isOverLimit ? "OVER_LIMIT" : "ACTIVE";
        await using (var upd = new NpgsqlCommand(
            "UPDATE public.khata_accounts SET current_balance_minor = @bal, status = @st, updated_at_utc = NOW() WHERE khata_account_id = @aid;",
            conn, tx))
        {
            upd.Parameters.AddWithValue("bal", newBalance);
            upd.Parameters.AddWithValue("st", nextStatus);
            upd.Parameters.AddWithValue("aid", khataAccountId);
            await upd.ExecuteNonQueryAsync(ct);
        }

        await using (var insEntry = new NpgsqlCommand(
            @"INSERT INTO public.khata_ledger_entries
              (entry_id, outlet_id, khata_account_id, invoice_id, entry_type, delta_minor, balance_after_minor, override_approval_id, idempotency_key, occurred_at_utc)
              VALUES (@eid, @oid, @aid, @iid, 'DEBIT_BILL', @d, @bal, @ovr, @ik, @occ);",
            conn, tx))
        {
            insEntry.Parameters.AddWithValue("eid", UuidV7.NewGuid());
            insEntry.Parameters.AddWithValue("oid", outletId);
            insEntry.Parameters.AddWithValue("aid", khataAccountId);
            insEntry.Parameters.AddWithValue("iid", invoiceId);
            insEntry.Parameters.AddWithValue("d", debitAmountMinor);
            insEntry.Parameters.AddWithValue("bal", newBalance);
            insEntry.Parameters.AddWithValue("ovr", (object?)actor.OverrideTicket?.TokenId ?? DBNull.Value);
            insEntry.Parameters.AddWithValue("ik", idempotencyKey);
            insEntry.Parameters.AddWithValue("occ", invoicedAtUtc);
            await insEntry.ExecuteNonQueryAsync(ct);
        }

        await using (var insAlloc = new NpgsqlCommand(
            @"INSERT INTO public.khata_invoice_allocations (allocation_id, outlet_id, khata_account_id, invoice_id, original_debit_minor, invoiced_at_utc)
              VALUES (@alid, @oid, @aid, @iid, @amt, @inv);",
            conn, tx))
        {
            insAlloc.Parameters.AddWithValue("alid", UuidV7.NewGuid());
            insAlloc.Parameters.AddWithValue("oid", outletId);
            insAlloc.Parameters.AddWithValue("aid", khataAccountId);
            insAlloc.Parameters.AddWithValue("iid", invoiceId);
            insAlloc.Parameters.AddWithValue("amt", debitAmountMinor);
            insAlloc.Parameters.AddWithValue("inv", invoicedAtUtc);
            await insAlloc.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return newBalance;
    }

    public async Task<KhataRepaymentReceipt> RecordRepaymentAsync(
        Guid idempotencyKey,
        Guid outletId,
        Guid khataAccountId,
        Guid shiftId,
        string tenderMode,
        long amountPaidMinor,
        AuthorizationSubject actor,
        Guid? targetInvoiceId = null,
        CancellationToken ct = default)
    {
        if (amountPaidMinor <= 0) throw new ArgumentOutOfRangeException(nameof(amountPaidMinor));
        var dec = RbacPolicyEngine.Evaluate(actor, outletId, Permissions.KhataRepayment, DateTimeOffset.UtcNow);
        if (!dec.Allowed) throw new UnauthorizedAccessException($"{dec.DenialCode}: {dec.Message}");

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        await using (var dup = new NpgsqlCommand(
            "SELECT entry_id, receipt_number, delta_minor, balance_after_minor FROM public.khata_ledger_entries WHERE idempotency_key = @ik;",
            conn, tx))
        {
            dup.Parameters.AddWithValue("ik", idempotencyKey);
            await using var r = await dup.ExecuteReaderAsync(ct);
            if (await r.ReadAsync(ct))
            {
                var cached = new KhataRepaymentReceipt(r.GetGuid(0), r.GetString(1), Math.Abs(r.GetInt64(2)), r.GetInt64(3), true);
                await tx.CommitAsync(ct);
                return cached;
            }
        }

        long limit, balance;
        await using (var selAcc = new NpgsqlCommand(
            "SELECT credit_limit_minor, current_balance_minor FROM public.khata_accounts WHERE khata_account_id = @aid AND outlet_id = @oid FOR UPDATE;",
            conn, tx))
        {
            selAcc.Parameters.AddWithValue("aid", khataAccountId);
            selAcc.Parameters.AddWithValue("oid", outletId);
            await using var r = await selAcc.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) throw new InvalidOperationException("Khata account not found.");
            limit = r.GetInt64(0);
            balance = r.GetInt64(1);
        }

        if (amountPaidMinor > balance)
        {
            throw new InvalidOperationException($"REPAYMENT_EXCEEDS_BALANCE: Payment {amountPaidMinor} > outstanding {balance}.");
        }

        // Load unpaid invoice allocations either explicitly targeted or strict FIFO
        var allocations = new List<(Guid AllocId, long Remaining)>();
        var allocSql = targetInvoiceId.HasValue
            ? "SELECT allocation_id, (original_debit_minor - settled_minor - reversed_minor) FROM public.khata_invoice_allocations WHERE khata_account_id = @aid AND invoice_id = @iid FOR UPDATE;"
            : "SELECT allocation_id, (original_debit_minor - settled_minor - reversed_minor) FROM public.khata_invoice_allocations WHERE khata_account_id = @aid AND (original_debit_minor - settled_minor - reversed_minor) > 0 ORDER BY invoiced_at_utc ASC FOR UPDATE;";

        await using (var selAllocs = new NpgsqlCommand(allocSql, conn, tx))
        {
            selAllocs.Parameters.AddWithValue("aid", khataAccountId);
            if (targetInvoiceId.HasValue) selAllocs.Parameters.AddWithValue("iid", targetInvoiceId.Value);
            await using var r = await selAllocs.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                if (r.GetInt64(1) > 0) allocations.Add((r.GetGuid(0), r.GetInt64(1)));
            }
        }

        var leftToApply = amountPaidMinor;
        foreach (var (allocId, rem) in allocations)
        {
            if (leftToApply <= 0) break;
            var apply = Math.Min(rem, leftToApply);
            await using var updAlloc = new NpgsqlCommand(
                "UPDATE public.khata_invoice_allocations SET settled_minor = settled_minor + @ap WHERE allocation_id = @id;",
                conn, tx);
            updAlloc.Parameters.AddWithValue("ap", apply);
            updAlloc.Parameters.AddWithValue("id", allocId);
            await updAlloc.ExecuteNonQueryAsync(ct);
            leftToApply -= apply;
        }

        var newBalance = balance - amountPaidMinor;
        var nextStatus = newBalance > limit ? "OVER_LIMIT" : "ACTIVE";
        await using (var updAcc = new NpgsqlCommand(
            "UPDATE public.khata_accounts SET current_balance_minor = @bal, status = @st, updated_at_utc = NOW() WHERE khata_account_id = @aid;",
            conn, tx))
        {
            updAcc.Parameters.AddWithValue("bal", newBalance);
            updAcc.Parameters.AddWithValue("st", nextStatus);
            updAcc.Parameters.AddWithValue("aid", khataAccountId);
            await updAcc.ExecuteNonQueryAsync(ct);
        }

        await using (var initSeq = new NpgsqlCommand(
            "INSERT INTO public.khata_settlement_sequences (outlet_id, series_prefix, last_sequence_no) VALUES (@oid, 'KH', 0) ON CONFLICT DO NOTHING;",
            conn, tx))
        {
            initSeq.Parameters.AddWithValue("oid", outletId);
            await initSeq.ExecuteNonQueryAsync(ct);
        }

        long seqNo;
        await using (var incSeq = new NpgsqlCommand(
            "UPDATE public.khata_settlement_sequences SET last_sequence_no = last_sequence_no + 1 WHERE outlet_id = @oid RETURNING last_sequence_no;",
            conn, tx))
        {
            incSeq.Parameters.AddWithValue("oid", outletId);
            seqNo = (long)(await incSeq.ExecuteScalarAsync(ct))!;
        }

        var entryId = UuidV7.NewGuid();
        var receiptNum = $"KH-{seqNo:D6}";

        await using (var ins = new NpgsqlCommand(
            @"INSERT INTO public.khata_ledger_entries
              (entry_id, outlet_id, khata_account_id, invoice_id, shift_id, entry_type, delta_minor, balance_after_minor, receipt_number, tender_mode, idempotency_key)
              VALUES (@eid, @oid, @aid, @iid, @sid, 'CREDIT_PAYMENT', @d, @bal, @rec, @tm, @ik);",
            conn, tx))
        {
            ins.Parameters.AddWithValue("eid", entryId);
            ins.Parameters.AddWithValue("oid", outletId);
            ins.Parameters.AddWithValue("aid", khataAccountId);
            ins.Parameters.AddWithValue("iid", (object?)targetInvoiceId ?? DBNull.Value);
            ins.Parameters.AddWithValue("sid", shiftId);
            ins.Parameters.AddWithValue("d", -amountPaidMinor);
            ins.Parameters.AddWithValue("bal", newBalance);
            ins.Parameters.AddWithValue("rec", receiptNum);
            ins.Parameters.AddWithValue("tm", tenderMode);
            ins.Parameters.AddWithValue("ik", idempotencyKey);
            await ins.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return new KhataRepaymentReceipt(entryId, receiptNum, amountPaidMinor, newBalance, ReplayedFromIdempotency: false);
    }

    public async Task<long> ReverseKhataDebitForCreditNoteAsync(
        Guid idempotencyKey,
        Guid outletId,
        Guid khataAccountId,
        Guid invoiceId,
        Guid creditNoteId,
        long reverseAmountMinor,
        CancellationToken ct = default)
    {
        if (reverseAmountMinor <= 0) throw new ArgumentOutOfRangeException(nameof(reverseAmountMinor));

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        long limit, balance;
        await using (var selAcc = new NpgsqlCommand(
            "SELECT credit_limit_minor, current_balance_minor FROM public.khata_accounts WHERE khata_account_id = @aid FOR UPDATE;",
            conn, tx))
        {
            selAcc.Parameters.AddWithValue("aid", khataAccountId);
            await using var r = await selAcc.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) throw new InvalidOperationException("Khata account not found.");
            limit = r.GetInt64(0);
            balance = r.GetInt64(1);
        }

        if (reverseAmountMinor > balance)
        {
            throw new InvalidOperationException("KHATA_REVERSAL_EXCEEDS_BALANCE");
        }

        await using (var updAlloc = new NpgsqlCommand(
            @"UPDATE public.khata_invoice_allocations
              SET reversed_minor = reversed_minor + @amt
              WHERE khata_account_id = @aid AND invoice_id = @iid AND (original_debit_minor - settled_minor - reversed_minor) >= @amt;",
            conn, tx))
        {
            updAlloc.Parameters.AddWithValue("amt", reverseAmountMinor);
            updAlloc.Parameters.AddWithValue("aid", khataAccountId);
            updAlloc.Parameters.AddWithValue("iid", invoiceId);
            if (await updAlloc.ExecuteNonQueryAsync(ct) != 1)
            {
                throw new InvalidOperationException("Insufficient unsettled Khata allocation for reversal.");
            }
        }

        var newBalance = balance - reverseAmountMinor;
        var nextStatus = newBalance > limit ? "OVER_LIMIT" : "ACTIVE";
        await using (var updAcc = new NpgsqlCommand(
            "UPDATE public.khata_accounts SET current_balance_minor = @bal, status = @st, updated_at_utc = NOW() WHERE khata_account_id = @aid;",
            conn, tx))
        {
            updAcc.Parameters.AddWithValue("bal", newBalance);
            updAcc.Parameters.AddWithValue("st", nextStatus);
            updAcc.Parameters.AddWithValue("aid", khataAccountId);
            await updAcc.ExecuteNonQueryAsync(ct);
        }

        await using (var ins = new NpgsqlCommand(
            @"INSERT INTO public.khata_ledger_entries
              (entry_id, outlet_id, khata_account_id, invoice_id, credit_note_id, entry_type, delta_minor, balance_after_minor, idempotency_key)
              VALUES (@eid, @oid, @aid, @iid, @cnid, 'CREDIT_NOTE_REVERSAL', @d, @bal, @ik);",
            conn, tx))
        {
            ins.Parameters.AddWithValue("eid", UuidV7.NewGuid());
            ins.Parameters.AddWithValue("oid", outletId);
            ins.Parameters.AddWithValue("aid", khataAccountId);
            ins.Parameters.AddWithValue("iid", invoiceId);
            ins.Parameters.AddWithValue("cnid", creditNoteId);
            ins.Parameters.AddWithValue("d", -reverseAmountMinor);
            ins.Parameters.AddWithValue("bal", newBalance);
            ins.Parameters.AddWithValue("ik", idempotencyKey);
            await ins.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return newBalance;
    }

    public async Task<KhataAgingSummary> GetAgingSummaryAsync(Guid outletId, DateTimeOffset asOfUtc, CancellationToken ct = default)
    {
        var accounts = await GetMaskedKhataAgingAccountsAsync(outletId, asOfUtc, ct);
        return new KhataAgingSummary(
            accounts.Sum(a => a.Bucket0To15DaysMinor),
            accounts.Sum(a => a.Bucket16To30DaysMinor),
            accounts.Sum(a => a.Bucket31To60DaysMinor),
            accounts.Sum(a => a.Bucket60PlusDaysMinor));
    }

    public async Task<IReadOnlyList<KhataCustomerAgingRow>> GetMaskedKhataAgingAccountsAsync(
        Guid outletId,
        DateTimeOffset asOfUtc,
        CancellationToken ct = default)
    {
        var map = new Dictionary<Guid, (Guid CustId, string MName, string MPhone, long Limit, long Bal, string Status, long B0, long B16, long B31, long B61)>();
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        await using (var accCmd = new NpgsqlCommand(
            @"SELECT k.khata_account_id, k.customer_id, c.masked_name, c.masked_phone, k.credit_limit_minor, k.current_balance_minor, k.status
              FROM public.khata_accounts k
              JOIN public.customers c ON c.customer_id = k.customer_id
              WHERE k.outlet_id = @oid
              ORDER BY k.current_balance_minor DESC;",
            conn))
        {
            accCmd.Parameters.AddWithValue("oid", outletId);
            await using var r = await accCmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                map[r.GetGuid(0)] = (r.GetGuid(1), r.GetString(2), r.GetString(3), r.GetInt64(4), r.GetInt64(5), r.GetString(6), 0, 0, 0, 0);
            }
        }

        await using (var cmd = new NpgsqlCommand(
            @"SELECT khata_account_id, (original_debit_minor - settled_minor - reversed_minor), invoiced_at_utc
              FROM public.khata_invoice_allocations
              WHERE outlet_id = @oid AND (original_debit_minor - settled_minor - reversed_minor) > 0;",
            conn))
        {
            cmd.Parameters.AddWithValue("oid", outletId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var aid = r.GetGuid(0);
                var unpaid = r.GetInt64(1);
                var invUtc = r.GetFieldValue<DateTimeOffset>(2);
                var days = Math.Max(0, (int)Math.Floor((asOfUtc - invUtc).TotalDays));
                if (!map.TryGetValue(aid, out var cur)) continue;
                if (days <= 15) cur.B0 += unpaid;
                else if (days <= 30) cur.B16 += unpaid;
                else if (days <= 60) cur.B31 += unpaid;
                else cur.B61 += unpaid;
                map[aid] = cur;
            }
        }

        return map.Select(kv => new KhataCustomerAgingRow(
            kv.Key, kv.Value.CustId, kv.Value.MName, kv.Value.MPhone, kv.Value.Limit, kv.Value.Bal,
            kv.Value.B0, kv.Value.B16, kv.Value.B31, kv.Value.B61, kv.Value.Status)).ToArray();
    }

    public async Task<ShiftRevenueAndDrawerReconciliation> ReconcileShiftAsync(
        Guid outletId,
        Guid shiftId,
        long countedCashDrawerMinor,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        return await ComputeShiftReconciliationAsync(conn, outletId, shiftId, countedCashDrawerMinor, ct);
    }

    internal static async Task<ShiftRevenueAndDrawerReconciliation> ComputeShiftReconciliationAsync(
        NpgsqlConnection conn,
        Guid? outletId,
        Guid shiftId,
        long countedCashDrawerMinor,
        CancellationToken ct = default,
        NpgsqlTransaction? tx = null)
    {
        var resolvedOutletId = outletId;
        if (!resolvedOutletId.HasValue)
        {
            await using var findOid = new NpgsqlCommand("SELECT outlet_id FROM public.register_shifts WHERE shift_id = @sid;", conn, tx);
            findOid.Parameters.AddWithValue("sid", shiftId);
            var oidObj = await findOid.ExecuteScalarAsync(ct);
            if (oidObj is not Guid foundOid) throw new InvalidOperationException("Shift not found.");
            resolvedOutletId = foundOid;
        }

        async Task<long> Query(string sql)
        {
            await using var c = new NpgsqlCommand(sql, conn, tx);
            c.Parameters.AddWithValue("oid", resolvedOutletId.Value);
            c.Parameters.AddWithValue("sid", shiftId);
            return (long)(await c.ExecuteScalarAsync(ct) ?? 0L);
        }

        async Task<long> QueryIfTableExists(string tableName, string sql)
        {
            await using var chk = new NpgsqlCommand("SELECT to_regclass(@t) IS NOT NULL;", conn, tx);
            chk.Parameters.AddWithValue("t", $"public.{tableName}");
            if (!Convert.ToBoolean(await chk.ExecuteScalarAsync(ct))) return 0L;
            return await Query(sql);
        }

        await using var floatCmd = new NpgsqlCommand("SELECT opening_float_minor FROM public.register_shifts WHERE outlet_id = @oid AND shift_id = @sid;", conn, tx);
        floatCmd.Parameters.AddWithValue("oid", resolvedOutletId.Value);
        floatCmd.Parameters.AddWithValue("sid", shiftId);
        var floatObj = await floatCmd.ExecuteScalarAsync(ct) ?? throw new InvalidOperationException("Shift not found.");
        var openingFloat = (long)floatObj;

        // Today Sales Revenue is strictly shift invoices minus credit notes in this shift (excludes Prior-Day Khata Collections & Petty Cash)
        var grossSales = await QueryIfTableExists("invoices", "SELECT COALESCE(SUM(grand_total_minor), 0)::bigint FROM public.invoices WHERE outlet_id = @oid AND shift_id = @sid;");
        var cnRefundsTotal = await QueryIfTableExists("credit_note_refunds", "SELECT COALESCE(SUM(amount_minor), 0)::bigint FROM public.credit_note_refunds WHERE outlet_id = @oid AND shift_id = @sid;");
        var todaySalesRevenue = grossSales - cnRefundsTotal;

        var cashSales = await QueryIfTableExists("payments", "SELECT COALESCE(SUM(amount_minor), 0)::bigint FROM public.payments WHERE outlet_id = @oid AND shift_id = @sid AND tender_mode = 'CASH';");
        var khataCashCollected = await QueryIfTableExists("khata_ledger_entries", "SELECT COALESCE(SUM(-delta_minor), 0)::bigint FROM public.khata_ledger_entries WHERE outlet_id = @oid AND shift_id = @sid AND entry_type = 'CREDIT_PAYMENT' AND tender_mode = 'CASH';");
        var khataNonCashCollected = await QueryIfTableExists("khata_ledger_entries", "SELECT COALESCE(SUM(-delta_minor), 0)::bigint FROM public.khata_ledger_entries WHERE outlet_id = @oid AND shift_id = @sid AND entry_type = 'CREDIT_PAYMENT' AND tender_mode <> 'CASH';");
        var cashRefunds = await QueryIfTableExists("credit_note_refunds", "SELECT COALESCE(SUM(amount_minor), 0)::bigint FROM public.credit_note_refunds WHERE outlet_id = @oid AND shift_id = @sid AND tender_mode = 'CASH';");
        var pettyCashPayouts = await QueryIfTableExists("petty_cash_vouchers", "SELECT COALESCE(SUM(amount_minor), 0)::bigint FROM public.petty_cash_vouchers WHERE outlet_id = @oid AND shift_id = @sid;");

        long cashAdvanceDeposits = 0;
        await using (var chkAdvCol = new NpgsqlCommand(
            "SELECT EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema = 'public' AND table_name = 'deferred_revenue_ledger' AND column_name = 'shift_id');",
            conn, tx))
        {
            if (Convert.ToBoolean(await chkAdvCol.ExecuteScalarAsync(ct)))
            {
                cashAdvanceDeposits = await Query(
                    "SELECT COALESCE(SUM(amount_minor), 0)::bigint FROM public.deferred_revenue_ledger WHERE outlet_id = @oid AND shift_id = @sid AND entry_type = 'DEFERRED_ISSUED' AND COALESCE(tender_mode, 'CASH') = 'CASH';");
            }
        }

        var expectedDrawer = openingFloat + cashSales + khataCashCollected + cashAdvanceDeposits - cashRefunds - pettyCashPayouts;
        var variance = countedCashDrawerMinor - expectedDrawer;
        return new ShiftRevenueAndDrawerReconciliation(
            shiftId, openingFloat, todaySalesRevenue, cashSales, khataCashCollected,
            khataNonCashCollected, cashRefunds, expectedDrawer, countedCashDrawerMinor, variance, pettyCashPayouts, cashAdvanceDeposits);
    }

    public async Task<bool> CanSendKhataReminderAsync(Guid customerId, bool ownerMessagingOptIn, CancellationToken ct = default)
    {
        if (!ownerMessagingOptIn) return false;
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            "SELECT granted FROM public.customer_consents WHERE customer_id = @cid AND consent_type = 'KHATA_REMINDER';",
            conn);
        cmd.Parameters.AddWithValue("cid", customerId);
        return await cmd.ExecuteScalarAsync(ct) is bool g && g;
    }
}
