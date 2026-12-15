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

using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Pinnacle.Contracts.Grpc.V1;
using Pinnacle.Domain.Enums;
using Pinnacle.Domain.Security;
using Pinnacle.OutletService;
using Pinnacle.Security.Certificates;
using Xunit;

namespace Pinnacle.SecurityTests;

public sealed class RbacMatrixTests
{
    private static readonly Guid TenantId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid OutletA = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
    private static readonly Guid OutletB = Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc");
    private static readonly Guid Terminal1 = Guid.Parse("dddddddd-dddd-dddd-dddd-dddddddddddd");
    private static readonly Guid Terminal2 = Guid.Parse("eeeeeeee-eeee-eeee-eeee-eeeeeeeeeeee");

    [Fact]
    public void UuidV7_Generator_And_Validator_Rejects_Non_V7_Keys()
    {
        var v7 = UuidV7.NewIdempotencyKey();
        Assert.True(UuidV7.IsValidUuidV7(v7));

        var v4 = Guid.NewGuid().ToString("D");
        Assert.False(UuidV7.IsValidUuidV7(v4));
        Assert.False(UuidV7.IsValidUuidV7(""));
        Assert.False(UuidV7.IsValidUuidV7("not-a-uuid"));
    }

    [Theory]
    [InlineData(StaffRole.Owner, Permissions.DeviceRevoke, true)]
    [InlineData(StaffRole.Owner, Permissions.CustomerPiiReveal, true)]
    [InlineData(StaffRole.Owner, Permissions.AttendanceQrGenerate, true)]
    [InlineData(StaffRole.Manager, Permissions.OrderVoidPostKot, true)]
    [InlineData(StaffRole.Manager, Permissions.AttendanceQrGenerate, true)]
    [InlineData(StaffRole.Manager, Permissions.DeviceRevoke, false)] // requires explicit Owner grant
    [InlineData(StaffRole.Manager, Permissions.CustomerPiiReveal, false)] // requires explicit Owner grant
    [InlineData(StaffRole.Cashier, Permissions.OrderSettleInvoice, true)]
    [InlineData(StaffRole.Cashier, Permissions.OrderVoidPostKot, false)] // requires Manager override
    [InlineData(StaffRole.Cashier, Permissions.AttendanceQrGenerate, false)] // requires delegation
    [InlineData(StaffRole.Cashier, Permissions.CatalogWrite, false)]
    [InlineData(StaffRole.Captain, Permissions.OrderCreateUpdate, true)]
    [InlineData(StaffRole.Captain, Permissions.OrderFireKot, true)]
    [InlineData(StaffRole.Captain, Permissions.OrderSettleInvoice, false)] // Captain cannot settle bills
    [InlineData(StaffRole.Captain, Permissions.OrderTableMerge, false)]
    [InlineData(StaffRole.KitchenStaff, Permissions.KitchenTicketBumpRecall, true)]
    [InlineData(StaffRole.KitchenStaff, Permissions.CatalogToggle86, true)]
    [InlineData(StaffRole.KitchenStaff, Permissions.OrderSettleInvoice, false)]
    [InlineData(StaffRole.Employee, Permissions.AttendanceSelfPunch, true)]
    [InlineData(StaffRole.Employee, Permissions.OrderCreateUpdate, false)]
    [InlineData(StaffRole.Employee, Permissions.KitchenTicketStream, false)]
    public void Rbac_Matrix_Enforces_Exact_Allow_And_Deny_Across_All_6_Staff_Roles(
        StaffRole role,
        string permission,
        bool expectedAllowed)
    {
        var now = DateTimeOffset.UtcNow;
        var subject = new AuthorizationSubject(
            RbacPolicyEngine.StaffAudience,
            Guid.NewGuid(),
            TenantId,
            role,
            new HashSet<Guid> { OutletA },
            new HashSet<string>());

        var decision = RbacPolicyEngine.Evaluate(subject, OutletA, permission, now);
        Assert.Equal(expectedAllowed, decision.Allowed);
    }

