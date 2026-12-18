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

using Pinnacle.Domain.Enums;

namespace Pinnacle.Domain.Security;

public static class Permissions
{
    // POS & Floor
    public const string OrderCreateUpdate = "pos.order.write";
    public const string OrderFireKot = "pos.kot.fire";
    public const string OrderVoidPreKot = "pos.void.pre_kot";
    public const string OrderVoidPostKot = "pos.void.post_kot";
    public const string OrderApplyHighDiscount = "pos.discount.high";
    public const string OrderSettleInvoice = "pos.bill.settle";
    public const string OrderTableMerge = "pos.table.merge";
    public const string OrderRefundCreditNote = "pos.refund.credit_note";
    public const string CashDrawerNoSale = "pos.drawer.no_sale";
    public const string ShiftOpenClose = "pos.shift.manage";

    // Kitchen
    public const string KitchenTicketStream = "kds.tickets.read";
    public const string KitchenTicketBumpRecall = "kds.tickets.bump";

    // Catalog & Media
    public const string CatalogRead = "catalog.read";
    public const string CatalogWrite = "catalog.write";
    public const string CatalogToggle86 = "catalog.toggle_86";
    public const string MediaUpload = "media.upload";

    // Khata, CRM, PII & Loyalty
    public const string KhataPostDebit = "khata.debit";
    public const string KhataPostOverLimit = "khata.debit.over_limit";
    public const string KhataRepayment = "khata.repay";
    public const string CustomerLookupMasked = "customer.lookup.masked";
    public const string CustomerPiiReveal = "customer.pii.reveal";
    public const string CustomerAnonymize = "customer.erase";

    // Inventory, Reporting & Aggregators
    public const string InventoryManage = "inventory.manage";
    public const string ReportingView = "reporting.view";
    public const string AggregatorBusyMode = "aggregator.busy_mode";

    // Attendance & Shifts
    public const string AttendanceQrGenerate = "attendance.qr.generate";
    public const string AttendanceQrGenerateDelegated = "attendance.qr.generate_delegated";
    public const string AttendanceQrDelegateGrant = "attendance.qr.delegate_grant";
    public const string AttendanceSelfPunch = "attendance.self.punch";

    // Approvals, Devices, Security & Admin
    public const string ApprovalIssueOverride = "approval.override.issue";
    public const string DevicePairManage = "device.pair.manage";
    public const string DeviceRevoke = "device.revoke";
    public const string SupportGrantManage = "support.grant.manage";
    public const string SyncConsentManage = "sync.consent.manage";
    public const string AuditLogRead = "audit.read";
}

public sealed record AttendanceQrDelegationGrant(
    Guid GrantId,
    Guid TenantId,
    Guid OutletId,
    Guid GrantedToUserId,
    Guid GrantedToTerminalId,
    DateTimeOffset ValidFromUtc,
    DateTimeOffset ValidUntilUtc,
    bool IsRevoked);

public sealed record OverrideApprovalTicket(
    string TokenId,
    Guid TenantId,
    Guid OutletId,
    string OperationType,
    DateTimeOffset IssuedAtUtc,
    DateTimeOffset ExpiresAtUtc,
    bool IsConsumed);

public sealed record AuthorizationSubject(
    string TokenAudience,
    Guid UserId,
    Guid TenantId,
    StaffRole? Role,
    IReadOnlySet<Guid> AssignedOutletIds,
    IReadOnlySet<string> DelegatedManagerPermissions,
    Guid? TerminalId = null,
    AttendanceQrDelegationGrant? ActiveAttendanceDelegation = null,
    OverrideApprovalTicket? OverrideTicket = null,
    int? MaxDiscountBps = null,
    long? MaxRefundMinor = null);

public sealed record AuthorizationDecision(bool Allowed, string? DenialCode, string? Message)
{
    public static AuthorizationDecision Allow() => new(true, null, null);
    public static AuthorizationDecision Deny(string code, string message) => new(false, code, message);
}

/// <summary>
/// Single authoritative RBAC/ABAC policy engine shared identically across Local Hub API, Windows, and Android checks.
/// </summary>
public static class RbacPolicyEngine
{
    public const string StaffAudience = "pinnacle-staff";
    public const string CustomerAudience = "pinnacle-customer";

    private static readonly HashSet<string> OverrideProtectedPermissions = new(StringComparer.Ordinal)
    {
        Permissions.OrderVoidPostKot,
        Permissions.OrderApplyHighDiscount,
        Permissions.OrderRefundCreditNote,
        Permissions.KhataPostOverLimit,
        Permissions.CashDrawerNoSale
    };

