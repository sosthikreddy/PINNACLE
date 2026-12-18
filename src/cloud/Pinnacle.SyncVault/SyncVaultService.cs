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

using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Npgsql;
using Pinnacle.Domain.Analytics;
using Pinnacle.Domain.Enums;
using Pinnacle.Domain.Security;

namespace Pinnacle.SyncVault;

public sealed record ConsentUpdateOutcome(
    bool Succeeded,
    int HttpStatus,
    string Code,
    DataBoundaryMode ActiveMode,
    bool IsPaused,
    string Message);

public sealed record SyncPushOutcome(
    bool Synced,
    int HttpStatus,
    string Code,
    Guid? RecordId,
    string? DekKeyId,
    string Message);

public sealed record CloudErasureCertificate(
    Guid CertificateId,
    Guid TenantId,
    Guid OutletId,
    int CloudRowsDeleted,
    bool DekShredded,
    DateTimeOffset IssuedAtUtc,
    string SignatureHex);

public sealed record MultiOutletSyncedPulse(
    ReportDataSource DataSource,
    long AggregatedGrossMinor,
    long AggregatedNetMinor,
    long AggregatedTaxMinor,
    int TotalInvoices,
    IReadOnlyList<OutletFreshnessStatus> OutletFreshness);

/// <summary>
/// Step 4.3 Four-Tier Opt-In Sync Vault, Consent Contract Gate &amp; Cryptographic Cloud Purge Service.
/// </summary>
public sealed partial class ZeroKnowledgeSyncVaultService
{
    private readonly string _localHubConnStr;
    private readonly string _cloudVaultConnStr;
    private readonly byte[] _certificateSigningKey;
    private readonly ConcurrentDictionary<string, byte[]> _activeDeks = new(StringComparer.Ordinal);
    private readonly HashSet<string> _shreddedDekIds = new(StringComparer.Ordinal);
    private readonly object _dekLock = new();

    [GeneratedRegex(@"(\+\d{7,15}|[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,})", RegexOptions.Compiled)]
    private static partial Regex RawContactPiiRegex();

    public ZeroKnowledgeSyncVaultService(
        string localHubConnStr,
        string cloudVaultConnStr,
        byte[]? certificateSigningKey = null)
    {
        _localHubConnStr = localHubConnStr;
        _cloudVaultConnStr = cloudVaultConnStr;
        _certificateSigningKey = certificateSigningKey ?? RandomNumberGenerator.GetBytes(32);
    }

    public async Task ApplySyncMigrationsAsync(string localMigrationsDir, string cloudVaultMigrationsDir, CancellationToken ct = default)
    {
        await using (var lc = new NpgsqlConnection(_localHubConnStr))
        {
            await lc.OpenAsync(ct);
            foreach (var f in new[] { "001_OutletCoreSchema.sql", "011_SyncConsentAndVault.sql" })
            {
                var sql = await File.ReadAllTextAsync(Path.Combine(localMigrationsDir, f), ct);
                await using var cmd = new NpgsqlCommand(sql, lc);
                await cmd.ExecuteNonQueryAsync(ct);
            }
        }

        await using (var cc = new NpgsqlConnection(_cloudVaultConnStr))
        {
            await cc.OpenAsync(ct);
            var sql = await File.ReadAllTextAsync(Path.Combine(cloudVaultMigrationsDir, "001_SyncVaultRls.sql"), ct);
            await using var cmd = new NpgsqlCommand(sql, cc);
            await cmd.ExecuteNonQueryAsync(ct);
        }
    }

