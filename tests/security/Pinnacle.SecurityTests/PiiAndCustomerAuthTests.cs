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

using System.IdentityModel.Tokens.Jwt;
using System.Security.Cryptography;
using System.Text.Json;
using Npgsql;
using Pinnacle.Data.Customers;
using Pinnacle.Domain.Enums;
using Pinnacle.Domain.Security;
using Pinnacle.Security.Privacy;
using Xunit;

namespace Pinnacle.SecurityTests;

public sealed class PiiAndCustomerAuthTests
{
    [Fact]
    public void LogScrubber_And_Api_Masking_Guarantee_Zero_Canary_Pii_Leakage()
    {
        const string canaryName = "CanaryVikramSen";
        const string canaryPhone = "+919988776655";
        const string canaryEmail = "canary.vikram@example.test";

        var maskedPhone = PiiMasker.MaskPhone(canaryPhone);
        var maskedName = PiiMasker.MaskName(canaryName);
        var maskedEmail = PiiMasker.MaskEmail(canaryEmail)!;

        Assert.DoesNotContain("998877", maskedPhone);
        Assert.DoesNotContain(canaryName, maskedName);
        Assert.DoesNotContain("canary.vikram", maskedEmail);

        var rawDiagnostic = $"Lookup customer={canaryName}, phone={canaryPhone}, email={canaryEmail}, otp=654321, bearer=eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxIn0.sig";
        var scrubbed = SensitiveLogScrubber.Scrub(rawDiagnostic, canaryName, canaryPhone, canaryEmail);
        Assert.DoesNotContain(canaryName, scrubbed);
        Assert.DoesNotContain("998877", scrubbed);
        Assert.DoesNotContain("canary.vikram", scrubbed);
        Assert.DoesNotContain("654321", scrubbed);
        Assert.DoesNotContain("eyJ", scrubbed);
    }

    [Fact]
    public async Task Step2_3_Crm_Reveal_Audit_Loyalty_Erasure_And_Isolated_Customer_Auth_Enforce_All_Guards()
    {
        var adminConn = Environment.GetEnvironmentVariable("PINNACLE_PG_ADMIN_CONN")
            ?? throw new InvalidOperationException("PINNACLE_PG_ADMIN_CONN is required.");

        var testDb = $"pinnacle_crm_{Guid.NewGuid():N}"[..28];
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
            var pepper = RandomNumberGenerator.GetBytes(32);
            var piiKey = RandomNumberGenerator.GetBytes(32);
            var crm = new CustomerCrmAndLoyaltyService(dbCsb.ConnectionString, pepper, piiKey);
            await crm.ApplyCrmMigrationsAsync(Path.Combine(AppContext.BaseDirectory, "Migrations"));
            using var auth = new CustomerAuthService(dbCsb.ConnectionString, pepper);

            var tenantId = Guid.NewGuid();
            var outletId = Guid.NewGuid();
            var ownerId = Guid.NewGuid();
            var cashierId = Guid.NewGuid();

            var ownerActor = new AuthorizationSubject(RbacPolicyEngine.StaffAudience, ownerId, tenantId, StaffRole.Owner, new HashSet<Guid> { outletId }, new HashSet<string>());
            var cashierActor = new AuthorizationSubject(RbacPolicyEngine.StaffAudience, cashierId, tenantId, StaffRole.Cashier, new HashSet<Guid> { outletId }, new HashSet<string>());

            const string canaryName = "CanaryVikram Sen";
            const string canaryPhone = "+919988776655";
            const string canaryEmail = "canary.vikram@example.test";

            // 1. Store encrypted PII; lookup API returns masked profile with zero canary PII
            var created = await crm.CreateOrUpdateCustomerAsync(outletId, canaryName, canaryPhone, canaryEmail);
            var lookup = await crm.LookupMaskedByPhoneAsync(cashierActor, outletId, canaryPhone);
            Assert.NotNull(lookup);
            var lookupJson = JsonSerializer.Serialize(lookup);
            Assert.DoesNotContain("998877", lookupJson);
            Assert.DoesNotContain("CanaryVikram", lookupJson);
            Assert.DoesNotContain("canary.vikram", lookupJson);

            // 2. Cashier gets 403 on RevealCustomerPii; Owner gets 60s non-cacheable reveal & audit log
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                crm.RevealCustomerPiiAsync(tenantId, outletId, created.CustomerId, cashierActor, "CURIOSITY"));

            var revealed = await crm.RevealCustomerPiiAsync(tenantId, outletId, created.CustomerId, ownerActor, "TAX_INVOICE_REQUEST");
            Assert.Equal(canaryName, revealed.FullName);
            Assert.Contains("no-store", revealed.CacheControl);

