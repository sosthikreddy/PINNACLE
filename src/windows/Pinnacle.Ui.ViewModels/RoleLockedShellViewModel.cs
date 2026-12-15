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
using Pinnacle.Domain.Security;

namespace Pinnacle.Ui.ViewModels;

public interface IWinStepUpAuthenticator
{
    Task<bool> VerifyStepUpAsync(string promptTitle, CancellationToken ct = default);
}

public abstract class RoleLockedShellViewModel
{
    public abstract string ApplicationName { get; }
    public abstract IReadOnlySet<StaffRole> PermittedLoginRoles { get; }
    public AuthorizationSubject? ActiveSession { get; private set; }
    public Guid ActiveOutletId { get; private set; }
    public bool IsAuthenticated => ActiveSession is not null;

    public AuthorizationDecision SignIn(AuthorizationSubject subject, Guid outletId)
    {
        if (!string.Equals(subject.TokenAudience, RbacPolicyEngine.StaffAudience, StringComparison.Ordinal))
        {
            return AuthorizationDecision.Deny("NON_STAFF_AUDIENCE_BLOCKED", "Customer tokens cannot open Windows staff applications.");
        }

        if (subject.Role is null || !PermittedLoginRoles.Contains(subject.Role.Value))
        {
            return AuthorizationDecision.Deny("APP_ROLE_LOCKED", $"{ApplicationName} rejects role '{subject.Role}'.");
        }

        if (!subject.AssignedOutletIds.Contains(outletId))
        {
            return AuthorizationDecision.Deny("OUTLET_UNASSIGNED", "Staff account is not assigned to this outlet.");
        }

        ActiveSession = subject;
        ActiveOutletId = outletId;
        return AuthorizationDecision.Allow();
    }

    protected AuthorizationDecision CheckPermission(string permission, DateTimeOffset nowUtc)
    {
        if (ActiveSession is null)
        {
            return AuthorizationDecision.Deny("UNAUTHENTICATED", "Sign in required.");
        }

        return RbacPolicyEngine.Evaluate(ActiveSession, ActiveOutletId, permission, nowUtc);
    }
}

public sealed class OwnerStudioViewModel : RoleLockedShellViewModel
{
    public override string ApplicationName => "PINNACLE Owner Studio";
    public override IReadOnlySet<StaffRole> PermittedLoginRoles { get; } = new HashSet<StaffRole> { StaffRole.Owner };

    public bool CanConfigureDataBoundaryConsent(DateTimeOffset nowUtc) =>
        CheckPermission(Permissions.SyncConsentManage, nowUtc).Allowed;

    public bool CanRevokeDevice(DateTimeOffset nowUtc) =>
        CheckPermission(Permissions.DeviceRevoke, nowUtc).Allowed;

    public bool CanCreateSupportGrant(DateTimeOffset nowUtc) =>
        CheckPermission(Permissions.SupportGrantManage, nowUtc).Allowed;
}

public sealed class ManagerDeskViewModel : RoleLockedShellViewModel
{
    public override string ApplicationName => "PINNACLE Manager Desk";
    public override IReadOnlySet<StaffRole> PermittedLoginRoles { get; } = new HashSet<StaffRole> { StaffRole.Owner, StaffRole.Manager };

    public bool CanDisplayAttendanceQr(DateTimeOffset nowUtc) =>
        CheckPermission(Permissions.AttendanceQrGenerate, nowUtc).Allowed;

    public bool CanDelegateAttendanceQrToBiller(DateTimeOffset nowUtc) =>
        CheckPermission(Permissions.AttendanceQrDelegateGrant, nowUtc).Allowed;

    public bool CanIssueOverrideToken(DateTimeOffset nowUtc) =>
        CheckPermission(Permissions.ApprovalIssueOverride, nowUtc).Allowed;
}

public sealed class PosTerminalViewModel : RoleLockedShellViewModel
{
    private readonly ETagFoodPhotoCache _photoCache;

    public PosTerminalViewModel(ETagFoodPhotoCache photoCache) => _photoCache = photoCache;

    public override string ApplicationName => "PINNACLE Cashier POS Terminal";
    public override IReadOnlySet<StaffRole> PermittedLoginRoles { get; } =
        new HashSet<StaffRole> { StaffRole.Owner, StaffRole.Manager, StaffRole.Cashier };

    public bool HasAdminAccess => false; // Cashier POS Terminal strictly omits Admin screens

    public bool CanDisplayDelegatedAttendanceQr(DateTimeOffset nowUtc) =>
        CheckPermission(Permissions.AttendanceQrGenerateDelegated, nowUtc).Allowed;

    public bool CanSettleBill(DateTimeOffset nowUtc) =>
        CheckPermission(Permissions.OrderSettleInvoice, nowUtc).Allowed;

    public Task<CachedFoodPhotoFetchResult> LoadTouchTileThumbnailAsync(Guid mediaId, CancellationToken ct = default) =>
        _photoCache.GetOrRefreshAsync(mediaId, "thumb_128", ct);
}

/// <summary>
/// Strictly strips pricing, billing, and customer PII from KDS ticket cards.
/// </summary>
public sealed record KdsTicketCard(
    Guid KotId,
    string OrderNumber,
    string TableLabel,
    string StationId,
    IReadOnlyList<(string KitchenItemName, int Quantity, IReadOnlyList<string> Modifiers)> Lines,
    TimeSpan Elapsed,
    TimeSpan SlaTarget,
    bool IsRush)
{
    public AccessibleStatusBadge SlaBadge => AccessibleSlaFormatter.FormatPrepSla(Elapsed, SlaTarget);
}

public sealed class WindowsKdsViewModel : RoleLockedShellViewModel
{
    public override string ApplicationName => "PINNACLE Windows KDS";
    public override IReadOnlySet<StaffRole> PermittedLoginRoles { get; } =
        new HashSet<StaffRole> { StaffRole.Owner, StaffRole.Manager, StaffRole.KitchenStaff };

    public bool HasPricingOrCustomerPii => false;

    public bool CanBumpOrRecallTicket(DateTimeOffset nowUtc) =>
        CheckPermission(Permissions.KitchenTicketBumpRecall, nowUtc).Allowed;

    public bool CanToggle86Availability(DateTimeOffset nowUtc) =>
        CheckPermission(Permissions.CatalogToggle86, nowUtc).Allowed;
}