    private static readonly Dictionary<StaffRole, HashSet<string>> RoleBasePermissions = new()
    {
        [StaffRole.Owner] = new HashSet<string>(StringComparer.Ordinal)
        {
            Permissions.OrderCreateUpdate, Permissions.OrderFireKot, Permissions.OrderVoidPreKot,
            Permissions.OrderVoidPostKot, Permissions.OrderApplyHighDiscount, Permissions.OrderSettleInvoice,
            Permissions.OrderTableMerge, Permissions.OrderRefundCreditNote, Permissions.CashDrawerNoSale,
            Permissions.ShiftOpenClose, Permissions.KitchenTicketStream, Permissions.KitchenTicketBumpRecall,
            Permissions.CatalogRead, Permissions.CatalogWrite, Permissions.CatalogToggle86, Permissions.MediaUpload,
            Permissions.KhataPostDebit, Permissions.KhataPostOverLimit, Permissions.KhataRepayment,
            Permissions.CustomerLookupMasked, Permissions.CustomerPiiReveal, Permissions.CustomerAnonymize,
            Permissions.InventoryManage, Permissions.ReportingView, Permissions.AggregatorBusyMode,
            Permissions.AttendanceQrGenerate, Permissions.AttendanceQrDelegateGrant, Permissions.AttendanceSelfPunch,
            Permissions.ApprovalIssueOverride, Permissions.DevicePairManage, Permissions.DeviceRevoke,
            Permissions.SupportGrantManage, Permissions.SyncConsentManage, Permissions.AuditLogRead
        },
        [StaffRole.Manager] = new HashSet<string>(StringComparer.Ordinal)
        {
            // Baseline operational Manager capabilities; Owner-delegatable permissions checked via DelegatedManagerPermissions when configured
            Permissions.OrderCreateUpdate, Permissions.OrderFireKot, Permissions.OrderVoidPreKot,
            Permissions.OrderVoidPostKot, Permissions.OrderApplyHighDiscount, Permissions.OrderSettleInvoice,
            Permissions.OrderTableMerge, Permissions.OrderRefundCreditNote, Permissions.CashDrawerNoSale,
            Permissions.ShiftOpenClose, Permissions.KitchenTicketStream, Permissions.KitchenTicketBumpRecall,
            Permissions.CatalogRead, Permissions.CatalogWrite, Permissions.CatalogToggle86, Permissions.MediaUpload,
            Permissions.KhataPostDebit, Permissions.KhataPostOverLimit, Permissions.KhataRepayment,
            Permissions.CustomerLookupMasked, Permissions.InventoryManage, Permissions.ReportingView,
            Permissions.AggregatorBusyMode, Permissions.AttendanceQrGenerate, Permissions.AttendanceQrDelegateGrant,
            Permissions.AttendanceSelfPunch, Permissions.ApprovalIssueOverride, Permissions.DevicePairManage
        },
        [StaffRole.Cashier] = new HashSet<string>(StringComparer.Ordinal)
        {
            Permissions.OrderCreateUpdate, Permissions.OrderFireKot, Permissions.OrderVoidPreKot,
            Permissions.OrderSettleInvoice, Permissions.OrderTableMerge, Permissions.ShiftOpenClose,
            Permissions.CatalogRead, Permissions.KhataPostDebit, Permissions.KhataRepayment,
            Permissions.CustomerLookupMasked, Permissions.AttendanceSelfPunch
            // Explicitly excludes AttendanceQrGenerate (requires delegation) and high-risk overrides without OverrideTicket
        },
        [StaffRole.Captain] = new HashSet<string>(StringComparer.Ordinal)
        {
            Permissions.OrderCreateUpdate, Permissions.OrderFireKot, Permissions.OrderVoidPreKot,
            Permissions.CatalogRead, Permissions.AttendanceSelfPunch
            // Explicitly blocks billing settlement, refunds, table merges, admin, and PII reveal
        },
        [StaffRole.KitchenStaff] = new HashSet<string>(StringComparer.Ordinal)
        {
            Permissions.KitchenTicketStream, Permissions.KitchenTicketBumpRecall,
            Permissions.CatalogRead, Permissions.CatalogToggle86, Permissions.AttendanceSelfPunch
        },
        [StaffRole.Employee] = new HashSet<string>(StringComparer.Ordinal)
        {
            Permissions.AttendanceSelfPunch
        },
        [StaffRole.InventoryStaff] = new HashSet<string>(StringComparer.Ordinal)
        {
            Permissions.InventoryManage, Permissions.CatalogRead,
            Permissions.CatalogToggle86, Permissions.AttendanceSelfPunch
        }
    };

    private static readonly HashSet<string> ManagerOwnerDelegatableOnly = new(StringComparer.Ordinal)
    {
        Permissions.CustomerPiiReveal,
        Permissions.CustomerAnonymize,
        Permissions.DeviceRevoke,
        Permissions.SupportGrantManage,
        Permissions.SyncConsentManage,
        Permissions.AuditLogRead
    };