    public async Task<ConsentUpdateOutcome> UpdateConsentContractAsync(
        AuthorizationSubject actor,
        Guid outletId,
        DataBoundaryMode newMode,
        bool pauseSync,
        DateTimeOffset utcNow,
        CancellationToken ct = default)
    {
        var rbac = RbacPolicyEngine.Evaluate(actor, outletId, Permissions.SyncConsentManage, utcNow);
        if (!rbac.Allowed)
        {
            return new ConsentUpdateOutcome(false, 403, rbac.DenialCode ?? "SYNC_CONSENT_OWNER_ONLY", DataBoundaryMode.ModeA_StrictLocalOnly, false, rbac.Message ?? "Denied");
        }

        string? dekKeyId = null;
        if (newMode != DataBoundaryMode.ModeA_StrictLocalOnly)
        {
            dekKeyId = GetOrCreateDekForOutlet(outletId);
        }

        await using var conn = new NpgsqlConnection(_localHubConnStr);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            """
            INSERT INTO public.sync_consent_contracts (
                outlet_id, tenant_id, data_boundary_mode, is_paused, consent_version, signed_by_owner_user_id, dek_key_id, signed_at_utc, dek_shredded_at_utc)
            VALUES (@oid, @tid, @mode, @paused, 1, @uid, @dek, @now, NULL)
            ON CONFLICT (outlet_id) DO UPDATE
            SET data_boundary_mode = EXCLUDED.data_boundary_mode,
                is_paused = EXCLUDED.is_paused,
                consent_version = public.sync_consent_contracts.consent_version + 1,
                signed_by_owner_user_id = EXCLUDED.signed_by_owner_user_id,
                dek_key_id = COALESCE(EXCLUDED.dek_key_id, public.sync_consent_contracts.dek_key_id),
                signed_at_utc = EXCLUDED.signed_at_utc,
                dek_shredded_at_utc = NULL;
            """,
            conn);
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.AddWithValue("tid", actor.TenantId);
        cmd.Parameters.AddWithValue("mode", (int)newMode);
        cmd.Parameters.AddWithValue("paused", pauseSync);
        cmd.Parameters.AddWithValue("uid", actor.UserId);
        cmd.Parameters.AddWithValue("dek", dekKeyId is null ? DBNull.Value : dekKeyId);
        cmd.Parameters.AddWithValue("now", utcNow);
        await cmd.ExecuteNonQueryAsync(ct);