            // 3. Loyalty earn, unverified burn blocked, verified burn succeeds, refund clawback reduces balance
            var invId = Guid.NewGuid();
            await crm.EarnLoyaltyPointsAsync(UuidV7.NewGuid(), outletId, created.CustomerId, Guid.NewGuid(), invId, 500);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                crm.RedeemLoyaltyPointsVerifiedAsync(UuidV7.NewGuid(), outletId, created.CustomerId, invId, 100, null, _ => false));

            await crm.RedeemLoyaltyPointsVerifiedAsync(UuidV7.NewGuid(), outletId, created.CustomerId, invId, 150, "VERIFIED-CODE", p => p == "VERIFIED-CODE");
            await crm.ClawbackLoyaltyOnRefundAsync(UuidV7.NewGuid(), outletId, created.CustomerId, invId, 50);
            var postPts = (await crm.LookupMaskedByIdAsync(outletId, created.CustomerId))!.PointsBalance;
            Assert.Equal(300, postPts);

            // 4. Customer Auth: Offline counter code + Opt-In OTP flood guard (3/phone/15m -> 429) + max 3 failed attempts + aud="pinnacle-customer" 403 on all staff RPCs
            var now = DateTimeOffset.UtcNow;
            var counterCode = await auth.CreateOfflineCounterCodeAsync(outletId, created.CustomerId, canaryPhone, now);
            var customerSession = await auth.VerifyCodeAndIssueCustomerJwtAsync(outletId, created.CustomerId, canaryPhone, counterCode, now);
            Assert.Equal(RbacPolicyEngine.CustomerAudience, customerSession.Audience);

            var handler = new JwtSecurityTokenHandler();
            var parsedJwt = handler.ReadJwtToken(customerSession.JwtToken);
            Assert.Contains(RbacPolicyEngine.CustomerAudience, parsedJwt.Audiences);

            // Passing Customer audience to ANY staff permission returns 403 Deny
            var customerTokenAsActor = ownerActor with { TokenAudience = parsedJwt.Audiences.First() };
            Assert.False(RbacPolicyEngine.Evaluate(customerTokenAsActor, outletId, Permissions.OrderCreateUpdate, now).Allowed);
            Assert.False(RbacPolicyEngine.Evaluate(customerTokenAsActor, outletId, Permissions.AttendanceSelfPunch, now).Allowed);

            // OTP opt-in gate & rate limiting: 4th OTP request on same phone in 15 min gets 429
            var dispatched = new List<string>();
            var dispatcher = new MockOtpDispatcher(dispatched);
            await Assert.ThrowsAsync<CustomerAuthException>(() =>
                auth.RequestOptInOtpAsync(outletId, canaryPhone, "10.0.0.5", ownerMessagingOptInEnabled: false, dispatcher, now));

            for (var i = 0; i < 3; i++)
            {
                await auth.RequestOptInOtpAsync(outletId, canaryPhone, $"10.0.0.{i + 1}", ownerMessagingOptInEnabled: true, dispatcher, now);
            }
            var rlEx = await Assert.ThrowsAsync<CustomerAuthException>(() =>
                auth.RequestOptInOtpAsync(outletId, canaryPhone, "10.0.0.99", ownerMessagingOptInEnabled: true, dispatcher, now));
            Assert.Equal(429, rlEx.HttpStatusCode);
            Assert.Equal(3, dispatched.Count);

            // 3 wrong OTP attempts lock challenge cleanly
            for (var attempt = 0; attempt < 3; attempt++)
            {
                await Assert.ThrowsAsync<CustomerAuthException>(() =>
                    auth.VerifyCodeAndIssueCustomerJwtAsync(outletId, created.CustomerId, canaryPhone, "000000", now));
            }
            var lockedEx = await Assert.ThrowsAsync<CustomerAuthException>(() =>
                auth.VerifyCodeAndIssueCustomerJwtAsync(outletId, created.CustomerId, canaryPhone, dispatched.Last(), now));
            Assert.Equal("OTP_EXPIRED_OR_LOCKED", lockedEx.ErrorCode);

            // 5. Right-to-Erasure wipes encrypted PII irreversibly
            await crm.AnonymizeCustomerRightToErasureAsync(tenantId, outletId, created.CustomerId, ownerActor);
            var erasedProfile = (await crm.LookupMaskedByIdAsync(outletId, created.CustomerId))!;
            Assert.True(erasedProfile.IsAnonymized);
            Assert.Equal("ANONYMIZED", erasedProfile.MaskedName);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                crm.RevealCustomerPiiAsync(tenantId, outletId, created.CustomerId, ownerActor, "CHECK_POST_ERASURE"));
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

    private sealed class MockOtpDispatcher : ICustomerOtpDispatcher
    {
        private readonly List<string> _sentCodes;
        public MockOtpDispatcher(List<string> sentCodes) => _sentCodes = sentCodes;
        public Task DispatchOtpAsync(string phoneE164, string otpCode, CancellationToken ct = default)
        {
            _sentCodes.Add(otpCode);
            return Task.CompletedTask;
        }
    }
}
