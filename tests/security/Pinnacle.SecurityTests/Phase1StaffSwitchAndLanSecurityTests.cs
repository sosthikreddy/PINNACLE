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

using System.Net;
using System.Security.Cryptography;
using Npgsql;
using Pinnacle.Data.Migrations;
using Pinnacle.Data.Security;
using Pinnacle.Domain.Enums;
using Pinnacle.Domain.Security;
using Pinnacle.OutletService;
using Pinnacle.OutletService.Lan;
using Pinnacle.Security.Certificates;
using Xunit;

namespace Pinnacle.SecurityTests;

public sealed class Phase1StaffSwitchAndLanSecurityTests
{
    [Fact]
    public async Task Fast_Staff_Pin_Nfc_Switch_Lockout_And_Granular_Role_Caps_Enforced()
    {
        var adminConn = Environment.GetEnvironmentVariable("PINNACLE_PG_ADMIN_CONN")
            ?? throw new InvalidOperationException("PINNACLE_PG_ADMIN_CONN is required.");
        var dbName = $"pinnacle_sec1_{Guid.NewGuid():N}"[..28];
        var maintCsb = new NpgsqlConnectionStringBuilder(adminConn) { Database = "postgres" };
        var dbCsb = new NpgsqlConnectionStringBuilder(adminConn) { Database = dbName };

        await using (var mConn = new NpgsqlConnection(maintCsb.ConnectionString))
        {
            await mConn.OpenAsync();
            await using var cmd = new NpgsqlCommand($"CREATE DATABASE \"{dbName}\";", mConn);
            await cmd.ExecuteNonQueryAsync();
        }

        try
        {
            await OutletSchemaBootstrapper.ApplyAllOutletMigrationsAsync(
                dbCsb.ConnectionString,
                Path.Combine(AppContext.BaseDirectory, "Migrations"));

            var tenantId = Guid.NewGuid();
            var outletId = Guid.NewGuid();
            var ownerId = Guid.NewGuid();
            var terminalId = Guid.NewGuid();
            var svc = new StaffOperatorService(dbCsb.ConnectionString);

            var cashier = await svc.EnrollOrUpdateOperatorAsync(tenantId, outletId, ownerId, terminalId, null, "Rohan Cashier", StaffRole.Cashier, "2580", "NFC-CARD-7788", maxDiscountBps: 500, maxRefundMinor: 0);
            var captain = await svc.EnrollOrUpdateOperatorAsync(tenantId, outletId, ownerId, terminalId, null, "Anita Captain", StaffRole.Captain, "1357", "NFC-CARD-9900");
            var manager = await svc.EnrollOrUpdateOperatorAsync(tenantId, outletId, ownerId, terminalId, null, "Vikram Manager", StaffRole.Manager, "9090", null, maxDiscountBps: 2500, maxRefundMinor: 200_000);

            var now = DateTimeOffset.UtcNow;

            // 1. Instant 4-digit PIN switch & NFC switch verify JWT operator token
            var swPin = await svc.SwitchOperatorByPinAsync(tenantId, outletId, terminalId, "2580", now);
            Assert.Equal("PIN", swPin.SwitchMethod);
            Assert.Equal(StaffRole.Cashier, swPin.Role);
            var cashierSubject = svc.TryValidateOperatorToken(swPin.OperatorToken, tenantId, outletId, terminalId)!;
            Assert.NotNull(cashierSubject);

            var swNfc = await svc.SwitchOperatorByNfcBadgeAsync(tenantId, outletId, terminalId, "NFC-CARD-9900", now);
            Assert.Equal("NFC_BADGE", swNfc.SwitchMethod);
            Assert.Equal(StaffRole.Captain, swNfc.Role);
            var captainSubject = svc.TryValidateOperatorToken(swNfc.OperatorToken, tenantId, outletId, terminalId)!;
            Assert.NotNull(captainSubject);

            // 2. Role Cap Checks: Captain PRE_KOT allowed, POST_KOT denied; Cashier Discount <= 5% allowed, 10% requires Override
            Assert.True(RbacPolicyEngine.Evaluate(captainSubject, outletId, Permissions.OrderVoidPreKot, now).Allowed);
            Assert.False(RbacPolicyEngine.Evaluate(captainSubject, outletId, Permissions.OrderVoidPostKot, now).Allowed);

            Assert.True(RbacPolicyEngine.EvaluateDiscountCap(cashierSubject, outletId, 500, now).Allowed);
            var overCap = RbacPolicyEngine.EvaluateDiscountCap(cashierSubject, outletId, 1000, now);
            Assert.False(overCap.Allowed);
            Assert.Equal("DISCOUNT_CAP_EXCEEDED", overCap.DenialCode);

            var withOverride = cashierSubject with
            {
                OverrideTicket = new OverrideApprovalTicket("OV-DISC-1", tenantId, outletId, Permissions.OrderApplyHighDiscount, now.AddSeconds(-5), now.AddSeconds(55), false)
            };
            Assert.True(RbacPolicyEngine.EvaluateDiscountCap(withOverride, outletId, 1000, now).Allowed);

            var cashierRefundDenied = RbacPolicyEngine.EvaluateRefundCap(cashierSubject, outletId, 10_000, now);
            Assert.False(cashierRefundDenied.Allowed);
            Assert.True(RbacPolicyEngine.EvaluateRefundCap(
                svc.TryValidateOperatorToken((await svc.SwitchOperatorByPinAsync(tenantId, outletId, terminalId, "9090", now)).OperatorToken, tenantId, outletId, terminalId)!,
                outletId, 150_000, now).Allowed);

            // 3. 5 consecutive bad PIN attempts lock out operator
            for (var i = 0; i < 4; i++)
            {
                await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                    svc.VerifyOperatorPinForUserAsync(tenantId, outletId, cashier.UserId, terminalId, "0000", now));
            }
            var lockEx = await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                svc.VerifyOperatorPinForUserAsync(tenantId, outletId, cashier.UserId, terminalId, "0000", now));
            Assert.Contains("OPERATOR_PIN_LOCKED", lockEx.Message);
        }
        finally
        {
            await using var mConn = new NpgsqlConnection(maintCsb.ConnectionString);
            await mConn.OpenAsync();
            await using (var t = new NpgsqlCommand("SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = @db AND pid <> pg_backend_pid();", mConn))
            {
                t.Parameters.AddWithValue("db", dbName);
                await t.ExecuteNonQueryAsync();
            }
            await using var d = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{dbName}\";", mConn);
            await d.ExecuteNonQueryAsync();
        }
    }

    [Fact]
    public async Task Zero_Internet_Lan_Discovery_Beacon_Answers_With_Pinned_Ca_Thumbprint()
    {
        var tenantId = Guid.NewGuid();
        var outletId = Guid.NewGuid();
        IKeyProtector protector = OperatingSystem.IsWindows()
            ? new DpapiKeyProtector()
            : new AesGcmKeyProtector(RandomNumberGenerator.GetBytes(32));

        using var ca = OutletCertificateAuthority.Create(tenantId, outletId, protector);
        var discoveryPort = 54440 + RandomNumberGenerator.GetInt32(100, 900);
        using var svc = new PinnacleLanDiscoveryService(new OutletHubIdentity(tenantId, outletId), 5443, 5085, ca.CaSha256Thumbprint, discoveryPort);
        await svc.StartAsync(CancellationToken.None);
        await Task.Delay(120);

        try
        {
            var hubs = await PinnacleLanDiscoveryService.ProbeLanHubsAsync(discoveryPort, TimeSpan.FromMilliseconds(900), IPAddress.Loopback);
            var hit = Assert.Single(hubs);
            Assert.Equal(outletId, hit.OutletId);
            Assert.Equal(ca.CaSha256Thumbprint, hit.CaThumbprintSha256);
            Assert.Equal(5443, hit.GrpcPort);
        }
        finally
        {
            await svc.StopAsync(CancellationToken.None);
        }
    }
}
