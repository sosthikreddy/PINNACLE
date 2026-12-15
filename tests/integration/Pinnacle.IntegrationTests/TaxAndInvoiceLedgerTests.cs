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
using Pinnacle.Domain.Tax;
using Pinnacle.Security.Licensing;
using Pinnacle.Security.Tax;
using Xunit;

namespace Pinnacle.IntegrationTests;

public sealed class TaxAndInvoiceLedgerTests
{
    [Fact]
    public void Inclusive_And_Exclusive_Tax_And_Signed_Packs_Compute_Exact_Minor_Units()
    {
        var inGst5 = new TaxRuleGroup("GST-5", false, new[]
        {
            new TaxComponentRule("CGST", "Central GST 2.5%", 250),
            new TaxComponentRule("SGST", "State GST 2.5%", 250)
        });

        // Exclusive: 2 * 10,000 paise (Rs 200) -> 5% = 1,000 paise (500 CGST + 500 SGST), total = 21,000
        var excl = JurisdictionTaxEngine.ComputeLine(new TaxCalculationLineInput("Paneer Tikka", "996331", 2, 10_000, 0, IsTaxInclusive: false, inGst5));
        Assert.Equal(20_000, excl.TaxableMinor);
        Assert.Equal(1_000, excl.TaxTotalMinor);
        Assert.Equal(21_000, excl.LineGrossTotalMinor);
        Assert.Equal(500, excl.Components[0].TaxMinor);
        Assert.Equal(500, excl.Components[1].TaxMinor);

        // Inclusive: gross 21,000 paise -> backs out exact taxable 20,000 + tax 1,000 (500 + 500)
        var incl = JurisdictionTaxEngine.ComputeLine(new TaxCalculationLineInput("Paneer Tikka", "996331", 1, 21_000, 0, IsTaxInclusive: true, inGst5));
        Assert.Equal(20_000, incl.TaxableMinor);
        Assert.Equal(1_000, incl.TaxTotalMinor);
        Assert.Equal(21_000, incl.LineGrossTotalMinor);

        // Multi-tier US Sales Tax (6.00% State + 1.25% County + 1.00% City = 8.25% = 825 bps)
        var usTax = new TaxRuleGroup("US-CA-MULTI", false, new[]
        {
            new TaxComponentRule("STATE_TAX", "CA State", 600),
            new TaxComponentRule("COUNTY_TAX", "County", 125),
            new TaxComponentRule("CITY_TAX", "City", 100)
        });
        var usIncl = JurisdictionTaxEngine.ComputeLine(new TaxCalculationLineInput("Burger", "0000", 1, 1083, 0, IsTaxInclusive: true, usTax));
        Assert.Equal(usIncl.LineGrossTotalMinor, usIncl.TaxableMinor + usIncl.TaxTotalMinor);
        Assert.Equal(usIncl.TaxTotalMinor, usIncl.Components.Sum(c => c.TaxMinor));

        // Signed tax pack Ed25519 validation + 1-byte tamper rejection
        var keys = Ed25519LicenseAuthority.GenerateKeyPair();
        var signedPack = SignedTaxPackVerifier.SignPack("IN-GST-DPDP", "2026.1.0", "{\"rateBps\":500}", keys.PrivateKey32);
        Assert.True(SignedTaxPackVerifier.VerifyPack(signedPack, keys.PublicKey32));
        Assert.False(SignedTaxPackVerifier.VerifyPack(signedPack with { CanonicalPackJson = "{\"rateBps\":0}" }, keys.PublicKey32));
    }