    public static AuthorizationDecision Evaluate(
        AuthorizationSubject subject,
        Guid targetOutletId,
        string permission,
        DateTimeOffset utcNow,
        bool isCorporateLockedResource = false)
    {
        // Rule 0.2 #4: Strict Customer vs. Staff Auth Isolation
        if (!string.Equals(subject.TokenAudience, StaffAudience, StringComparison.Ordinal))
        {
            return AuthorizationDecision.Deny(
                "CUSTOMER_OR_NONSTAFF_TOKEN_FORBIDDEN",
                "Only verified staff tokens (aud='pinnacle-staff') may access outlet operational APIs.");
        }

        if (subject.Role is null || !RoleBasePermissions.TryGetValue(subject.Role.Value, out var allowedSet))
        {
            return AuthorizationDecision.Deny("INVALID_STAFF_ROLE", "Missing or unrecognized staff role.");
        }

        if (!subject.AssignedOutletIds.Contains(targetOutletId))
        {
            return AuthorizationDecision.Deny("CROSS_OUTLET_FORBIDDEN", "Actor is not assigned to the target outlet.");
        }

        // Rule 5.2: Franchise governance lock — Managers cannot modify CORPORATE_LOCKED items
        if (isCorporateLockedResource && subject.Role != StaffRole.Owner && permission == Permissions.CatalogWrite)
        {
            return AuthorizationDecision.Deny("CORPORATE_LOCKED_FORBIDDEN", "Only Owner/Corporate may edit CORPORATE_LOCKED menu definitions.");
        }

        // Special Rule: Delegated Biller Attendance QR generation
        if (permission == Permissions.AttendanceQrGenerateDelegated)
        {
            if (subject.Role is StaffRole.Owner or StaffRole.Manager)
            {
                return AuthorizationDecision.Allow();
            }

            if (subject.Role == StaffRole.Cashier)
            {
                return ValidateAttendanceDelegation(subject, targetOutletId, utcNow);
            }

            return AuthorizationDecision.Deny("ATTENDANCE_QR_FORBIDDEN", "Role is never permitted to display Attendance QR.");
        }

        // Standard AttendanceQrGenerate is Owner/Manager only unless Cashier calls delegated permission
        if (permission == Permissions.AttendanceQrGenerate && subject.Role == StaffRole.Cashier)
        {
            return ValidateAttendanceDelegation(subject, targetOutletId, utcNow);
        }

        // Manager-to-Cashier single-use 60s Override Approval path
        if (subject.Role == StaffRole.Cashier && OverrideProtectedPermissions.Contains(permission))
        {
            return ValidateOverrideTicket(subject, targetOutletId, permission, utcNow);
        }

        // Manager optional Owner-granted sensitive permissions
        if (subject.Role == StaffRole.Manager && ManagerOwnerDelegatableOnly.Contains(permission))
        {
            return subject.DelegatedManagerPermissions.Contains(permission)
                ? AuthorizationDecision.Allow()
                : AuthorizationDecision.Deny("MANAGER_PERMISSION_NOT_GRANTED", $"Owner has not granted '{permission}' to this Manager.");
        }

        // Manager baseline permission restriction if explicit permission filter is active
        if (subject.Role == StaffRole.Manager &&
            subject.DelegatedManagerPermissions.Count > 0 &&
            !subject.DelegatedManagerPermissions.Contains(permission) &&
            !allowedSet.Contains(permission))
        {
            return AuthorizationDecision.Deny("ROLE_PERMISSION_DENIED", $"Manager lacks '{permission}'.");
        }

        if (allowedSet.Contains(permission))
        {
            return AuthorizationDecision.Allow();
        }

        return AuthorizationDecision.Deny("ROLE_PERMISSION_DENIED", $"Role '{subject.Role}' is denied permission '{permission}'.");
    }

    private static AuthorizationDecision ValidateAttendanceDelegation(
        AuthorizationSubject subject,
        Guid targetOutletId,
        DateTimeOffset utcNow)
    {
        var g = subject.ActiveAttendanceDelegation;
        if (g is null)
        {
            return AuthorizationDecision.Deny("DELEGATION_REQUIRED", "Cashier/Biller Attendance QR requires an active Manager/Owner delegation grant.");
        }

        if (g.IsRevoked)
        {
            return AuthorizationDecision.Deny("DELEGATION_REVOKED", "Attendance QR delegation grant has been revoked.");
        }

        if (g.TenantId != subject.TenantId || g.OutletId != targetOutletId || g.GrantedToUserId != subject.UserId)
        {
            return AuthorizationDecision.Deny("DELEGATION_SUBJECT_MISMATCH", "Delegation grant does not match actor or outlet.");
        }

        if (subject.TerminalId is null || g.GrantedToTerminalId != subject.TerminalId.Value)
        {
            return AuthorizationDecision.Deny("DELEGATION_TERMINAL_MISMATCH", "Delegation grant is bound to a different POS terminal.");
        }

        if (utcNow < g.ValidFromUtc || utcNow > g.ValidUntilUtc || (g.ValidUntilUtc - g.ValidFromUtc) > TimeSpan.FromHours(24))
        {
            return AuthorizationDecision.Deny("DELEGATION_EXPIRED", "Attendance QR delegation grant is expired or outside valid window.");
        }

        return AuthorizationDecision.Allow();
    }