    [Fact]
    public void CrossOutlet_And_CustomerToken_And_CorporateLocked_Are_Blocked()
    {
        var now = DateTimeOffset.UtcNow;

        // Cross-outlet token denied
        var managerOutletA = new AuthorizationSubject(
            RbacPolicyEngine.StaffAudience,
            Guid.NewGuid(),
            TenantId,
            StaffRole.Manager,
            new HashSet<Guid> { OutletA },
            new HashSet<string>());
        var crossOutlet = RbacPolicyEngine.Evaluate(managerOutletA, OutletB, Permissions.OrderCreateUpdate, now);
        Assert.False(crossOutlet.Allowed);
        Assert.Equal("CROSS_OUTLET_FORBIDDEN", crossOutlet.DenialCode);

        // CORPORATE_LOCKED item cannot be edited by Manager, only Owner
        var lockedDeny = RbacPolicyEngine.Evaluate(managerOutletA, OutletA, Permissions.CatalogWrite, now, isCorporateLockedResource: true);
        Assert.False(lockedDeny.Allowed);
        Assert.Equal("CORPORATE_LOCKED_FORBIDDEN", lockedDeny.DenialCode);

        // Customer token (aud="pinnacle-customer") receives 403 on EVERY staff permission
        var customerSubject = new AuthorizationSubject(
            RbacPolicyEngine.CustomerAudience,
            Guid.NewGuid(),
            TenantId,
            StaffRole.Owner, // even if role claim spoofed, aud rejects immediately!
            new HashSet<Guid> { OutletA },
            new HashSet<string>());

        foreach (var perm in new[]
        {
            Permissions.OrderCreateUpdate,
            Permissions.OrderSettleInvoice,
            Permissions.KitchenTicketBumpRecall,
            Permissions.AttendanceSelfPunch,
            Permissions.AttendanceQrGenerate,
            Permissions.CustomerPiiReveal,
            Permissions.AuditLogRead
        })
        {
            var res = RbacPolicyEngine.Evaluate(customerSubject, OutletA, perm, now);
            Assert.False(res.Allowed);
            Assert.Equal("CUSTOMER_OR_NONSTAFF_TOKEN_FORBIDDEN", res.DenialCode);
        }
    }

    [Fact]
    public void Biller_Attendance_Qr_Delegation_And_Manager_Override_Tokens_Enforce_Windows()
    {
        var now = new DateTimeOffset(2026, 12, 15, 14, 0, 0, TimeSpan.Zero);
        var cashierId = Guid.NewGuid();

        // 1. Cashier without delegation -> denied
        var noDel = new AuthorizationSubject(
            RbacPolicyEngine.StaffAudience, cashierId, TenantId, StaffRole.Cashier,
            new HashSet<Guid> { OutletA }, new HashSet<string>(), TerminalId: Terminal1);
        Assert.Equal("DELEGATION_REQUIRED", RbacPolicyEngine.Evaluate(noDel, OutletA, Permissions.AttendanceQrGenerateDelegated, now).DenialCode);

        // 2. Active delegation for Terminal1 -> allowed
        var grant = new AttendanceQrDelegationGrant(Guid.NewGuid(), TenantId, OutletA, cashierId, Terminal1, now.AddMinutes(-5), now.AddHours(4), false);
        var withDel = noDel with { ActiveAttendanceDelegation = grant };
        Assert.True(RbacPolicyEngine.Evaluate(withDel, OutletA, Permissions.AttendanceQrGenerateDelegated, now).Allowed);

        // 3. Wrong terminal -> denied
        var wrongTerm = withDel with { TerminalId = Terminal2 };
        Assert.Equal("DELEGATION_TERMINAL_MISMATCH", RbacPolicyEngine.Evaluate(wrongTerm, OutletA, Permissions.AttendanceQrGenerateDelegated, now).DenialCode);

        // 4. Expired -> denied; Revoked -> denied
        Assert.Equal("DELEGATION_EXPIRED", RbacPolicyEngine.Evaluate(withDel, OutletA, Permissions.AttendanceQrGenerateDelegated, now.AddHours(5)).DenialCode);
        var revoked = withDel with { ActiveAttendanceDelegation = grant with { IsRevoked = true } };
        Assert.Equal("DELEGATION_REVOKED", RbacPolicyEngine.Evaluate(revoked, OutletA, Permissions.AttendanceQrGenerateDelegated, now).DenialCode);

        // 5. Manager 60s single-use override token for post-KOT void
        var overrideTicket = new OverrideApprovalTicket("OVR-1", TenantId, OutletA, Permissions.OrderVoidPostKot, now, now.AddSeconds(60), false);
        var withOverride = noDel with { OverrideTicket = overrideTicket };
        Assert.True(RbacPolicyEngine.Evaluate(withOverride, OutletA, Permissions.OrderVoidPostKot, now.AddSeconds(30)).Allowed);
        Assert.Equal("OVERRIDE_TOKEN_EXPIRED", RbacPolicyEngine.Evaluate(withOverride, OutletA, Permissions.OrderVoidPostKot, now.AddSeconds(61)).DenialCode);
        Assert.Equal("OVERRIDE_TOKEN_ALREADY_USED", RbacPolicyEngine.Evaluate(withOverride with { OverrideTicket = overrideTicket with { IsConsumed = true } }, OutletA, Permissions.OrderVoidPostKot, now.AddSeconds(10)).DenialCode);
    }

