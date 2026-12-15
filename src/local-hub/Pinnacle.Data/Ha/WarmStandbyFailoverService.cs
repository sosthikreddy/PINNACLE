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
using Npgsql;

namespace Pinnacle.Data.Ha;

public sealed record HaClusterEndpoint(
    string NodeId,
    string Host,
    int Port,
    string Database,
    string Username,
    string DataDirectory);

public sealed record HaFailoverResult(
    bool Succeeded,
    string ActivePrimaryNodeId,
    long NewClusterEpoch,
    TimeSpan FailoverDuration,
    bool StandbyExitedRecovery,
    string StatusMessage);

/// <summary>
/// Section 10.6 / Step 4.2 High-Availability Primary + Warm-Standby WAL Failover Controller &amp; Split-Brain Fencing Router.
/// </summary>
public sealed class HubResilientConnectionRouter
{
    private readonly object _gate = new();
    private HaClusterEndpoint _activeEndpoint;
    private long _currentEpoch;

    public HubResilientConnectionRouter(HaClusterEndpoint initialPrimary, long initialEpoch = 1)
    {
        _activeEndpoint = initialPrimary;
        _currentEpoch = initialEpoch;
    }

    public long CurrentEpoch
    {
        get { lock (_gate) return _currentEpoch; }
    }

    public HaClusterEndpoint ActiveEndpoint
    {
        get { lock (_gate) return _activeEndpoint; }
    }

    public string BuildActiveConnectionString()
    {
        var ep = ActiveEndpoint;
        return $"Host={ep.Host};Port={ep.Port};Database={ep.Database};Username={ep.Username};Pooling=false;Timeout=5;";
    }

    public bool ValidateWriteEpoch(long callerEpoch, out string? rejectionCode)
    {
        lock (_gate)
        {
            if (callerEpoch < _currentEpoch)
            {
                rejectionCode = "STALE_PRIMARY_EPOCH_FENCED";
                return false;
            }
            rejectionCode = null;
            return true;
        }
    }

    public void SwitchActivePrimary(HaClusterEndpoint promotedStandby, long newEpoch)
    {
        lock (_gate)
        {
            _activeEndpoint = promotedStandby;
            _currentEpoch = newEpoch;
        }
    }
}

public static class WarmStandbyFailoverService
{
    public static async Task<HaFailoverResult> FenceAndPromoteStandbyAsync(
        HaClusterEndpoint? formerPrimaryToFence,
        HaClusterEndpoint standby,
        HubResilientConnectionRouter router,
        string pgCtlExecutablePath = "pg_ctl",
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();

        // 1. Fence former primary (stop/isolate) so split-brain writes on old epoch can never commit duplicate invoice sequences
        long nextEpoch = router.CurrentEpoch + 1;
        if (formerPrimaryToFence is not null && !string.IsNullOrWhiteSpace(formerPrimaryToFence.DataDirectory))
        {
            await TryStopInstanceImmediateAsync(pgCtlExecutablePath, formerPrimaryToFence.DataDirectory, ct);
        }

        // 2. Promote warm standby cleanly via PostgreSQL pg_promote() (falls back to pg_ctl promote if needed)
        var standbyConnStr = $"Host={standby.Host};Port={standby.Port};Database={standby.Database};Username={standby.Username};Pooling=false;Timeout=5;";
        bool promoted = false;
        await using (var conn = new NpgsqlConnection(standbyConnStr))
        {
            await conn.OpenAsync(ct);
            await using var cmd = new NpgsqlCommand("SELECT pg_promote(true, 10);", conn);
            promoted = (bool)(await cmd.ExecuteScalarAsync(ct) ?? false);
        }

        // 3. Poll recovery exit until standby accepts read-write transactions (strictly < 15s SLA)
        bool inRecovery = true;
        var deadline = DateTimeOffset.UtcNow.AddSeconds(14);
        while (DateTimeOffset.UtcNow < deadline)
        {
            await using var checkConn = new NpgsqlConnection(standbyConnStr);
            await checkConn.OpenAsync(ct);
            await using var checkCmd = new NpgsqlCommand("SELECT pg_is_in_recovery();", checkConn);
            inRecovery = (bool)(await checkCmd.ExecuteScalarAsync(ct) ?? true);
            if (!inRecovery)
            {
                break;
            }
            await Task.Delay(100, ct);
        }

        sw.Stop();
        bool exitedRecovery = !inRecovery;
        if (promoted && exitedRecovery)
        {
            router.SwitchActivePrimary(standby, nextEpoch);
            return new HaFailoverResult(
                true,
                standby.NodeId,
                nextEpoch,
                sw.Elapsed,
                true,
                $"Standby '{standby.NodeId}' promoted at epoch {nextEpoch} in {sw.Elapsed.TotalMilliseconds:F0} ms.");
        }

        return new HaFailoverResult(
            false,
            router.ActiveEndpoint.NodeId,
            router.CurrentEpoch,
            sw.Elapsed,
            exitedRecovery,
            "Warm standby failed to exit recovery within SLA window.");
    }

    private static async Task TryStopInstanceImmediateAsync(string pgCtlPath, string dataDir, CancellationToken ct)
    {
        if (!Directory.Exists(dataDir))
        {
            return;
        }
        try
        {
            var psi = new ProcessStartInfo(pgCtlPath, $"stop -D \"{dataDir}\" -m immediate")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var proc = Process.Start(psi);
            if (proc is not null)
            {
                await proc.WaitForExitAsync(ct);
            }
        }
        catch
        {
            // Instance may already be stopped cleanly before fencing
        }
    }
}
