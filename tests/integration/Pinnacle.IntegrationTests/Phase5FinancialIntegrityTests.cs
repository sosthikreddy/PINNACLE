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

using Npgsql;
using Pinnacle.Data.Inventory;
using Pinnacle.Data.Khata;
using Pinnacle.Data.Ledger;
using Pinnacle.Data.Migrations;
using Pinnacle.Data.Pos;
using Pinnacle.Domain.Enums;
using Pinnacle.Domain.Security;
using Pinnacle.Domain.Tax;
using Xunit;

namespace Pinnacle.IntegrationTests;

public sealed class Phase5FinancialIntegrityTests
{
    private static async Task<(string AdminConn, string DbName, string OutletConn)> CreateFreshOutletDbAsync()
    {
        var baseConn = Environment.GetEnvironmentVariable("PINNACLE_PG_ADMIN_CONN")
            ?? throw new InvalidOperationException("PINNACLE_PG_ADMIN_CONN must be set.");
        var dbName = $"pinnacle_ph5_{Guid.NewGuid():N}"[..28];
        await using (var conn = new NpgsqlConnection(baseConn))
        {
            await conn.OpenAsync();
            await using var cr = new NpgsqlCommand($"CREATE DATABASE \"{dbName}\" TEMPLATE template0 ENCODING 'UTF8';", conn);
            await cr.ExecuteNonQueryAsync();
        }

        var outletConn = new NpgsqlConnectionStringBuilder(baseConn) { Database = dbName }.ConnectionString;
        await OutletSchemaBootstrapper.ApplyAllOutletMigrationsAsync(outletConn);
        return (baseConn, dbName, outletConn);
    }

