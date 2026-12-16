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
using Grpc.Core;
using Grpc.Core.Interceptors;
using Pinnacle.Contracts.Grpc.V1;
using Pinnacle.Data.Pos;
using Pinnacle.Data.Security;
using Pinnacle.Domain.Enums;
using Pinnacle.Domain.Security;
using Pinnacle.Security.Certificates;

namespace Pinnacle.OutletService.Security;

/// <summary>
/// Centralized gRPC interceptor enforcing UUIDv7 idempotency_key presence on mutations and RbacPolicyEngine checks.
/// </summary>
public sealed class RbacAndIdempotencyInterceptor : Interceptor
{
    private static readonly Dictionary<string, (string Permission, bool IsMutation)> MethodRules = new(StringComparer.Ordinal)
    {
        ["/pinnacle.v1.CatalogService/ListMenuItems"] = (Permissions.CatalogRead, false),
        ["/pinnacle.v1.CatalogService/UpsertMenuItem"] = (Permissions.CatalogWrite, true),
        ["/pinnacle.v1.CatalogService/ToggleItemAvailability"] = (Permissions.CatalogToggle86, true),
        ["/pinnacle.v1.OrderService/CreateOrUpdateOrder"] = (Permissions.OrderCreateUpdate, true),
        ["/pinnacle.v1.OrderService/FireOrderKot"] = (Permissions.OrderFireKot, true),
        ["/pinnacle.v1.OrderService/VoidOrderLine"] = (Permissions.OrderVoidPostKot, true),
        ["/pinnacle.v1.OrderService/CloseAndInvoiceOrder"] = (Permissions.OrderSettleInvoice, true),
        ["/pinnacle.v1.OrderService/IssueCreditNote"] = (Permissions.OrderRefundCreditNote, true),
        ["/pinnacle.v1.KitchenService/BumpTicket"] = (Permissions.KitchenTicketBumpRecall, true),
        ["/pinnacle.v1.AttendanceShiftService/GenerateRotatingAttendanceQr"] = (Permissions.AttendanceQrGenerateDelegated, true),
        ["/pinnacle.v1.AttendanceShiftService/SubmitEmployeePunch"] = (Permissions.AttendanceSelfPunch, true),
        ["/pinnacle.v1.DeviceService/RevokePairedDevice"] = (Permissions.DeviceRevoke, true),
        ["/pinnacle.v1.AuditService/QueryAuditEvents"] = (Permissions.AuditLogRead, false)
    };

    public override async Task<TResponse> UnaryServerHandler<TRequest, TResponse>(
        TRequest request,
        ServerCallContext context,
        UnaryServerMethod<TRequest, TResponse> continuation)
    {
        var httpCtx = context.GetHttpContext();
        var deviceClaims = httpCtx.Items["DeviceClaims"] as DeviceCertificateClaims
            ?? throw new RpcException(new Status(StatusCode.Unauthenticated, "UNAUTHENTICATED_DEVICE"));

        if (MethodRules.TryGetValue(context.Method, out var rule))
        {
            if (rule.IsMutation)
            {
                var idempProp = typeof(TRequest).GetProperty("IdempotencyKey");
                var keyVal = idempProp?.GetValue(request) as string;
                if (!UuidV7.IsValidUuidV7(keyVal))
                {
                    throw new RpcException(new Status(StatusCode.InvalidArgument, "VALID_UUIDV7_IDEMPOTENCY_KEY_REQUIRED"));
                }
            }

            var audienceHeader = context.RequestHeaders.GetValue("x-pinnacle-aud") ?? RbacPolicyEngine.StaffAudience;
            var outletProp = typeof(TRequest).GetProperty("OutletId");
            var reqOutletRaw = outletProp?.GetValue(request) as string;
            var targetOutletId = Guid.TryParse(reqOutletRaw, out var parsedOutlet) ? parsedOutlet : deviceClaims.OutletId;

            var assignedOutlets = new HashSet<Guid> { deviceClaims.OutletId };
            AuthorizationSubject subject;
            var opToken = context.RequestHeaders.GetValue("x-pinnacle-operator-token");
            var opSvc = httpCtx.RequestServices.GetService<StaffOperatorService>();
            if (!string.IsNullOrWhiteSpace(opToken) && opSvc is not null)
            {
                subject = opSvc.TryValidateOperatorToken(opToken, deviceClaims.TenantId, deviceClaims.OutletId, deviceClaims.DeviceId)
                    ?? throw new RpcException(new Status(StatusCode.Unauthenticated, "INVALID_OR_EXPIRED_OPERATOR_TOKEN"));
            }
            else
            {
                subject = new AuthorizationSubject(
                    TokenAudience: audienceHeader,
                    UserId: deviceClaims.DeviceId,
                    TenantId: deviceClaims.TenantId,
                    Role: deviceClaims.Role,
                    AssignedOutletIds: assignedOutlets,
                    DelegatedManagerPermissions: new HashSet<string>(),
                    TerminalId: deviceClaims.DeviceId);
            }

            var decision = RbacPolicyEngine.Evaluate(subject, targetOutletId, rule.Permission, DateTimeOffset.UtcNow);
            if (!decision.Allowed)
            {
                throw new RpcException(new Status(StatusCode.PermissionDenied, $"{decision.DenialCode}: {decision.Message}"));
            }
        }

        return await continuation(request, context);
    }
}

