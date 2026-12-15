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
using System.Security.Cryptography;
using System.Text.Json;
using Npgsql;
using Pinnacle.Domain.Security;
using Pinnacle.Security.Privacy;

namespace Pinnacle.Data.Customers;

public sealed record CustomerMaskedProfile(
    Guid CustomerId,
    string MaskedName,
    string MaskedPhone,
    string? MaskedEmail,
    string LoyaltyTierId,
    long PointsBalance,
    long WalletBalanceMinor,
    int VisitCount,
    bool IsAnonymized);

public sealed record RevealedCustomerPiiResponse(
    Guid CustomerId,
    string FullName,
    string PhoneE164,
    string? Email,
    string CacheControl,
    DateTimeOffset ExpiresAtUtc);

/// <summary>
/// Step 2.3 Privacy-First CRM &amp; Loyalty Ledger with API-level PII masking, 60s audited reveal,
/// duplicate merge, loyalty clawback, and DPDP/GDPR Right-to-Erasure anonymization.
/// </summary>
public sealed class CustomerCrmAndLoyaltyService
{
    private readonly string _connectionString;
    private readonly byte[] _outletPepper32;
    private readonly byte[] _piiKey32;

    public CustomerCrmAndLoyaltyService(string connectionString, byte[] outletPepper32, byte[] piiKey32)
    {
        if (outletPepper32.Length < 32 || piiKey32.Length != 32)
        {
            throw new ArgumentException("Requires 32-byte pepper and 32-byte AES-256 PII encryption key.");
        }
        _connectionString = connectionString;
        _outletPepper32 = outletPepper32;
        _piiKey32 = piiKey32;
    }