    [Fact]
    public async Task Twenty_Thread_Concurrent_Invoicing_Is_GapFree_Immutable_And_Tamper_Detected()
    {
        var adminConn = Environment.GetEnvironmentVariable("PINNACLE_PG_ADMIN_CONN")
            ?? throw new InvalidOperationException("PINNACLE_PG_ADMIN_CONN is required.");

        var testDb = $"pinnacle_ledg_{Guid.NewGuid():N}"[..28];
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
            var migrationPath = Path.Combine(AppContext.BaseDirectory, "Migrations", "001_OutletCoreSchema.sql");
            await ledger.ApplySchemaAsync(migrationPath);

            var tenantId = Guid.NewGuid();
            var outletId = Guid.NewGuid();
            var shiftId = Guid.NewGuid();
            var userId = Guid.NewGuid();
            var deviceId = Guid.NewGuid();
            var gst5 = new TaxRuleGroup("GST-5", false, new[]
            {
                new TaxComponentRule("CGST", "CGST", 250),
                new TaxComponentRule("SGST", "SGST", 250)
            });

            // 1. 20 concurrent threads issuing invoices against the same outlet
            var tasks = Enumerable.Range(1, 20).Select(i => Task.Run(() =>
                ledger.IssueClosedInvoiceAsync(new IssueInvoiceRequest(
                    tenantId,
                    outletId,
                    Guid.NewGuid(),
                    shiftId,
                    userId,
                    deviceId,
                    "INV-BLR01",
                    "IN-GST-DPDP",
                    "INR",
                    new[] { new TaxCalculationLineInput($"Item-{i}", "996331", 1, 10_000 + (i * 100), 0, false, gst5) })))).ToArray();

            var results = await Task.WhenAll(tasks);
            var seqs = results.Select(r => r.SequenceNo).OrderBy(x => x).ToArray();
            Assert.Equal(Enumerable.Range(1, 20).Select(x => (long)x).ToArray(), seqs);

            // 2. Verify complete SHA-256 hash chain across all 20 sequential invoices
            var chainOk = await ledger.VerifyHashChainAsync(outletId);
            Assert.True(chainOk.IsValid);
            Assert.Equal(20, chainOk.InvoiceCount);

            // 3. Closed invoice & audit_events triggers block UPDATE and DELETE
            await using (var conn = new NpgsqlConnection(dbCsb.ConnectionString))
            {
                await conn.OpenAsync();

                await using (var updInv = new NpgsqlCommand("UPDATE public.invoices SET grand_total_minor = 1 WHERE sequence_no = 5;", conn))
                {
                    var ex = await Assert.ThrowsAsync<PostgresException>(() => updInv.ExecuteNonQueryAsync());
                    Assert.Equal("42501", ex.SqlState);
                }

                await using (var delAudit = new NpgsqlCommand("DELETE FROM public.audit_events;", conn))
                {
                    var ex = await Assert.ThrowsAsync<PostgresException>(() => delAudit.ExecuteNonQueryAsync());
                    Assert.Equal("42501", ex.SqlState);
                }

                // 4. Simulate out-of-band storage tamper at sequence 7 and prove VerifyHashChainAsync catches it
                await using (var tamper = new NpgsqlCommand(
                    @"ALTER TABLE public.invoices DISABLE TRIGGER trg_invoices_immutable;
                      UPDATE public.invoices SET grand_total_minor = grand_total_minor + 1 WHERE outlet_id = @oid AND sequence_no = 7;
                      ALTER TABLE public.invoices ENABLE TRIGGER trg_invoices_immutable;",
                    conn))
                {
                    tamper.Parameters.AddWithValue("oid", outletId);
                    await tamper.ExecuteNonQueryAsync();
                }
            }

            var chainBroken = await ledger.VerifyHashChainAsync(outletId);
            Assert.False(chainBroken.IsValid);
            Assert.Equal(7L, chainBroken.BrokenAtSequence);
        }
        finally
        {
            await using var cleanupConn = new NpgsqlConnection(maintCsb.ConnectionString);
            await cleanupConn.OpenAsync();
            await using var termCmd = new NpgsqlCommand(
                "SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = @db AND pid <> pg_backend_pid();",
                cleanupConn);
            termCmd.Parameters.AddWithValue("db", testDb);
            await termCmd.ExecuteNonQueryAsync();
            await using var dropDb = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{testDb}\";", cleanupConn);
            await dropDb.ExecuteNonQueryAsync();
        }
    }
}