    [Fact]
    public async Task Grpc_Mtls_Server_Enforces_UuidV7_Idempotency_And_Rbac_Matrix()
    {
        IKeyProtector protector = OperatingSystem.IsWindows()
            ? new DpapiKeyProtector()
            : new AesGcmKeyProtector(RandomNumberGenerator.GetBytes(32));

        using var ca = OutletCertificateAuthority.Create(TenantId, OutletA, protector);
        using var serverCert = ca.IssueHubServerCertificate();
        var registry = new DeviceTrustRegistry();

        var captainId = Guid.NewGuid();
        using var captainCert = ca.IssueDeviceClientCertificate(captainId, StaffRole.Captain);
        registry.RegisterPairedDevice(new PairedDeviceRecord(captainId, TenantId, OutletA, StaffRole.Captain, "Captain Tab", captainCert.GetCertHashString(HashAlgorithmName.SHA256), DateTimeOffset.UtcNow, false, null));

        var cashierId = Guid.NewGuid();
        using var cashierCert = ca.IssueDeviceClientCertificate(cashierId, StaffRole.Cashier);
        registry.RegisterPairedDevice(new PairedDeviceRecord(cashierId, TenantId, OutletA, StaffRole.Cashier, "POS-1", cashierCert.GetCertHashString(HashAlgorithmName.SHA256), DateTimeOffset.UtcNow, false, null));

        var app = OutletHubHostBuilder.Build(Array.Empty<string>(), new OutletHubIdentity(TenantId, OutletA), ca, registry, serverCert, listenPort: 0);
        await app.StartAsync();
        try
        {
            var server = app.Services.GetRequiredService<IServer>();
            var httpsBase = new Uri(server.Features.Get<IServerAddressesFeature>()!.Addresses.First());

            GrpcChannel OpenChannel(X509Certificate2 clientCert)
            {
                var handler = new SocketsHttpHandler { UseProxy = false };
                handler.SslOptions.ClientCertificates = new X509CertificateCollection { clientCert };
                handler.SslOptions.RemoteCertificateValidationCallback = (_, cert, _, _) =>
                {
                    if (cert is null) return false;
                    using var c = new X509Certificate2(cert);
                    using var ch = new X509Chain();
                    ch.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                    ch.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
                    ch.ChainPolicy.CustomTrustStore.Add(ca.CaPublicCertificate);
                    return ch.Build(c);
                };
                return GrpcChannel.ForAddress(httpsBase, new GrpcChannelOptions { HttpHandler = handler });
            }

            using var captainChannel = OpenChannel(captainCert);
            var captainOrders = new OrderService.OrderServiceClient(captainChannel);

            // Non-UUIDv7 idempotency key rejected with InvalidArgument
            var invalidIdempEx = await Assert.ThrowsAsync<RpcException>(async () =>
                await captainOrders.CreateOrUpdateOrderAsync(new CreateOrUpdateOrderRequest
                {
                    IdempotencyKey = Guid.NewGuid().ToString("D"), // UUIDv4!
                    OutletId = OutletA.ToString("D"),
                    Channel = OrderChannelProto.OrderChannelDineIn
                }));
            Assert.Equal(StatusCode.InvalidArgument, invalidIdempEx.StatusCode);

            // Captain can create order with UUIDv7
            var created = await captainOrders.CreateOrUpdateOrderAsync(new CreateOrUpdateOrderRequest
            {
                IdempotencyKey = UuidV7.NewIdempotencyKey(),
                OutletId = OutletA.ToString("D"),
                Channel = OrderChannelProto.OrderChannelDineIn
            });
            Assert.Equal("OPEN", created.Status);

            // Captain CANNOT settle invoice (PermissionDenied)
            var settleEx = await Assert.ThrowsAsync<RpcException>(async () =>
                await captainOrders.CloseAndInvoiceOrderAsync(new CloseAndInvoiceOrderRequest
                {
                    IdempotencyKey = UuidV7.NewIdempotencyKey(),
                    OutletId = OutletA.ToString("D"),
                    OrderId = created.OrderId
                }));
            Assert.Equal(StatusCode.PermissionDenied, settleEx.StatusCode);

            // Customer audience header spoofed over mTLS -> PermissionDenied
            var custHeaders = new Metadata { { "x-pinnacle-aud", RbacPolicyEngine.CustomerAudience } };
            var custEx = await Assert.ThrowsAsync<RpcException>(async () =>
                await captainOrders.CreateOrUpdateOrderAsync(new CreateOrUpdateOrderRequest
                {
                    IdempotencyKey = UuidV7.NewIdempotencyKey(),
                    OutletId = OutletA.ToString("D")
                }, custHeaders));
            Assert.Equal(StatusCode.PermissionDenied, custEx.StatusCode);

            // Cashier CAN settle invoice
            using var cashierChannel = OpenChannel(cashierCert);
            var cashierOrders = new OrderService.OrderServiceClient(cashierChannel);
            var inv = await cashierOrders.CloseAndInvoiceOrderAsync(new CloseAndInvoiceOrderRequest
            {
                IdempotencyKey = UuidV7.NewIdempotencyKey(),
                OutletId = OutletA.ToString("D"),
                OrderId = created.OrderId
            });
            Assert.Equal("INV-0001", inv.InvoiceNumber);
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }
}
