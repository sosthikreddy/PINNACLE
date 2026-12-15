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

using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Npgsql;
using Pinnacle.Data.Ha;
using Pinnacle.Data.Ledger;
using Pinnacle.Domain.Security;
using Pinnacle.Domain.Tax;
using Xunit;

namespace Pinnacle.ChaosTests;

public sealed class FailoverDrillTests
{
    [Fact]
    public async Task PrimaryImmediateCrash_PromotesWarmStandbyUnder15s_FencesStaleEpoch_And_ZeroInvoiceSequenceCollision()
    {
        var pgBin = @"C:\Program Files\PostgreSQL\16\bin";
        var initDb = Path.Combine(pgBin, "initdb.exe");
        var postgresExe = Path.Combine(pgBin, "postgres.exe");
        var pgBaseBackup = Path.Combine(pgBin, "pg_basebackup.exe");

        var workRoot = Path.Combine(Path.GetTempPath(), $"pinnacle-ha-{Guid.NewGuid():N}"[..24]);
        var primaryDir = Path.Combine(workRoot, "primary");
        var standbyDir = Path.Combine(workRoot, "standby");
        Directory.CreateDirectory(workRoot);

        int primaryPort = GetFreeTcpPort();
        int standbyPort = GetFreeTcpPort();
        Process? primaryProc = null;
        Process? standbyProc = null;

        try
        {
            // 1. Initialize & start Primary PostgreSQL 16 cluster directly (deterministic child lifecycle, instant crash simulation)
            await RunPgToolWithTimeoutAsync(initDb, $"-D \"{primaryDir}\" -U postgres -A trust --encoding=UTF8", TimeSpan.FromSeconds(30));
            await File.AppendAllTextAsync(
                Path.Combine(primaryDir, "postgresql.conf"),
                $"\nlisten_addresses = '127.0.0.1'\nport = {primaryPort}\nwal_level = replica\nmax_wal_senders = 4\n");
            await File.AppendAllTextAsync(
                Path.Combine(primaryDir, "pg_hba.conf"),
                "\nhost replication postgres 127.0.0.1/32 trust\n");

            primaryProc = StartPostgresProcess(postgresExe, primaryDir);
            var primaryEp = new HaClusterEndpoint("primary-hub", "127.0.0.1", primaryPort, "pinnacle_ha", "postgres", primaryDir);
            var standbyEp = new HaClusterEndpoint("standby-hub", "127.0.0.1", standbyPort, "pinnacle_ha", "postgres", standbyDir);
            var router = new HubResilientConnectionRouter(primaryEp, initialEpoch: 1);

            var maintConn = $"Host=127.0.0.1;Port={primaryPort};Database=postgres;Username=postgres;Pooling=false;Timeout=3;";
            await WaitForPostgresReadyAsync(maintConn, expectedRecoveryState: false, TimeSpan.FromSeconds(20));

            await using (var mc = new NpgsqlConnection(maintConn))
            {
                await mc.OpenAsync();
                await using var cmd = new NpgsqlCommand("CREATE DATABASE pinnacle_ha;", mc);
                await cmd.ExecuteNonQueryAsync();
            }

            var tenantId = Guid.NewGuid();
            var outletId = Guid.NewGuid();
            var shiftId = Guid.NewGuid();
            var schemaSql = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Migrations", "001_OutletCoreSchema.sql"));
            await using (var pc = new NpgsqlConnection(router.BuildActiveConnectionString()))
            {
                await pc.OpenAsync();
                await using var cmd = new NpgsqlCommand(schemaSql, pc);
                await cmd.ExecuteNonQueryAsync();
            }

            var gst5 = new TaxRuleGroup("GST_5", false, [new("CGST", "CGST", 250), new("SGST", "SGST", 250)]);
            var ledgerPrimary = new InvoiceLedgerService(router.BuildActiveConnectionString());
            var actorId = Guid.NewGuid();
            var deviceId = Guid.NewGuid();
            for (int i = 1; i <= 5; i++)
            {
                await ledgerPrimary.IssueClosedInvoiceAsync(new IssueInvoiceRequest(
                    tenantId, outletId, Guid.NewGuid(), shiftId, actorId, deviceId,
                    "HA", "IN-GST-DPDP", "INR",
                    [new TaxCalculationLineInput($"Item-{i}", "996331", 1, 10000, 0, false, gst5)]));
            }

            // 2. Clone Warm Standby via pg_basebackup (-R) & start streaming replica
            await RunPgToolWithTimeoutAsync(pgBaseBackup, $"-h 127.0.0.1 -p {primaryPort} -U postgres -D \"{standbyDir}\" -R -X stream -c fast", TimeSpan.FromSeconds(30));
            await File.AppendAllTextAsync(
                Path.Combine(standbyDir, "postgresql.conf"),
                $"\nport = {standbyPort}\nhot_standby = on\n");
            standbyProc = StartPostgresProcess(postgresExe, standbyDir);

            // Confirm warm standby is streaming recovery and has all 5 invoices
            var standbyConnStr = $"Host=127.0.0.1;Port={standbyPort};Database=pinnacle_ha;Username=postgres;Pooling=false;Timeout=3;";
            await WaitForStandbySyncedAsync(standbyConnStr, expectedInvoices: 5);

            // 3. Chaos Failover Drill: Sudden Primary kill -> Fence old epoch -> Promote Standby < 15s
            try { primaryProc.Kill(entireProcessTree: true); await primaryProc.WaitForExitAsync(); } catch { }

            var drillResult = await WarmStandbyFailoverService.FenceAndPromoteStandbyAsync(
                formerPrimaryToFence: null, standbyEp, router);

            Assert.True(drillResult.Succeeded, drillResult.StatusMessage);
            Assert.True(drillResult.StandbyExitedRecovery);
            Assert.True(drillResult.FailoverDuration.TotalSeconds < 15.0, $"Failover took {drillResult.FailoverDuration.TotalSeconds:F2}s (> 15s SLA)");
            Assert.Equal(2, router.CurrentEpoch);
            Assert.Equal(standbyPort, router.ActiveEndpoint.Port);

            // Stale former primary epoch writes blocked cleanly (split-brain protection)
            Assert.False(router.ValidateWriteEpoch(1, out var fenceCode));
            Assert.Equal("STALE_PRIMARY_EPOCH_FENCED", fenceCode);

            // 4. Client router seamlessly issues next 3 invoices on promoted Standby with zero sequence gap/collision
            var ledgerPromoted = new InvoiceLedgerService(router.BuildActiveConnectionString());
            for (int i = 6; i <= 8; i++)
            {
                await ledgerPromoted.IssueClosedInvoiceAsync(new IssueInvoiceRequest(
                    tenantId, outletId, Guid.NewGuid(), shiftId, actorId, deviceId,
                    "HA", "IN-GST-DPDP", "INR",
                    [new TaxCalculationLineInput($"Item-{i}", "996331", 1, 10000, 0, false, gst5)]));
            }

            await using var postConn = new NpgsqlConnection(router.BuildActiveConnectionString());
            await postConn.OpenAsync();
            await using var cntCmd = new NpgsqlCommand("SELECT COUNT(*)::int, MAX(sequence_no)::bigint FROM public.invoices WHERE outlet_id = @oid;", postConn);
            cntCmd.Parameters.AddWithValue("oid", outletId);
            await using var r = await cntCmd.ExecuteReaderAsync();
            await r.ReadAsync();
            Assert.Equal(8, r.GetInt32(0));
            Assert.Equal(8L, r.GetInt64(1));

            var chainCheck = await ledgerPromoted.VerifyHashChainAsync(outletId);
            Assert.True(chainCheck.IsValid, chainCheck.FailureReason);
        }
        finally
        {
            TryKillProcess(standbyProc);
            TryKillProcess(primaryProc);
            try { if (Directory.Exists(workRoot)) Directory.Delete(workRoot, recursive: true); } catch { }
        }
    }

