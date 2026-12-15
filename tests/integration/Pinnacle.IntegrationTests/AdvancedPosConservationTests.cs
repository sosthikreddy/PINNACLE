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
using Pinnacle.Data.Ledger;
using Pinnacle.Data.Pos;
using Pinnacle.Domain.Enums;
using Pinnacle.Domain.Pos;
using Pinnacle.Domain.Security;
using Pinnacle.Domain.Tax;
using Xunit;

namespace Pinnacle.IntegrationTests;

public sealed class AdvancedPosConservationTests
{
    [Fact]
    public void Domain_Fractional_Timed_Combo_Schedule_And_Split_Engine_Preserve_Exact_Minor_Units()
    {
        Assert.Equal(49900, AdvancedPricingEngine.ComputeHalfAndHalfPriceMinor(39900, 49900, FractionalPricingMode.HighestHalf));
        Assert.Equal(44900, AdvancedPricingEngine.ComputeHalfAndHalfPriceMinor(39900, 49900, FractionalPricingMode.AverageHalf));

        var start = new DateTimeOffset(2026, 12, 15, 18, 0, 0, TimeSpan.Zero);
        Assert.Equal(30000, AdvancedPricingEngine.ComputeTimeBasedChargeMinor(start, start.AddMinutes(31), 10000, blockMinutes: 15));

        var combo = AdvancedPricingEngine.AllocateComboPricesMinor(
            99900,
            [
                new ComboComponentSpec("food", 75000, "GST_5"),
                new ComboComponentSpec("bev", 45000, "GST_18"),
                new ComboComponentSpec("dessert", 25000, "GST_5")
            ]);
        Assert.Equal(99900, combo.Sum(c => c.AllocatedPriceMinor));

        var eq = BillSplitAllocator.SplitEqual(10003, 3);
        Assert.Equal(10003, eq.Sum());
        Assert.Equal([3335L, 3334L, 3334L], eq);

        var w = BillSplitAllocator.SplitByLongWeights(10007, [3, 5, 2]);
        Assert.Equal(10007, w.Sum());

        var schedules = new[]
        {
            new MenuScheduleRule(Guid.NewGuid(), "Breakfast", new TimeOnly(7, 0), new TimeOnly(11, 30), new HashSet<DayOfWeek> { DayOfWeek.Monday }, 1),
            new MenuScheduleRule(Guid.NewGuid(), "HappyHour", new TimeOnly(22, 0), new TimeOnly(2, 0), new HashSet<DayOfWeek> { DayOfWeek.Friday }, 2)
        };
        Assert.Single(MenuScheduleResolver.ResolveActiveSchedules(schedules, new TimeOnly(9, 15), DayOfWeek.Monday));
        Assert.Single(MenuScheduleResolver.ResolveActiveSchedules(schedules, new TimeOnly(23, 30), DayOfWeek.Friday));

        var overdue = TableDwellHeatmapCalculator.Evaluate(Guid.NewGuid(), "T-04", "OCCUPIED", start, 60, start.AddMinutes(65));
        Assert.Equal("DIAMOND", overdue.ShapeGlyph);
    }