        return new ConsentUpdateOutcome(true, 200, "CONSENT_UPDATED", newMode, pauseSync, $"Outlet data boundary updated to {newMode} (Paused={pauseSync}).");
    }

    public async Task<SyncPushOutcome> PushModeBEncryptedSnapshotAsync(
        Guid tenantId,
        Guid outletId,
        ReadOnlyMemory<byte> plaintextSnapshot,
        CancellationToken ct = default)
    {
        var (mode, paused, dekKeyId) = await ReadConsentStateAsync(tenantId, outletId, ct);
        if (mode == DataBoundaryMode.ModeA_StrictLocalOnly || paused || mode < DataBoundaryMode.ModeB_ZeroKnowledgeCloudDr)
        {
            return new SyncPushOutcome(false, 403, "SYNC_BLOCKED_MODE_A_OR_PAUSED", null, null, "Outbound sync refused under Mode A strict local-only or Paused state.");
        }

        dekKeyId ??= GetOrCreateDekForOutlet(outletId);
        byte[] dek = GetActiveDekBytesOrThrow(dekKeyId);

        byte[] nonce = RandomNumberGenerator.GetBytes(12);
        byte[] cipher = new byte[plaintextSnapshot.Length];
        byte[] tag = new byte[16];
        using (var aes = new AesGcm(dek, 16))
        {
            aes.Encrypt(nonce, plaintextSnapshot.Span, cipher, tag);
        }

        var snapshotId = UuidV7.NewGuid();
        await using var conn = new NpgsqlConnection(_cloudVaultConnStr);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await SetRlsTenantAsync(conn, tx, tenantId, ct);

        await using (var cmd = new NpgsqlCommand(
            """
            INSERT INTO public.cloud_dr_encrypted_snapshots (
                snapshot_id, tenant_id, outlet_id, dek_key_id, nonce_b64, ciphertext_b64, tag_b64)
            VALUES (@sid, @tid, @oid, @dk, @n, @c, @t);
            """,
            conn,
            tx))
        {
            cmd.Parameters.AddWithValue("sid", snapshotId);
            cmd.Parameters.AddWithValue("tid", tenantId);
            cmd.Parameters.AddWithValue("oid", outletId);
            cmd.Parameters.AddWithValue("dk", dekKeyId);
            cmd.Parameters.AddWithValue("n", Convert.ToBase64String(nonce));
            cmd.Parameters.AddWithValue("c", Convert.ToBase64String(cipher));
            cmd.Parameters.AddWithValue("t", Convert.ToBase64String(tag));
            await cmd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return new SyncPushOutcome(true, 200, "MODE_B_ENCRYPTED_UPLOADED", snapshotId, dekKeyId, "Zero-knowledge encrypted snapshot synced.");
    }

    public byte[] DecryptModeBSnapshot(string dekKeyId, string nonceB64, string ciphertextB64, string tagB64)
    {
        var dek = GetActiveDekBytesOrThrow(dekKeyId);
        var nonce = Convert.FromBase64String(nonceB64);
        var cipher = Convert.FromBase64String(ciphertextB64);
        var tag = Convert.FromBase64String(tagB64);
        var plain = new byte[cipher.Length];
        using var aes = new AesGcm(dek, 16);
        aes.Decrypt(nonce, cipher, tag, plain);
        return plain;
    }

    public async Task<SyncPushOutcome> PushModeCZeroPiiSummaryAsync(
        Guid tenantId,
        Guid outletId,
        DateOnly businessDate,
        long grossSalesMinor,
        long netSalesMinor,
        long taxTotalMinor,
        int invoiceCount,
        string? metadataNoteForLeakCheck,
        DateTimeOffset syncedAtUtc,
        CancellationToken ct = default)
    {
        var (mode, paused, _) = await ReadConsentStateAsync(tenantId, outletId, ct);
        if (mode < DataBoundaryMode.ModeC_OptInAggregatedSync || paused)
        {
            return new SyncPushOutcome(false, 403, "MODE_C_REQUIRED_OR_PAUSED", null, null, "Mode C opt-in consent is required for cloud financial summary sync.");
        }

        if (!string.IsNullOrWhiteSpace(metadataNoteForLeakCheck) && RawContactPiiRegex().IsMatch(metadataNoteForLeakCheck))
        {
            return new SyncPushOutcome(false, 400, "PII_BLOCKED_IN_MODE_C", null, null, "Raw phones/emails are forbidden in Mode C zero-PII payloads.");
        }

        var summaryId = UuidV7.NewGuid();
        await using var conn = new NpgsqlConnection(_cloudVaultConnStr);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await SetRlsTenantAsync(conn, tx, tenantId, ct);

        await using (var cmd = new NpgsqlCommand(
            """
            INSERT INTO public.cloud_zero_pii_financial_summaries (
                summary_id, tenant_id, outlet_id, business_date, gross_sales_minor, net_sales_minor, tax_total_minor, invoice_count, last_synced_utc)
            VALUES (@id, @tid, @oid, @dt, @gross, @net, @tax, @cnt, @ts)
            ON CONFLICT (tenant_id, outlet_id, business_date) DO UPDATE
            SET gross_sales_minor = EXCLUDED.gross_sales_minor,
                net_sales_minor = EXCLUDED.net_sales_minor,
                tax_total_minor = EXCLUDED.tax_total_minor,
                invoice_count = EXCLUDED.invoice_count,
                last_synced_utc = EXCLUDED.last_synced_utc;
            """,
            conn,
            tx))
        {
            cmd.Parameters.AddWithValue("id", summaryId);
            cmd.Parameters.AddWithValue("tid", tenantId);
            cmd.Parameters.AddWithValue("oid", outletId);
            cmd.Parameters.AddWithValue("dt", businessDate);
            cmd.Parameters.AddWithValue("gross", grossSalesMinor);
            cmd.Parameters.AddWithValue("net", netSalesMinor);
            cmd.Parameters.AddWithValue("tax", taxTotalMinor);
            cmd.Parameters.AddWithValue("cnt", invoiceCount);
            cmd.Parameters.AddWithValue("ts", syncedAtUtc);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return new SyncPushOutcome(true, 200, "MODE_C_SUMMARY_SYNCED", summaryId, null, "Zero-PII financial summary synced.");
    }

    public async Task<SyncPushOutcome> PushModeDCrmRecordAsync(
        Guid tenantId,
        Guid outletId,
        Guid customerId,
        long loyaltyPoints,
        string maskedPhone,
        CancellationToken ct = default)
    {
        var (mode, paused, _) = await ReadConsentStateAsync(tenantId, outletId, ct);
        if (mode < DataBoundaryMode.ModeD_OptInFullAndLoyaltySync || paused)
        {
            return new SyncPushOutcome(false, 403, "MODE_D_REQUIRED", null, null, "Mode D consent required to sync multi-outlet CRM/loyalty records.");
        }

        var id = UuidV7.NewGuid();
        await using var conn = new NpgsqlConnection(_cloudVaultConnStr);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await SetRlsTenantAsync(conn, tx, tenantId, ct);

        await using (var cmd = new NpgsqlCommand(
            """
            INSERT INTO public.cloud_optin_crm_loyalty_records (
                record_id, tenant_id, outlet_id, customer_id, loyalty_points, masked_phone, last_synced_utc)
            VALUES (@id, @tid, @oid, @cid, @pts, @mph, NOW())
            ON CONFLICT (tenant_id, outlet_id, customer_id) DO UPDATE
            SET loyalty_points = EXCLUDED.loyalty_points, masked_phone = EXCLUDED.masked_phone, last_synced_utc = NOW();
            """,
            conn,
            tx))
        {
            cmd.Parameters.AddWithValue("id", id);
            cmd.Parameters.AddWithValue("tid", tenantId);
            cmd.Parameters.AddWithValue("oid", outletId);
            cmd.Parameters.AddWithValue("cid", customerId);
            cmd.Parameters.AddWithValue("pts", loyaltyPoints);
            cmd.Parameters.AddWithValue("mph", maskedPhone);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return new SyncPushOutcome(true, 200, "MODE_D_CRM_SYNCED", id, null, "Mode D CRM loyalty synced.");
    }

    public async Task<MultiOutletSyncedPulse> QuerySyncedMultiOutletPulseAsync(
        Guid tenantId,
        DateOnly businessDate,
        DateTimeOffset evaluationUtcNow,
        TimeSpan staleThreshold,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_cloudVaultConnStr);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await SetRlsTenantAsync(conn, tx, tenantId, ct);

        long gross = 0, net = 0, tax = 0;
        int cnt = 0;
        var freshness = new List<OutletFreshnessStatus>();

        await using (var cmd = new NpgsqlCommand(
            """
            SELECT outlet_id, gross_sales_minor, net_sales_minor, tax_total_minor, invoice_count, last_synced_utc
            FROM public.cloud_zero_pii_financial_summaries
            WHERE tenant_id = @tid AND business_date = @dt;
            """,
            conn,
            tx))
        {
            cmd.Parameters.AddWithValue("tid", tenantId);
            cmd.Parameters.AddWithValue("dt", businessDate);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var oid = r.GetGuid(0);
                gross += r.GetInt64(1);
                net += r.GetInt64(2);
                tax += r.GetInt64(3);
                cnt += r.GetInt32(4);
                var syncedAt = r.GetFieldValue<DateTimeOffset>(5);
                bool isStale = (evaluationUtcNow - syncedAt) > staleThreshold;
                freshness.Add(new OutletFreshnessStatus(oid, syncedAt, isStale));
            }
        }
        await tx.CommitAsync(ct);

        var source = freshness.Any(f => f.IsStale) ? ReportDataSource.PARTIAL_SYNC : ReportDataSource.SYNCED_CLOUD;
        return new MultiOutletSyncedPulse(source, gross, net, tax, cnt, freshness);
    }

    public async Task<CloudErasureCertificate> CryptographicCloudPurgeAsync(
        AuthorizationSubject ownerActor,
        Guid outletId,
        DateTimeOffset utcNow,
        CancellationToken ct = default)
    {
        var rbac = RbacPolicyEngine.Evaluate(ownerActor, outletId, Permissions.SyncConsentManage, utcNow);
        if (!rbac.Allowed)
        {
            throw new UnauthorizedAccessException(rbac.Message ?? "Owner authorization required for cryptographic cloud purge.");
        }

        int deletedCount = 0;
        await using (var cc = new NpgsqlConnection(_cloudVaultConnStr))
        {
            await cc.OpenAsync(ct);
            await using var tx = await cc.BeginTransactionAsync(ct);
            await SetRlsTenantAsync(cc, tx, ownerActor.TenantId, ct);

            foreach (var table in new[]
            {
                "cloud_dr_encrypted_snapshots",
                "cloud_zero_pii_financial_summaries",
                "cloud_optin_crm_loyalty_records"
            })
            {
                await using var delCmd = new NpgsqlCommand($"DELETE FROM public.{table} WHERE tenant_id = @tid AND outlet_id = @oid;", cc, tx);
                delCmd.Parameters.AddWithValue("tid", ownerActor.TenantId);
                delCmd.Parameters.AddWithValue("oid", outletId);
                deletedCount += await delCmd.ExecuteNonQueryAsync(ct);
            }
            await tx.CommitAsync(ct);
        }

        // Shred active DEK cryptographically & revert local Hub consent to Mode A Strict Local-Only
        string? existingDekId = null;
        await using (var lc = new NpgsqlConnection(_localHubConnStr))
        {
            await lc.OpenAsync(ct);
            await using (var readCmd = new NpgsqlCommand("SELECT dek_key_id FROM public.sync_consent_contracts WHERE outlet_id = @oid AND tenant_id = @tid;", lc))
            {
                readCmd.Parameters.AddWithValue("oid", outletId);
                readCmd.Parameters.AddWithValue("tid", ownerActor.TenantId);
                existingDekId = (await readCmd.ExecuteScalarAsync(ct)) as string;
            }

            if (!string.IsNullOrEmpty(existingDekId))
            {
                ShredDek(existingDekId);
            }

            await using var updCmd = new NpgsqlCommand(
                """
                UPDATE public.sync_consent_contracts
                SET data_boundary_mode = 0, is_paused = FALSE, dek_shredded_at_utc = @now, signed_at_utc = @now
                WHERE outlet_id = @oid AND tenant_id = @tid;
                """,
                lc);
            updCmd.Parameters.AddWithValue("oid", outletId);
            updCmd.Parameters.AddWithValue("tid", ownerActor.TenantId);
            updCmd.Parameters.AddWithValue("now", utcNow);
            await updCmd.ExecuteNonQueryAsync(ct);
        }

        var certId = UuidV7.NewGuid();
        var canonical = $"{certId}|{ownerActor.TenantId}|{outletId}|{deletedCount}|TRUE|{utcNow:O}";
        using var hmac = new HMACSHA256(_certificateSigningKey);
        var sigHex = Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes(canonical)));

        await using (var lc = new NpgsqlConnection(_localHubConnStr))
        {
            await lc.OpenAsync(ct);
            await using var ins = new NpgsqlCommand(
                """
                INSERT INTO public.sync_erasure_certificates (
                    certificate_id, tenant_id, outlet_id, cloud_rows_deleted, dek_shredded, signature_hex, issued_at_utc)
                VALUES (@cid, @tid, @oid, @del, TRUE, @sig, @now);
                """,
                lc);
            ins.Parameters.AddWithValue("cid", certId);
            ins.Parameters.AddWithValue("tid", ownerActor.TenantId);
            ins.Parameters.AddWithValue("oid", outletId);
            ins.Parameters.AddWithValue("del", deletedCount);
            ins.Parameters.AddWithValue("sig", sigHex);
            ins.Parameters.AddWithValue("now", utcNow);
            await ins.ExecuteNonQueryAsync(ct);
        }

        return new CloudErasureCertificate(certId, ownerActor.TenantId, outletId, deletedCount, true, utcNow, sigHex);
    }

    private string GetOrCreateDekForOutlet(Guid outletId)
    {
        lock (_dekLock)
        {
            var prefix = $"dek-{outletId:N}-";
            var active = _activeDeks.Keys.FirstOrDefault(k => k.StartsWith(prefix, StringComparison.Ordinal) && !_shreddedDekIds.Contains(k));
            if (active is not null)
            {
                return active;
            }
            var newId = $"{prefix}{Guid.NewGuid():N}"[..36];
            _activeDeks[newId] = RandomNumberGenerator.GetBytes(32);
            return newId;
        }
    }

    private byte[] GetActiveDekBytesOrThrow(string dekKeyId)
    {
        lock (_dekLock)
        {
            if (_shreddedDekIds.Contains(dekKeyId) || !_activeDeks.TryGetValue(dekKeyId, out var keyBytes))
            {
                throw new CryptographicException($"DEK_SHREDDED_OR_DESTROYED: Data Encryption Key '{dekKeyId}' has been cryptographically purged.");
            }
            return keyBytes;
        }
    }

    private void ShredDek(string dekKeyId)
    {
        lock (_dekLock)
        {
            _shreddedDekIds.Add(dekKeyId);
            if (_activeDeks.TryRemove(dekKeyId, out var keyBytes))
            {
                CryptographicOperations.ZeroMemory(keyBytes);
            }
        }
    }

    private async Task<(DataBoundaryMode Mode, bool Paused, string? DekKeyId)> ReadConsentStateAsync(Guid tenantId, Guid outletId, CancellationToken ct)
    {
        await using var conn = new NpgsqlConnection(_localHubConnStr);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            "SELECT data_boundary_mode, is_paused, dek_key_id FROM public.sync_consent_contracts WHERE outlet_id = @oid AND tenant_id = @tid;",
            conn);
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.AddWithValue("tid", tenantId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct))
        {
            return (DataBoundaryMode.ModeA_StrictLocalOnly, false, null);
        }
        return ((DataBoundaryMode)r.GetInt32(0), r.GetBoolean(1), r.IsDBNull(2) ? null : r.GetString(2));
    }

    private static async Task SetRlsTenantAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid tenantId, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("SELECT set_config('app.current_tenant_id', @tid, true);", conn, tx);
        cmd.Parameters.AddWithValue("tid", tenantId.ToString());
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