    private static Process StartPostgresProcess(string postgresExe, string dataDir)
    {
        var psi = new ProcessStartInfo(postgresExe, $"-D \"{dataDir}\"")
        {
            RedirectStandardOutput = false,
            RedirectStandardError = false,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        return Process.Start(psi) ?? throw new InvalidOperationException("Failed to start postgres.exe");
    }

    private static async Task WaitForPostgresReadyAsync(string connStr, bool expectedRecoveryState, TimeSpan timeout)
    {
        var deadline = DateTimeOffset.UtcNow.Add(timeout);
        while (DateTimeOffset.UtcNow < deadline)
        {
            try
            {
                await using var conn = new NpgsqlConnection(connStr);
                await conn.OpenAsync();
                await using var cmd = new NpgsqlCommand("SELECT pg_is_in_recovery();", conn);
                var rec = (bool)(await cmd.ExecuteScalarAsync() ?? false);
                if (rec == expectedRecoveryState) return;
            }
            catch { }
            await Task.Delay(200);
        }
        throw new TimeoutException($"PostgreSQL did not become ready within {timeout.TotalSeconds}s.");
    }

    private static async Task WaitForStandbySyncedAsync(string standbyConnStr, int expectedInvoices)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(15);
        while (DateTimeOffset.UtcNow < deadline)
        {
            try
            {
                await using var conn = new NpgsqlConnection(standbyConnStr);
                await conn.OpenAsync();
                await using var cmd = new NpgsqlCommand("SELECT pg_is_in_recovery(), (SELECT COUNT(*)::int FROM public.invoices);", conn);
                await using var r = await cmd.ExecuteReaderAsync();
                if (await r.ReadAsync() && r.GetBoolean(0) && r.GetInt32(1) >= expectedInvoices)
                {
                    return;
                }
            }
            catch { }
            await Task.Delay(200);
        }
        throw new TimeoutException("Standby did not synchronize WAL within 15 seconds.");
    }

    private static int GetFreeTcpPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static async Task RunPgToolWithTimeoutAsync(string exePath, string args, TimeSpan timeout)
    {
        var psi = new ProcessStartInfo(exePath, args)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException($"Failed to start {exePath}");
        using var cts = new CancellationTokenSource(timeout);
        var outTask = proc.StandardOutput.ReadToEndAsync(cts.Token);
        var errTask = proc.StandardError.ReadToEndAsync(cts.Token);
        await proc.WaitForExitAsync(cts.Token);
        var stdout = await outTask;
        var stderr = await errTask;
        if (proc.ExitCode != 0)
        {
            throw new InvalidOperationException($"{Path.GetFileName(exePath)} failed ({proc.ExitCode}): {stderr}\n{stdout}");
        }
    }

    private static void TryKillProcess(Process? proc)
    {
        if (proc is null) return;
        try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
        try { proc.Dispose(); } catch { }
    }
}