    private static AuthorizationDecision ValidateOverrideTicket(
        AuthorizationSubject subject,
        Guid targetOutletId,
        string permission,
        DateTimeOffset utcNow)
    {
        var t = subject.OverrideTicket;
        if (t is null)
        {
            return AuthorizationDecision.Deny("MANAGER_OVERRIDE_REQUIRED", $"Cashier action '{permission}' requires a single-use Manager/Owner override approval token.");
        }

        if (t.IsConsumed)
        {
            return AuthorizationDecision.Deny("OVERRIDE_TOKEN_ALREADY_USED", "Override approval token has already been consumed.");
        }

        if (t.TenantId != subject.TenantId || t.OutletId != targetOutletId || !string.Equals(t.OperationType, permission, StringComparison.Ordinal))
        {
            return AuthorizationDecision.Deny("OVERRIDE_TOKEN_MISMATCH", "Override approval token does not match outlet or operation.");
        }

        if (utcNow < t.IssuedAtUtc || utcNow > t.ExpiresAtUtc || (t.ExpiresAtUtc - t.IssuedAtUtc) > TimeSpan.FromSeconds(60))
        {
            return AuthorizationDecision.Deny("OVERRIDE_TOKEN_EXPIRED", "Override approval token expired (max 60s lifetime).");
        }

        return AuthorizationDecision.Allow();
    }

    public static int GetDefaultMaxDiscountBps(StaffRole role) => role switch
    {
        StaffRole.Owner => 10_000,
        StaffRole.Manager => 2_500,
        StaffRole.Cashier => 500,
        _ => 0
    };

    public static long GetDefaultMaxRefundMinor(StaffRole role) => role switch
    {
        StaffRole.Owner => -1,
        StaffRole.Manager => 200_000,
        _ => 0
    };

    public static AuthorizationDecision EvaluateDiscountCap(
        AuthorizationSubject subject,
        Guid targetOutletId,
        int requestedDiscountBps,
        DateTimeOffset utcNow)
    {
        if (requestedDiscountBps < 0 || requestedDiscountBps > 10_000)
            return AuthorizationDecision.Deny("INVALID_DISCOUNT_BPS", "Discount basis points must be between 0 and 10000.");

        var baseCheck = Evaluate(subject, targetOutletId, Permissions.OrderSettleInvoice, utcNow);
        if (!baseCheck.Allowed) return baseCheck;

        var cap = subject.MaxDiscountBps ?? GetDefaultMaxDiscountBps(subject.Role!.Value);
        if (requestedDiscountBps <= cap)
        {
            return AuthorizationDecision.Allow();
        }

        if (subject.OverrideTicket is not null)
        {
            return ValidateOverrideTicket(subject, targetOutletId, Permissions.OrderApplyHighDiscount, utcNow);
        }

        return AuthorizationDecision.Deny(
            "DISCOUNT_CAP_EXCEEDED",
            $"Requested discount {requestedDiscountBps / 100.0:0.##}% exceeds role cap {cap / 100.0:0.##}%. Manager override required.");
    }

    public static AuthorizationDecision EvaluateRefundCap(
        AuthorizationSubject subject,
        Guid targetOutletId,
        long requestedRefundMinor,
        DateTimeOffset utcNow)
    {
        if (requestedRefundMinor < 0)
            return AuthorizationDecision.Deny("INVALID_REFUND_AMOUNT", "Refund amount cannot be negative.");

        var baseCheck = Evaluate(subject, targetOutletId, Permissions.OrderRefundCreditNote, utcNow);
        if (!baseCheck.Allowed) return baseCheck;

        var cap = subject.MaxRefundMinor ?? GetDefaultMaxRefundMinor(subject.Role!.Value);
        if (cap < 0 || requestedRefundMinor <= cap)
        {
            return AuthorizationDecision.Allow();
        }

        if (subject.OverrideTicket is not null)
        {
            return ValidateOverrideTicket(subject, targetOutletId, Permissions.OrderRefundCreditNote, utcNow);
        }

        return AuthorizationDecision.Deny(
            "REFUND_CAP_EXCEEDED",
            $"Requested refund {requestedRefundMinor} minor units exceeds role cap {cap}. Owner/Manager override required.");
    }
}
