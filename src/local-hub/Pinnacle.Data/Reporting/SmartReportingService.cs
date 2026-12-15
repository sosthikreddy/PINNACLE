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
using Pinnacle.Domain.Analytics;
using Pinnacle.Domain.Security;

namespace Pinnacle.Data.Reporting;

public sealed record ExecutivePulseReport(
    ReportDataSource DataSource,
    OutletFreshnessStatus OutletFreshness,
    long GrossInvoicedMinor,
    long CreditNotesMinor,
    long NetSalesMinor,
    long TaxTotalMinor,
    long PriorDayKhataCollectedMinor,
    int InvoiceCount);

public sealed record RiderCodSettlementSummary(
    Guid SettlementId,
    long ExpectedCodMinor,
    long CollectedCodMinor,
    long VarianceMinor);

/// <summary>
/// Section 10.3 On-Premise Smart Reporting Service (LOCAL_LIVE provenance, exact ledger reconciliation, tip pooling &amp; anomalies).
/// </summary>
public sealed class SmartReportingService
{
    private readonly string _connectionString;

    public SmartReportingService(string connectionString) => _connectionString = connectionString;

    public async Task ApplyReportingMigrationsAsync(string migrationsDir, CancellationToken ct = default)
    {
        var files = new[]
        {
            "001_OutletCoreSchema.sql",
            "002_MenuAndOrdersSchema.sql",
            "003_AdvancedPosAndCreditNotes.sql",
            "005_CrmLoyaltyAndCustomerAuth.sql",
            "006_KhataLedgerAndShiftReconciliation.sql",
            "009_TipsRiderCodAndAnomalies.sql"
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

    public async Task<ExecutivePulseReport> GetExecutivePulseAsync(Guid outletId, DateTimeOffset utcNow, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        long gross = 0, tax = 0;
        int invCount = 0;
        await using (var invCmd = new NpgsqlCommand(
            "SELECT COALESCE(SUM(grand_total_minor), 0)::bigint, COALESCE(SUM(tax_total_minor), 0)::bigint, COUNT(*)::int FROM public.invoices WHERE outlet_id = @oid;",
            conn))
        {
            invCmd.Parameters.AddWithValue("oid", outletId);
            await using var r = await invCmd.ExecuteReaderAsync(ct);
            await r.ReadAsync(ct);
            gross = r.GetInt64(0);
            tax = r.GetInt64(1);
            invCount = r.GetInt32(2);
        }

        long cnTotal;
        await using (var cnCmd = new NpgsqlCommand(
            "SELECT COALESCE(SUM(refund_total_minor), 0)::bigint FROM public.credit_notes WHERE outlet_id = @oid;",
            conn))
        {
            cnCmd.Parameters.AddWithValue("oid", outletId);
            cnTotal = (long)(await cnCmd.ExecuteScalarAsync(ct) ?? 0L);
        }

        long khataCollected;
        await using (var khCmd = new NpgsqlCommand(
            "SELECT COALESCE(SUM(-delta_minor), 0)::bigint FROM public.khata_ledger_entries WHERE outlet_id = @oid AND entry_type = 'CREDIT_PAYMENT';",
            conn))
        {
            khCmd.Parameters.AddWithValue("oid", outletId);
            khataCollected = (long)(await khCmd.ExecuteScalarAsync(ct) ?? 0L);
        }

        return new ExecutivePulseReport(
            DataSource: ReportDataSource.LOCAL_LIVE,
            OutletFreshness: new OutletFreshnessStatus(outletId, utcNow, IsStale: false),
            GrossInvoicedMinor: gross,
            CreditNotesMinor: cnTotal,
            NetSalesMinor: gross - cnTotal,
            TaxTotalMinor: tax,
            PriorDayKhataCollectedMinor: khataCollected,
            InvoiceCount: invCount);
    }

    public async Task<IReadOnlyList<TipShareResult>> PersistTipPoolDistributionAsync(
        Guid outletId,
        Guid shiftId,
        long totalTipPoolMinor,
        IReadOnlyList<TipParticipantWeight> participants,
        CancellationToken ct = default)
    {
        var shares = BusinessOptimizationEngine.DistributeTipPoolExact(totalTipPoolMinor, participants);
        if (shares.Sum(s => s.AmountMinor) != totalTipPoolMinor)
        {
            throw new InvalidOperationException("TIP_POOL_CONSERVATION_ERROR");
        }

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        var distId = UuidV7.NewGuid();
        await using (var insD = new NpgsqlCommand(
            "INSERT INTO public.tip_pool_distributions (distribution_id, outlet_id, shift_id, total_pool_minor) VALUES (@did, @oid, @sid, @tot);",
            conn, tx))
        {
            insD.Parameters.AddWithValue("did", distId);
            insD.Parameters.AddWithValue("oid", outletId);
            insD.Parameters.AddWithValue("sid", shiftId);
            insD.Parameters.AddWithValue("tot", totalTipPoolMinor);
            await insD.ExecuteNonQueryAsync(ct);
        }

        for (var i = 0; i < shares.Count; i++)
        {
            await using var insA = new NpgsqlCommand(
                "INSERT INTO public.tip_pool_allocations (allocation_id, distribution_id, employee_user_id, weight_units, allocated_minor) VALUES (@aid, @did, @uid, @w, @amt);",
                conn, tx);
            insA.Parameters.AddWithValue("aid", UuidV7.NewGuid());
            insA.Parameters.AddWithValue("did", distId);
            insA.Parameters.AddWithValue("uid", shares[i].EmployeeUserId);
            insA.Parameters.AddWithValue("w", participants[i].WeightUnits);
            insA.Parameters.AddWithValue("amt", shares[i].AmountMinor);
            await insA.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return shares;
    }

    public async Task<RiderCodSettlementSummary> RecordRiderCodSettlementAsync(
        Guid outletId,
        Guid riderUserId,
        Guid shiftId,
        long expectedCodMinor,
        long collectedCodMinor,
        CancellationToken ct = default)
    {
        var sid = UuidV7.NewGuid();
        var variance = collectedCodMinor - expectedCodMinor;
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            @"INSERT INTO public.rider_cod_settlements (settlement_id, outlet_id, rider_user_id, shift_id, expected_cod_minor, collected_cod_minor, variance_minor)
              VALUES (@id, @oid, @rid, @shf, @exp, @col, @var);",
            conn);
        cmd.Parameters.AddWithValue("id", sid);
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.AddWithValue("rid", riderUserId);
        cmd.Parameters.AddWithValue("shf", shiftId);
        cmd.Parameters.AddWithValue("exp", expectedCodMinor);
        cmd.Parameters.AddWithValue("col", collectedCodMinor);
        cmd.Parameters.AddWithValue("var", variance);
        await cmd.ExecuteNonQueryAsync(ct);

        return new RiderCodSettlementSummary(sid, expectedCodMinor, collectedCodMinor, variance);
    }

    public async Task<IReadOnlyList<LossPreventionAnomalyAlert>> ScanAndPersistAnomaliesAsync(
        Guid outletId,
        long cashVarianceAlertThresholdMinor = 10_000,
        CancellationToken ct = default)
    {
        var alerts = new List<LossPreventionAnomalyAlert>();
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        // 1. Shift cash variance anomalies
        await using (var shfCmd = new NpgsqlCommand(
            "SELECT shift_id, opened_by_user_id, variance_minor FROM public.register_shifts WHERE outlet_id = @oid AND variance_minor IS NOT NULL AND ABS(variance_minor) >= @thr;",
            conn))
        {
            shfCmd.Parameters.AddWithValue("oid", outletId);
            shfCmd.Parameters.AddWithValue("thr", cashVarianceAlertThresholdMinor);
            await using var r = await shfCmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                alerts.Add(new LossPreventionAnomalyAlert(
                    "SHIFT_CASH_VARIANCE_SPIKE",
                    "HIGH",
                    r.GetGuid(1),
                    $"Shift {r.GetGuid(0)} recorded cash variance {r.GetInt64(2)} minor units."));
            }
        }

        // 2. Rider COD shortfalls
        await using (var codCmd = new NpgsqlCommand(
            "SELECT rider_user_id, variance_minor FROM public.rider_cod_settlements WHERE outlet_id = @oid AND variance_minor < 0;",
            conn))
        {
            codCmd.Parameters.AddWithValue("oid", outletId);
            await using var r = await codCmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                alerts.Add(new LossPreventionAnomalyAlert(
                    "RIDER_COD_SHORTFALL",
                    "HIGH",
                    r.GetGuid(0),
                    $"Rider {r.GetGuid(0)} COD shortfall {r.GetInt64(1)} minor units."));
            }
        }

        // 3. Frequent Audit / Credit Notes / Phone-Farming / No-Sale drawer spikes
        await using (var audCmd = new NpgsqlCommand(
            @"SELECT action, actor_user_id, COUNT(*)::int
              FROM public.audit_events
              WHERE outlet_id = @oid AND action IN ('CREDIT_NOTE_ISSUED', 'LOSS_PREVENTION_PHONE_FARMING_ALERT', 'NO_SALE_DRAWER_OPEN')
              GROUP BY action, actor_user_id;",
            conn))
        {
            audCmd.Parameters.AddWithValue("oid", outletId);
            await using var r = await audCmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var action = r.GetString(0);
                var actor = r.GetGuid(1);
                var count = r.GetInt32(2);
                if (action == "LOSS_PREVENTION_PHONE_FARMING_ALERT" || count >= 3)
                {
                    alerts.Add(new LossPreventionAnomalyAlert(
                        action == "CREDIT_NOTE_ISSUED" ? "EXCESSIVE_REFUNDS_BY_ACTOR" : action,
                        "MEDIUM",
                        actor,
                        $"Actor {actor} triggered '{action}' ({count} times)."));
                }
            }
        }

        foreach (var a in alerts)
        {
            await using var ins = new NpgsqlCommand(
                @"INSERT INTO public.loss_prevention_anomalies (anomaly_id, outlet_id, anomaly_type, severity, actor_user_id, summary)
                  VALUES (@id, @oid, @tp, @sv, @act, @sum);",
                conn);
            ins.Parameters.AddWithValue("id", UuidV7.NewGuid());
            ins.Parameters.AddWithValue("oid", outletId);
            ins.Parameters.AddWithValue("tp", a.AnomalyType);
            ins.Parameters.AddWithValue("sv", a.Severity);
            ins.Parameters.AddWithValue("act", (object?)a.ActorUserId ?? DBNull.Value);
            ins.Parameters.AddWithValue("sum", a.Summary);
            await ins.ExecuteNonQueryAsync(ct);
        }

        return alerts;
    }
}
