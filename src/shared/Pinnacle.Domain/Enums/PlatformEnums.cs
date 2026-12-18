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

namespace Pinnacle.Domain.Enums;

/// <summary>
/// Four-tier outlet data boundary model (Mode A strict local-only by default).
/// </summary>
public enum DataBoundaryMode
{
    ModeA_StrictLocalOnly = 0,
    ModeB_ZeroKnowledgeCloudDr = 1,
    ModeC_OptInAggregatedSync = 2,
    ModeD_OptInFullAndLoyaltySync = 3
}

/// <summary>
/// Staff roles enforced identically at Hub API middleware across Windows and Android.
/// </summary>
public enum StaffRole
{
    Owner = 1,
    Manager = 2,
    Cashier = 3,
    Captain = 4,
    KitchenStaff = 5,
    Employee = 6,
    InventoryStaff = 7
}

public static class StaffRoleExtensions
{
    public static bool TryParseRole(string? raw, out StaffRole role)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            role = default;
            return false;
        }

        var trimmed = raw.Trim();
        if (string.Equals(trimmed, "Waiter", StringComparison.OrdinalIgnoreCase))
        {
            role = StaffRole.Captain;
            return true;
        }

        if (string.Equals(trimmed, "Inventory", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, "Inventory_Staff", StringComparison.OrdinalIgnoreCase))
        {
            role = StaffRole.InventoryStaff;
            return true;
        }

        return Enum.TryParse(trimmed, ignoreCase: true, out role) && Enum.IsDefined(role);
    }
}

/// <summary>
/// Granular Ed25519 entitlement module flags.
/// </summary>
public static class PlatformModuleFlags
{
    public const string PosCore = "pos_core";
    public const string Kds = "kds";
    public const string MenuMedia = "menu_media";
    public const string InventoryBom = "inventory_bom";
    public const string Khata = "khata";
    public const string LoyaltyCrm = "loyalty_crm";
    public const string EBill = "ebill";
    public const string FeedbackGoogle = "feedback_google";
    public const string QrOrdering = "qr_ordering";
    public const string StaffAttendance = "staff_attendance";
    public const string AdvancedAnalytics = "advanced_analytics";
    public const string AggregatorGateway = "aggregator_gateway";
    public const string MultiOutletSync = "multi_outlet_sync";
    public const string Commissary = "commissary";
    public const string LocalAi = "local_ai";
    public const string PaymentsDynamicQrEdc = "payments_dynamic_qr_edc";
    public const string PettyCashVouchers = "petty_cash_vouchers";
    public const string LanMultiTerminalFailover = "lan_multi_terminal_failover";
    public const string StaffPinNfcSwitch = "staff_pin_nfc_switch";
    public const string MenuPricingDepth = "menu_pricing_depth";
    public const string VendorsPoGrn = "vendors_po_grn";
    public const string PrepSubRecipes = "prep_sub_recipes";
    public const string InterOutletTransfers = "inter_outlet_transfers";
    public const string GstAccountingExports = "gst_accounting_exports";
    public const string OwnerRemoteApprovals = "owner_remote_approvals";
    public const string KdsExpoThrottling = "kds_expo_throttling";
    public const string QrPayAtTable = "qr_pay_at_table";
    public const string WhatsappAutomation = "whatsapp_automation";
    public const string DirectOrderingLogistics = "direct_ordering_logistics";
    public const string WaitlistDepositReservations = "waitlist_deposit_reservations";
    public const string GiftCardsMealPacks = "gift_cards_meal_packs";
    public const string StaffTrainingSandbox = "staff_training_sandbox";

    public static readonly IReadOnlyList<string> All = new[]
    {
        PosCore, Kds, MenuMedia, InventoryBom, Khata, LoyaltyCrm, EBill,
        FeedbackGoogle, QrOrdering, StaffAttendance, AdvancedAnalytics,
        AggregatorGateway, MultiOutletSync, Commissary, LocalAi,
        PaymentsDynamicQrEdc, PettyCashVouchers, LanMultiTerminalFailover, StaffPinNfcSwitch,
        MenuPricingDepth, VendorsPoGrn, PrepSubRecipes, InterOutletTransfers, GstAccountingExports, OwnerRemoteApprovals,
        KdsExpoThrottling, QrPayAtTable, WhatsappAutomation, DirectOrderingLogistics, WaitlistDepositReservations, GiftCardsMealPacks, StaffTrainingSandbox
    };
}