    [Fact]
    public async Task Step2_1_Hundred_Randomized_Scenarios_Satisfy_Accounting_Conservation_And_Credit_Note_Guards()
    {
        var adminConn = Environment.GetEnvironmentVariable("PINNACLE_PG_ADMIN_CONN")
            ?? throw new InvalidOperationException("PINNACLE_PG_ADMIN_CONN is required.");

        var testDb = $"pinnacle_adv_{Guid.NewGuid():N}"[..28];
        var maintCsb = new NpgsqlConnectionStringBuilder(adminConn) { Database = "postgres" };
        var dbCsb = new NpgsqlConnectionStringBuilder(adminConn) { Database = testDb };

        await using (var mConn = new NpgsqlConnection(maintCsb.ConnectionString))
        {
            await mConn.OpenAsync();
            await using var cmd = new NpgsqlCommand($"CREATE DATABASE \"{testDb}\";", mConn);
            await cmd.ExecuteNonQueryAsync();
        }

        try
        {
            var ledger = new InvoiceLedgerService(dbCsb.ConnectionString);
            var pos = new PosOrderLifecycleService(dbCsb.ConnectionString, ledger);
            var adv = new AdvancedPosService(dbCsb.ConnectionString, ledger);
            await adv.ApplyPhase2Step1MigrationsAsync(Path.Combine(AppContext.BaseDirectory, "Migrations"));

            var tenantId = Guid.NewGuid();
            var outletId = Guid.NewGuid();
            var terminalId = Guid.NewGuid();
            var managerId = Guid.NewGuid();
            var cashierId = Guid.NewGuid();

            var managerActor = new AuthorizationSubject(
                RbacPolicyEngine.StaffAudience, managerId, tenantId, StaffRole.Manager,
                new HashSet<Guid> { outletId }, new HashSet<string>(), terminalId);
            var cashierNoOverride = new AuthorizationSubject(
                RbacPolicyEngine.StaffAudience, cashierId, tenantId, StaffRole.Cashier,
                new HashSet<Guid> { outletId }, new HashSet<string>(), terminalId);

            var t1Id = Guid.NewGuid();
            var t2Id = Guid.NewGuid();
            await adv.SaveFloorPlanLayoutAsync(outletId,
            [
                new TableLayoutNode(t1Id, "T-01", "Patio", 4, 100, 120, 110, 110, "RECT", 60),
                new TableLayoutNode(t2Id, "T-02", "Main", 6, 260, 120, 130, 110, "ROUND", 60)
            ]);

            var catId = Guid.NewGuid();
            var itemId = Guid.NewGuid();
            await pos.UpsertMenuItemAsync(outletId, catId, "Signatures", itemId, "SIG1", "SKU-SIG-1",
                "Signature Thali", "सिग्नेचर थाली", "VEG", "996331", "GST_5", "HOT", 45000, false, Guid.NewGuid());
            var shiftId = await pos.OpenShiftAsync(outletId, terminalId, managerId, 100000);

            var taxGroupExclusive = new TaxRuleGroup("GST_5", false, [new("CGST", "CGST", 250), new("SGST", "SGST", 250)]);
            var taxGroupInclusive = new TaxRuleGroup("GST_18", false, [new("CGST", "CGST", 900), new("SGST", "SGST", 900)]);

            // Execute 1 table transfer + 1 order merge
            var ordA = await pos.CreateOrderWithLinesAsync(UuidV7.NewGuid(), outletId, t1Id, "DINE_IN",
                [new OrderLineAddInput(itemId, 2, [])], taxGroupExclusive);
            await adv.TransferTableAsync(outletId, ordA.OrderId, t1Id, t2Id);
            var heatmap = await adv.GetLiveFloorHeatmapAsync(outletId, DateTimeOffset.UtcNow);
            Assert.Equal("OCCUPIED", heatmap.First(h => h.TableId == t2Id).OccupancyStatus);
            Assert.Equal("VACANT", heatmap.First(h => h.TableId == t1Id).OccupancyStatus);

            var ordB = await pos.CreateOrderWithLinesAsync(UuidV7.NewGuid(), outletId, t1Id, "DINE_IN",
                [new OrderLineAddInput(itemId, 1, [])], taxGroupExclusive);
            await adv.MergeOrdersAsync(managerActor, outletId, ordA.OrderId, ordB.OrderId);

            await adv.SetCourseHoldStatusAsync(ordA.OrderId, 1, hold: true);
            await adv.SetCourseHoldStatusAsync(ordA.OrderId, 1, hold: false);
            await adv.UpsertPickupDisplayAsync(outletId, ordA.OrderId, ordA.OrderNumber, "READY_FOR_PICKUP", Guid.NewGuid());

            var rng = new Random(20261215);
            for (var s = 0; s < 100; s++)
            {
                var qty = rng.Next(1, 6);
                var unitPrice = rng.Next(150, 2500) * 100L;
                var disc = rng.Next(0, 2) == 0 ? 0L : rng.Next(1, 50) * 100L;
                var inclusive = (s % 2) == 0;
                var group = inclusive ? taxGroupInclusive : taxGroupExclusive;

                var scenarioOrder = s == 0
                    ? ordA.OrderId
                    : (await pos.CreateOrderWithLinesAsync(UuidV7.NewGuid(), outletId, null, "QSR",
                        [new OrderLineAddInput(itemId, qty, [])], group)).OrderId;

                var line = new TaxCalculationLineInput("Item " + s, "996331", qty, unitPrice, disc, inclusive, group);
                var computed = JurisdictionTaxEngine.ComputeLine(line);
                var total = computed.LineGrossTotalMinor;

                // Randomly split across Cash, UPI, Card, and optionally Khata debit
                var useKhata = (s % 5 == 0);
                var weights = useKhata ? new long[] { 3, 2, 2 } : new long[] { 5, 3 };
                var splitAmounts = BillSplitAllocator.SplitByLongWeights(total, weights);

                var allocs = new List<SplitTenderAllocation>
                {
                    new("CASH", splitAmounts[0], $"CSH-{s}", null),
                    new("DYNAMIC_UPI_QR", splitAmounts[1], $"UPI-{s}", null)
                };
                if (useKhata)
                {
                    allocs.Add(new("KHATA", splitAmounts[2], $"KHT-{s}", null, Guid.NewGuid()));
                }

                var inv = await adv.SettleOrderWithSplitsAndKhataAsync(
                    UuidV7.NewGuid(), tenantId, outletId, scenarioOrder, shiftId, managerId, terminalId,
                    "INV2", "IN-GST-DPDP", "INR", [line], allocs);

                // Every 4th scenario issues a partial or full Credit Note (plus occasional Replacement Invoice)
                if (s % 4 == 0 && inv.GrandTotalMinor > 100)
                {
                    var refundMinor = (s % 8 == 0) ? inv.GrandTotalMinor : inv.GrandTotalMinor / 2;
                    var issueReplacement = (s % 8 == 0);
                    TaxCalculationLineInput[]? repLines = null;
                    SplitTenderAllocation[]? repAlloc = null;
                    if (issueReplacement)
                    {
                        var repLine = new TaxCalculationLineInput("Replacement Dish", "996331", 1, 50000, 0, false, taxGroupExclusive);
                        var repComputed = JurisdictionTaxEngine.ComputeLine(repLine);
                        repLines = [repLine];
                        repAlloc = [new("CARD", repComputed.LineGrossTotalMinor, $"REP-{s}", "4242")];
                    }

                    await adv.IssueAuditedCreditNoteAsync(new CreditNoteIssueRequest(
                        UuidV7.NewGuid(), tenantId, outletId, inv.InvoiceId, shiftId, managerActor,
                        "Kitchen prep issue", refundMinor, useKhata ? "KHATA_REVERSAL" : "CASH", $"REF-{s}",
                        issueReplacement, repLines, repAlloc));
                }

                if (s == 0)
                {
                    // Negative check 1: Cashier without override token gets 403 / UnauthorizedAccessException
                    await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                        adv.IssueAuditedCreditNoteAsync(new CreditNoteIssueRequest(
                            UuidV7.NewGuid(), tenantId, outletId, inv.InvoiceId, shiftId, cashierNoOverride,
                            "Unauthorized refund", 100, "CASH", "NEG-1")));

                    // Negative check 2: Over-refund exceeding original invoice total is blocked
                    await Assert.ThrowsAsync<InvalidOperationException>(() =>
                        adv.IssueAuditedCreditNoteAsync(new CreditNoteIssueRequest(
                            UuidV7.NewGuid(), tenantId, outletId, inv.InvoiceId, shiftId, managerActor,
                            "Excessive refund", inv.GrandTotalMinor + 100, "CASH", "NEG-2")));
                }
            }

            var summary = await adv.VerifyAccountingConservationAsync(outletId);
            Assert.True(summary.IsBalanced, $"Accounting conservation failed: discrepancy={summary.DiscrepancyMinor}");
            Assert.Equal(0L, summary.DiscrepancyMinor);

            var chain = await ledger.VerifyHashChainAsync(outletId);
            Assert.True(chain.IsValid, chain.FailureReason);
        }
        finally
        {
            await using var mConn = new NpgsqlConnection(maintCsb.ConnectionString);
            await mConn.OpenAsync();
            await using var term = new NpgsqlCommand($"SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '{testDb}';", mConn);
            await term.ExecuteNonQueryAsync();
            await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{testDb}\";", mConn);
            await drop.ExecuteNonQueryAsync();
        }
    }
}