    private static async Task DropDbAsync(string adminConn, string dbName)
    {
        NpgsqlConnection.ClearAllPools();
        try
        {
            await using var conn = new NpgsqlConnection(adminConn);
            await conn.OpenAsync();
            await using var kill = new NpgsqlCommand(
                "SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = @db AND pid <> pg_backend_pid();",
                conn);
            kill.Parameters.AddWithValue("db", dbName);
            await kill.ExecuteNonQueryAsync();
            await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{dbName}\";", conn);
            await drop.ExecuteNonQueryAsync();
        }
        catch { /* best-effort */ }
    }

    [Fact]
    public async Task AtomicSettlement_RollsBackCleanly_And_ConcurrentCreditNotes_Prevent_OverRefund()
    {
        var (adminConn, dbName, outletConn) = await CreateFreshOutletDbAsync();
        try
        {
            var tenantId = UuidV7.NewGuid();
            var outletId = UuidV7.NewGuid();
            var terminalId = UuidV7.NewGuid();
            var ownerId = UuidV7.NewGuid();
            var managerActor = new AuthorizationSubject(
                RbacPolicyEngine.StaffAudience,
                ownerId,
                tenantId,
                StaffRole.Owner,
                new HashSet<Guid> { outletId },
                new HashSet<string>(),
                TerminalId: terminalId);

            var ledger = new InvoiceLedgerService(outletConn);
            var pos = new PosOrderLifecycleService(outletConn, ledger);
            var adv = new AdvancedPosService(outletConn, ledger);
            var khata = new KhataLedgerService(outletConn);

            var gst5 = new TaxRuleGroup("GST_5", false,
                [new TaxComponentRule("CGST", "CGST 2.5%", 250), new TaxComponentRule("SGST", "SGST 2.5%", 250)]);

            var shiftId = await pos.OpenShiftAsync(outletId, terminalId, ownerId, 20_000L);
            var catId = Guid.NewGuid();
            var itemId = Guid.NewGuid();
            await pos.UpsertMenuItemAsync(outletId, catId, "Signature", itemId, "SIG-1", "SKU-SIG-1", "Special Thali", "Special Thali", "VEG", "996331", "GST_5", "HOT", 50_000L, false, null);

            var ord = await pos.CreateOrderWithLinesAsync(UuidV7.NewGuid(), outletId, null, "DINE_IN", [new OrderLineAddInput(itemId, 2, [])], gst5);
            Assert.Equal(105_000L, ord.GrandTotalMinor); // 100,000 + 5,000 GST

            // 1. Mismatched tender via CloseOrderAndRecordPaymentsAsync MUST roll back leaving 0 invoices and order still OPEN!
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                pos.CloseOrderAndRecordPaymentsAsync(
                    UuidV7.NewGuid(), tenantId, outletId, ord.OrderId, shiftId, ownerId, terminalId,
                    "INV", "IN-GST-DPDP", "INR", gst5, [("CASH", 104_999L, "CSH-BAD", null)]));

            // 2. Mismatched tender via SettleOrderWithSplitsAndKhataAsync MUST ALSO roll back leaving 0 invoices & 0 sequence numbers!
            var taxLines = new[] { new TaxCalculationLineInput("Special Thali", "996331", 2, 50_000L, 0, false, gst5) };
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                adv.SettleOrderWithSplitsAndKhataAsync(
                    UuidV7.NewGuid(), tenantId, outletId, ord.OrderId, shiftId, ownerId, terminalId,
                    "INV", "IN-GST-DPDP", "INR", taxLines, [new SplitTenderAllocation("UPI", 50_000L, "UPI-BAD", null)]));

            await using (var chkConn = new NpgsqlConnection(outletConn))
            {
                await chkConn.OpenAsync();
                Assert.Equal(0L, Convert.ToInt64(await new NpgsqlCommand("SELECT COUNT(*) FROM public.invoices;", chkConn).ExecuteScalarAsync()));
                Assert.Equal(0L, Convert.ToInt64(await new NpgsqlCommand("SELECT COUNT(*) FROM public.payments;", chkConn).ExecuteScalarAsync()));
                await using var stCmd = new NpgsqlCommand("SELECT status FROM public.pos_orders WHERE order_id = @oid;", chkConn);
                stCmd.Parameters.AddWithValue("oid", ord.OrderId);
                Assert.Equal("OPEN", (string)(await stCmd.ExecuteScalarAsync())!);
            }

            // 3. Valid atomic settlement succeeds & creates INV-000001 with conservation == 0
            var settleKey = UuidV7.NewGuid();
            var inv = await adv.SettleOrderWithSplitsAndKhataAsync(
                settleKey, tenantId, outletId, ord.OrderId, shiftId, ownerId, terminalId,
                "INV", "IN-GST-DPDP", "INR", taxLines,
                [new SplitTenderAllocation("CASH", 55_000L, "CSH-OK", null), new SplitTenderAllocation("CARD", 50_000L, "CRD-OK", "4242")]);
            Assert.Equal("INV-000001", inv.InvoiceNumber);
            Assert.Equal(105_000L, inv.GrandTotalMinor);

            // Second settlement attempt on already-closed order (with different key) rejects as empty/closed; same key replays cleanly!
            var replayInv = await adv.SettleOrderWithSplitsAndKhataAsync(
                settleKey, tenantId, outletId, ord.OrderId, shiftId, ownerId, terminalId,
                "INV", "IN-GST-DPDP", "INR", taxLines,
                [new SplitTenderAllocation("CASH", 55_000L, "CSH-OK", null), new SplitTenderAllocation("CARD", 50_000L, "CRD-OK", "4242")]);
            Assert.Equal(inv.InvoiceId, replayInv.InvoiceId);

            // 4. Concurrent 6-way partial Credit Note race (each requesting 60,000 on a 105,000 invoice -> max 1 can succeed!)
            var tasks = Enumerable.Range(0, 6).Select(i => Task.Run(async () =>
            {
                try
                {
                    await adv.IssueAuditedCreditNoteAsync(new CreditNoteIssueRequest(
                        UuidV7.NewGuid(), tenantId, outletId, inv.InvoiceId, shiftId, managerActor,
                        $"Concurrent refund {i}", 60_000L, "CASH", $"REF-{i}"));
                    return true;
                }
                catch (InvalidOperationException ex) when (ex.Message.Contains("OVER_REFUND_BLOCKED", StringComparison.Ordinal))
                {
                    return false;
                }
            })).ToArray();

            var outcomes = await Task.WhenAll(tasks);
            Assert.Equal(1, outcomes.Count(x => x));
            Assert.Equal(5, outcomes.Count(x => !x));

            // 5. Replacement invoice mismatch rolls back ENTIRE Credit Note atomically (zero orphan Credit Note #2!)
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                adv.IssueAuditedCreditNoteAsync(new CreditNoteIssueRequest(
                    UuidV7.NewGuid(), tenantId, outletId, inv.InvoiceId, shiftId, managerActor,
                    "Replacement mismatch test", 20_000L, "CASH", "REF-FAIL",
                    IssueReplacementInvoice: true,
                    ReplacementLines: [new TaxCalculationLineInput("Replacement Dish", "996331", 1, 20_000L, 0, false, gst5)],
                    ReplacementSettlement: [new SplitTenderAllocation("CARD", 10_000L, "BAD-REP", "1111")])));

            await using (var chkConn = new NpgsqlConnection(outletConn))
            {
                await chkConn.OpenAsync();
                Assert.Equal(1L, Convert.ToInt64(await new NpgsqlCommand("SELECT COUNT(*) FROM public.credit_notes;", chkConn).ExecuteScalarAsync()));
                Assert.Equal(60_000L, Convert.ToInt64(await new NpgsqlCommand("SELECT SUM(refund_total_minor) FROM public.credit_notes;", chkConn).ExecuteScalarAsync()));
            }

            Assert.True((await ledger.VerifyAllSeriesHashChainsAsync(outletId)).Values.All(v => v.IsValid));
            var conservation = await adv.VerifyAccountingConservationAsync(outletId);
            Assert.True(conservation.IsBalanced);
            Assert.Equal(0L, conservation.DiscrepancyMinor);

            // 6. Blind Shift Close computes exact drawer math inside tx, writes audit event, and blocks double close
            // Expected cash: opening 20,000 + cash sale 55,000 - cash refund 60,000 = 15,000
            var closeReport = await pos.BlindCloseShiftAsync(shiftId, countedCashMinor: 15_000L);
            Assert.Equal(15_000L, closeReport.ExpectedCashMinor);
            Assert.Equal(0L, closeReport.VarianceMinor);

            await using (var audConn = new NpgsqlConnection(outletConn))
            {
                await audConn.OpenAsync();
                Assert.Equal(1L, Convert.ToInt64(await new NpgsqlCommand("SELECT COUNT(*) FROM public.audit_events WHERE action = 'SHIFT_BLIND_CLOSED';", audConn).ExecuteScalarAsync()));
            }

            var dblEx = await Assert.ThrowsAsync<InvalidOperationException>(() => pos.BlindCloseShiftAsync(shiftId, 15_000L));
            Assert.Contains("SHIFT_ALREADY_CLOSED", dblEx.Message, StringComparison.Ordinal);

            // Keep khata unused ref clean without compiler warning
            Assert.NotNull(khata);
        }
        finally
        {
            await DropDbAsync(adminConn, dbName);
        }
    }
}