public sealed class CatalogGrpcServiceImpl : CatalogService.CatalogServiceBase
{
    private readonly ConcurrentDictionary<string, MenuItemDto> _items = new(StringComparer.Ordinal);

    public override Task<ListMenuItemsResponse> ListMenuItems(ListMenuItemsRequest request, ServerCallContext context)
    {
        var resp = new ListMenuItemsResponse();
        var filtered = _items.Values
            .Where(i => request.IncludeUnavailable || i.IsAvailable)
            .OrderBy(i => i.CategoryId, StringComparer.Ordinal)
            .ThenBy(i => i.NameGuestLang, StringComparer.Ordinal);
        resp.Items.AddRange(filtered);
        return Task.FromResult(resp);
    }

    public override Task<MenuItemDto> UpsertMenuItem(UpsertMenuItemRequest request, ServerCallContext context)
    {
        var item = request.Item?.Clone() ?? new MenuItemDto();
        if (string.IsNullOrWhiteSpace(item.ItemId))
        {
            item.ItemId = UuidV7.NewIdempotencyKey();
        }
        _items[item.ItemId] = item;
        return Task.FromResult(item);
    }

    public override Task<OperationAck> ToggleItemAvailability(ToggleItemAvailabilityRequest request, ServerCallContext context)
    {
        if (!string.IsNullOrWhiteSpace(request.ItemId) && _items.TryGetValue(request.ItemId, out var existing))
        {
            existing.IsAvailable = request.IsAvailable;
        }

        return Task.FromResult(new OperationAck
        {
            Accepted = true,
            ResourceId = request.ItemId,
            IdempotencyKey = request.IdempotencyKey,
            Status = "UPDATED"
        });
    }
}

public sealed class OrderGrpcServiceImpl : OrderService.OrderServiceBase
{
    private readonly PosOrderLifecycleService? _pos;

    public OrderGrpcServiceImpl(IServiceProvider services) => _pos = services.GetService<PosOrderLifecycleService>();

    public override Task<OrderSummary> CreateOrUpdateOrder(CreateOrUpdateOrderRequest request, ServerCallContext context)
    {
        return Task.FromResult(new OrderSummary
        {
            OrderId = string.IsNullOrWhiteSpace(request.OrderId) ? UuidV7.NewIdempotencyKey() : request.OrderId,
            OrderNumber = "ORD-0001",
            Status = "OPEN"
        });
    }

    public override async Task<OperationAck> FireOrderKot(FireOrderKotRequest request, ServerCallContext context)
    {
        if (_pos is not null &&
            Guid.TryParse(request.IdempotencyKey, out var ik) &&
            Guid.TryParse(request.OutletId, out var oid) &&
            Guid.TryParse(request.OrderId, out var ord))
        {
            var fired = await _pos.FireOrderKotIdempotentAsync(ik, oid, ord, context.CancellationToken);
            var label = fired.Tickets is { Count: > 0 }
                ? string.Join(",", fired.Tickets.Select(t => t.KotDisplayNumber))
                : "FIRED";
            return new OperationAck
            {
                Accepted = true,
                ResourceId = fired.KotIds.FirstOrDefault().ToString(),
                IdempotencyKey = request.IdempotencyKey,
                Status = label
            };
        }

        return new OperationAck
        {
            Accepted = true,
            ResourceId = request.OrderId,
            IdempotencyKey = request.IdempotencyKey,
            Status = "FIRED"
        };
    }

    public override Task<InvoiceSummary> CloseAndInvoiceOrder(CloseAndInvoiceOrderRequest request, ServerCallContext context)
    {
        return Task.FromResult(new InvoiceSummary
        {
            InvoiceId = UuidV7.NewIdempotencyKey(),
            InvoiceNumber = "INV-0001"
        });
    }
}