    public async Task ApplyCrmMigrationsAsync(string migrationsDir, CancellationToken ct = default)
    {
        var files = new[]
        {
            "001_OutletCoreSchema.sql",
            "002_MenuAndOrdersSchema.sql",
            "005_CrmLoyaltyAndCustomerAuth.sql"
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

    public async Task<CustomerMaskedProfile> CreateOrUpdateCustomerAsync(
        Guid outletId,
        string fullName,
        string phone,
        string? email = null,
        string? dobMonthDay = null,
        string? anniversaryMonthDay = null,
        CancellationToken ct = default)
    {
        var normalizedPhone = PiiMasker.NormalizePhoneE164(phone);
        var phoneHash = PiiMasker.ComputeSaltedPhoneHashSha256(_outletPepper32, normalizedPhone);
        var maskedPhone = PiiMasker.MaskPhone(normalizedPhone);
        var maskedName = PiiMasker.MaskName(fullName);
        var maskedEmail = PiiMasker.MaskEmail(email);

        var customerId = UuidV7.NewGuid();
        var aad = $"cust:{outletId:D}:{customerId:D}";

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using (var findCmd = new NpgsqlCommand(
            "SELECT customer_id FROM public.customers WHERE outlet_id = @oid AND phone_hash_sha256 = @ph;",
            conn))
        {
            findCmd.Parameters.AddWithValue("oid", outletId);
            findCmd.Parameters.AddWithValue("ph", phoneHash);
            if (await findCmd.ExecuteScalarAsync(ct) is Guid existingId)
            {
                customerId = existingId;
                aad = $"cust:{outletId:D}:{customerId:D}";
            }
        }

        var encPhone = AesGcmPiiVault.Encrypt(_piiKey32, normalizedPhone, aad);
        var encName = AesGcmPiiVault.Encrypt(_piiKey32, fullName.Trim(), aad);
        var encEmail = string.IsNullOrWhiteSpace(email) ? null : AesGcmPiiVault.Encrypt(_piiKey32, email.Trim(), aad);

        await using var cmd = new NpgsqlCommand(
            @"INSERT INTO public.customers
              (customer_id, outlet_id, phone_hash_sha256, encrypted_phone_blob, encrypted_email_blob, encrypted_full_name_blob,
               masked_phone, masked_name, masked_email, dob_month_day, anniversary_month_day)
              VALUES
              (@cid, @oid, @ph, @ep, @ee, @en, @mp, @mn, @me, @dob, @ann)
              ON CONFLICT (outlet_id, phone_hash_sha256) DO UPDATE SET
               encrypted_phone_blob = EXCLUDED.encrypted_phone_blob,
               encrypted_email_blob = COALESCE(EXCLUDED.encrypted_email_blob, public.customers.encrypted_email_blob),
               encrypted_full_name_blob = EXCLUDED.encrypted_full_name_blob,
               masked_phone = EXCLUDED.masked_phone,
               masked_name = EXCLUDED.masked_name,
               masked_email = COALESCE(EXCLUDED.masked_email, public.customers.masked_email),
               dob_month_day = COALESCE(EXCLUDED.dob_month_day, public.customers.dob_month_day),
               anniversary_month_day = COALESCE(EXCLUDED.anniversary_month_day, public.customers.anniversary_month_day),
               updated_at_utc = NOW();",
            conn);
        cmd.Parameters.AddWithValue("cid", customerId);
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.AddWithValue("ph", phoneHash);
        cmd.Parameters.AddWithValue("ep", encPhone);
        cmd.Parameters.AddWithValue("ee", (object?)encEmail ?? DBNull.Value);
        cmd.Parameters.AddWithValue("en", encName);
        cmd.Parameters.AddWithValue("mp", maskedPhone);
        cmd.Parameters.AddWithValue("mn", maskedName);
        cmd.Parameters.AddWithValue("me", (object?)maskedEmail ?? DBNull.Value);
        cmd.Parameters.AddWithValue("dob", (object?)dobMonthDay ?? DBNull.Value);
        cmd.Parameters.AddWithValue("ann", (object?)anniversaryMonthDay ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync(ct);

        return (await LookupMaskedByIdAsync(outletId, customerId, ct))!;
    }

    public async Task<CustomerMaskedProfile?> LookupMaskedByPhoneAsync(
        AuthorizationSubject actor,
        Guid outletId,
        string phone,
        CancellationToken ct = default)
    {
        var decision = RbacPolicyEngine.Evaluate(actor, outletId, Permissions.CustomerLookupMasked, DateTimeOffset.UtcNow);
        if (!decision.Allowed) throw new UnauthorizedAccessException($"{decision.DenialCode}: {decision.Message}");

        var phoneHash = PiiMasker.ComputeSaltedPhoneHashSha256(_outletPepper32, PiiMasker.NormalizePhoneE164(phone));
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            @"SELECT customer_id, masked_name, masked_phone, masked_email, loyalty_tier_id, points_balance, wallet_balance_minor, visit_count, is_anonymized
              FROM public.customers WHERE outlet_id = @oid AND phone_hash_sha256 = @ph AND merged_into_customer_id IS NULL;",
            conn);
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.AddWithValue("ph", phoneHash);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return null;
        return new CustomerMaskedProfile(
            r.GetGuid(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3),
            r.GetString(4), r.GetInt64(5), r.GetInt64(6), r.GetInt32(7), r.GetBoolean(8));
    }

    public async Task<CustomerMaskedProfile?> LookupMaskedByIdAsync(Guid outletId, Guid customerId, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            @"SELECT customer_id, masked_name, masked_phone, masked_email, loyalty_tier_id, points_balance, wallet_balance_minor, visit_count, is_anonymized
              FROM public.customers WHERE outlet_id = @oid AND customer_id = @cid;",
            conn);
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.AddWithValue("cid", customerId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return null;
        return new CustomerMaskedProfile(
            r.GetGuid(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3),
            r.GetString(4), r.GetInt64(5), r.GetInt64(6), r.GetInt32(7), r.GetBoolean(8));
    }

    public async Task<RevealedCustomerPiiResponse> RevealCustomerPiiAsync(
        Guid tenantId,
        Guid outletId,
        Guid customerId,
        AuthorizationSubject actor,
        string reasonCode,
        CancellationToken ct = default)
    {
        var now = DateTimeOffset.UtcNow;
        var decision = RbacPolicyEngine.Evaluate(actor, outletId, Permissions.CustomerPiiReveal, now);
        if (!decision.Allowed) throw new UnauthorizedAccessException($"{decision.DenialCode}: {decision.Message}");
        if (string.IsNullOrWhiteSpace(reasonCode)) throw new ArgumentException("Audit reason_code is required to reveal customer PII.", nameof(reasonCode));

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        byte[] encPhone, encName;
        byte[]? encEmail;
        bool isAnon;
        await using (var cmd = new NpgsqlCommand(
            "SELECT encrypted_phone_blob, encrypted_full_name_blob, encrypted_email_blob, is_anonymized FROM public.customers WHERE outlet_id = @oid AND customer_id = @cid;",
            conn, tx))
        {
            cmd.Parameters.AddWithValue("oid", outletId);
            cmd.Parameters.AddWithValue("cid", customerId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) throw new InvalidOperationException("Customer not found.");
            encPhone = (byte[])r[0];
            encName = (byte[])r[1];
            encEmail = r.IsDBNull(2) ? null : (byte[])r[2];
            isAnon = r.GetBoolean(3);
        }

        if (isAnon) throw new InvalidOperationException("CUSTOMER_ANONYMIZED: PII was permanently erased under Right-to-Erasure.");

        await using (var audit = new NpgsqlCommand(
            @"INSERT INTO public.audit_events (event_id, tenant_id, outlet_id, actor_user_id, actor_device_id, action, resource_type, resource_id, details_json)
              VALUES (@eid, @tid, @oid, @act, @dev, 'CUSTOMER_PII_REVEALED', 'CUSTOMER', @cid, @det::jsonb);",
            conn, tx))
        {
            audit.Parameters.AddWithValue("eid", UuidV7.NewGuid());
            audit.Parameters.AddWithValue("tid", tenantId);
            audit.Parameters.AddWithValue("oid", outletId);
            audit.Parameters.AddWithValue("act", actor.UserId);
            audit.Parameters.AddWithValue("dev", actor.TerminalId ?? Guid.Empty);
            audit.Parameters.AddWithValue("cid", customerId.ToString());
            audit.Parameters.AddWithValue("det", JsonSerializer.Serialize(new { reasonCode }));
            await audit.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);

        var aad = $"cust:{outletId:D}:{customerId:D}";
        var phone = AesGcmPiiVault.Decrypt(_piiKey32, encPhone, aad);
        var name = AesGcmPiiVault.Decrypt(_piiKey32, encName, aad);
        var email = encEmail is null ? null : AesGcmPiiVault.Decrypt(_piiKey32, encEmail, aad);
        return new RevealedCustomerPiiResponse(customerId, name, phone, email, "no-store, private, max-age=60", now.AddSeconds(60));
    }

    public async Task SetConsentAsync(Guid customerId, string consentType, bool granted, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            @"INSERT INTO public.customer_consents (consent_id, customer_id, consent_type, granted, updated_at_utc)
              VALUES (@id, @cid, @ct, @gr, NOW())
              ON CONFLICT (customer_id, consent_type) DO UPDATE SET granted = EXCLUDED.granted, updated_at_utc = NOW();",
            conn);
        cmd.Parameters.AddWithValue("id", UuidV7.NewGuid());
        cmd.Parameters.AddWithValue("cid", customerId);
        cmd.Parameters.AddWithValue("ct", consentType);
        cmd.Parameters.AddWithValue("gr", granted);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<bool> HasConsentAsync(Guid customerId, string consentType, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            "SELECT granted FROM public.customer_consents WHERE customer_id = @cid AND consent_type = @ct;",
            conn);
        cmd.Parameters.AddWithValue("cid", customerId);
        cmd.Parameters.AddWithValue("ct", consentType);
        var res = await cmd.ExecuteScalarAsync(ct);
        return res is bool b && b;
    }

    public async Task EarnLoyaltyPointsAsync(Guid idempotencyKey, Guid outletId, Guid customerId, Guid orderId, Guid invoiceId, long points, CancellationToken ct = default)
    {
        if (points <= 0) throw new ArgumentOutOfRangeException(nameof(points));
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        await using (var ins = new NpgsqlCommand(
            @"INSERT INTO public.loyalty_ledger (entry_id, outlet_id, customer_id, order_id, invoice_id, entry_type, points_delta, idempotency_key)
              VALUES (@eid, @oid, @cid, @ord, @iid, 'EARN_BILL', @pts, @ik) ON CONFLICT (idempotency_key) DO NOTHING;",
            conn, tx))
        {
            ins.Parameters.AddWithValue("eid", UuidV7.NewGuid());
            ins.Parameters.AddWithValue("oid", outletId);
            ins.Parameters.AddWithValue("cid", customerId);
            ins.Parameters.AddWithValue("ord", orderId);
            ins.Parameters.AddWithValue("iid", invoiceId);
            ins.Parameters.AddWithValue("pts", points);
            ins.Parameters.AddWithValue("ik", idempotencyKey);
            if (await ins.ExecuteNonQueryAsync(ct) == 0) { await tx.CommitAsync(ct); return; }
        }

        await using (var upd = new NpgsqlCommand(
            "UPDATE public.customers SET points_balance = points_balance + @pts, visit_count = visit_count + 1, updated_at_utc = NOW() WHERE customer_id = @cid;",
            conn, tx))
        {
            upd.Parameters.AddWithValue("pts", points);
            upd.Parameters.AddWithValue("cid", customerId);
            await upd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
    }

    public async Task RedeemLoyaltyPointsVerifiedAsync(
        Guid idempotencyKey,
        Guid outletId,
        Guid customerId,
        Guid invoiceId,
        long pointsToBurn,
        string? verifiedProofToken,
        Func<string, bool> verifyProof,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(verifiedProofToken) || !verifyProof(verifiedProofToken))
        {
            throw new UnauthorizedAccessException("LOYALTY_VERIFICATION_REQUIRED: Customer OTP, passkey, or counter proof required before burning loyalty points.");
        }
        if (pointsToBurn <= 0) throw new ArgumentOutOfRangeException(nameof(pointsToBurn));

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        long currentPts;
        await using (var sel = new NpgsqlCommand("SELECT points_balance FROM public.customers WHERE customer_id = @cid AND outlet_id = @oid FOR UPDATE;", conn, tx))
        {
            sel.Parameters.AddWithValue("cid", customerId);
            sel.Parameters.AddWithValue("oid", outletId);
            currentPts = (long)(await sel.ExecuteScalarAsync(ct) ?? 0L);
        }

        if (currentPts < pointsToBurn) throw new InvalidOperationException("INSUFFICIENT_LOYALTY_POINTS");

        await using (var ins = new NpgsqlCommand(
            @"INSERT INTO public.loyalty_ledger (entry_id, outlet_id, customer_id, invoice_id, entry_type, points_delta, verification_proof, idempotency_key)
              VALUES (@eid, @oid, @cid, @iid, 'REDEEM_BILL', @pts, @vp, @ik);",
            conn, tx))
        {
            ins.Parameters.AddWithValue("eid", UuidV7.NewGuid());
            ins.Parameters.AddWithValue("oid", outletId);
            ins.Parameters.AddWithValue("cid", customerId);
            ins.Parameters.AddWithValue("iid", invoiceId);
            ins.Parameters.AddWithValue("pts", -pointsToBurn);
            ins.Parameters.AddWithValue("vp", "VERIFIED");
            ins.Parameters.AddWithValue("ik", idempotencyKey);
            await ins.ExecuteNonQueryAsync(ct);
        }

        await using (var upd = new NpgsqlCommand(
            "UPDATE public.customers SET points_balance = points_balance - @pts, updated_at_utc = NOW() WHERE customer_id = @cid;",
            conn, tx))
        {
            upd.Parameters.AddWithValue("pts", pointsToBurn);
            upd.Parameters.AddWithValue("cid", customerId);
            await upd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
    }

    public async Task ClawbackLoyaltyOnRefundAsync(Guid idempotencyKey, Guid outletId, Guid customerId, Guid invoiceId, long clawbackPoints, CancellationToken ct = default)
    {
        if (clawbackPoints <= 0) return;
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        long currentPts;
        await using (var sel = new NpgsqlCommand("SELECT points_balance FROM public.customers WHERE customer_id = @cid FOR UPDATE;", conn, tx))
        {
            sel.Parameters.AddWithValue("cid", customerId);
            currentPts = (long)(await sel.ExecuteScalarAsync(ct) ?? 0L);
        }

        var actualDeduct = Math.Min(currentPts, clawbackPoints);
        await using (var ins = new NpgsqlCommand(
            @"INSERT INTO public.loyalty_ledger (entry_id, outlet_id, customer_id, invoice_id, entry_type, points_delta, idempotency_key)
              VALUES (@eid, @oid, @cid, @iid, 'CLAWBACK_REFUND', @pts, @ik);",
            conn, tx))
        {
            ins.Parameters.AddWithValue("eid", UuidV7.NewGuid());
            ins.Parameters.AddWithValue("oid", outletId);
            ins.Parameters.AddWithValue("cid", customerId);
            ins.Parameters.AddWithValue("iid", invoiceId);
            ins.Parameters.AddWithValue("pts", -actualDeduct);
            ins.Parameters.AddWithValue("ik", idempotencyKey);
            await ins.ExecuteNonQueryAsync(ct);
        }

        await using (var upd = new NpgsqlCommand("UPDATE public.customers SET points_balance = points_balance - @pts WHERE customer_id = @cid;", conn, tx))
        {
            upd.Parameters.AddWithValue("pts", actualDeduct);
            upd.Parameters.AddWithValue("cid", customerId);
            await upd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
    }

    public async Task AnonymizeCustomerRightToErasureAsync(
        Guid tenantId,
        Guid outletId,
        Guid customerId,
        AuthorizationSubject actor,
        CancellationToken ct = default)
    {
        var decision = RbacPolicyEngine.Evaluate(actor, outletId, Permissions.CustomerAnonymize, DateTimeOffset.UtcNow);
        if (!decision.Allowed) throw new UnauthorizedAccessException($"{decision.DenialCode}: {decision.Message}");

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        var deadBlob = RandomNumberGenerator.GetBytes(32);
        var anonHash = $"anon-{Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant()}";
        await using (var cmd = new NpgsqlCommand(
            @"UPDATE public.customers
              SET phone_hash_sha256 = @ah,
                  encrypted_phone_blob = @db,
                  encrypted_email_blob = NULL,
                  encrypted_full_name_blob = @db,
                  masked_phone = 'ANONYMIZED',
                  masked_name = 'ANONYMIZED',
                  masked_email = NULL,
                  dob_month_day = NULL,
                  anniversary_month_day = NULL,
                  dietary_allergy_notes = NULL,
                  is_anonymized = TRUE,
                  updated_at_utc = NOW()
              WHERE outlet_id = @oid AND customer_id = @cid;",
            conn, tx))
        {
            cmd.Parameters.AddWithValue("ah", anonHash);
            cmd.Parameters.AddWithValue("db", deadBlob);
            cmd.Parameters.AddWithValue("oid", outletId);
            cmd.Parameters.AddWithValue("cid", customerId);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        await using (var audit = new NpgsqlCommand(
            @"INSERT INTO public.audit_events (event_id, tenant_id, outlet_id, actor_user_id, actor_device_id, action, resource_type, resource_id, details_json)
              VALUES (@eid, @tid, @oid, @act, @dev, 'CUSTOMER_ANONYMIZED', 'CUSTOMER', @cid, '{}'::jsonb);",
            conn, tx))
        {
            audit.Parameters.AddWithValue("eid", UuidV7.NewGuid());
            audit.Parameters.AddWithValue("tid", tenantId);
            audit.Parameters.AddWithValue("oid", outletId);
            audit.Parameters.AddWithValue("act", actor.UserId);
            audit.Parameters.AddWithValue("dev", actor.TerminalId ?? Guid.Empty);
            audit.Parameters.AddWithValue("cid", customerId.ToString());
            await audit.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
    }
}
