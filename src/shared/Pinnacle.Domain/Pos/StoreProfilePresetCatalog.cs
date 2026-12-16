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

namespace Pinnacle.Domain.Pos;

public static class BusinessProfiles
{
    public const string FullDining = "FULL_DINING";
    public const string Cafe = "CAFE";
    public const string Bakery = "BAKERY";
    public const string Qsr = "QSR";
    public const string TeaShop = "TEA_SHOP";
    public const string CloudKitchen = "CLOUD_KITCHEN";
    public const string BarLounge = "BAR_LOUNGE";
    public const string FoodCourt = "FOOD_COURT";
    public const string DessertBar = "DESSERT_BAR";
    public const string CateringMess = "CATERING_MESS";
    public const string MicroAndroid = "MICRO_ANDROID";

    public static readonly HashSet<string> All = new(StringComparer.Ordinal)
    {
        FullDining, Cafe, Bakery, Qsr, TeaShop, CloudKitchen,
        BarLounge, FoodCourt, DessertBar, CateringMess, MicroAndroid
    };
}

public static class DeploymentModes
{
    public const string StoreHubLan = "STORE_HUB_LAN";
    public const string StandaloneMobile = "STANDALONE_MOBILE";

    public static readonly HashSet<string> All = new(StringComparer.Ordinal) { StoreHubLan, StandaloneMobile };
}

public static class BillingFlows
{
    public const string PayLater = "PAY_LATER";
    public const string PayFirst = "PAY_FIRST";
    public const string Hybrid = "HYBRID";

    public static readonly HashSet<string> All = new(StringComparer.Ordinal) { PayLater, PayFirst, Hybrid };
}

public static class KotTriggers
{
    public const string WaiterConfirm = "WAITER_CONFIRM";
    public const string AutoOnPaid = "AUTO_ON_PAID";
    public const string AutoOnOrder = "AUTO_ON_ORDER";
    public const string None = "NONE";

    public static readonly HashSet<string> All = new(StringComparer.Ordinal) { WaiterConfirm, AutoOnPaid, AutoOnOrder, None };
}

public static class StoreUiLayouts
{
    public const string TableFloor = "TABLE_FLOOR";
    public const string CounterToken = "COUNTER_TOKEN";
    public const string ExpressOneTap = "EXPRESS_ONE_TAP";
    public const string DispatchOnly = "DISPATCH_ONLY";

    public static readonly HashSet<string> All = new(StringComparer.Ordinal) { TableFloor, CounterToken, ExpressOneTap, DispatchOnly };
}

public static class ReceiptPolicies
{
    public const string AlwaysPrint = "ALWAYS_PRINT";
    public const string OnDemand = "ON_DEMAND";
    public const string WhatsAppDigitalOnly = "WHATSAPP_DIGITAL_ONLY";

    public static readonly HashSet<string> All = new(StringComparer.Ordinal) { AlwaysPrint, OnDemand, WhatsAppDigitalOnly };
}

public sealed record StoreProfileConfigSpec(
    string BusinessProfile,
    string DeploymentMode,
    string BillingFlow,
    string KotTrigger,
    string UiLayout,
    string ReceiptPolicy,
    bool TokenDisplayEnabled,
    bool WeighingScaleEnabled,
    bool BarcodeScanEnabled,
    bool PreordersEnabled,
    bool MultiBrandEnabled,
    bool OpenTabsEnabled,
    bool LiquorMlInventoryEnabled,
    bool VendorSplitEnabled,
    bool MealSubscriptionsEnabled,
    int ConfigVersion = 1);

public sealed record BusinessProfilePresetDefinition(
    string Id,
    string DisplayName,
    string Description,
    string LegacyPosProfile,
    StoreProfileConfigSpec Defaults,
    IReadOnlyList<string> RecommendedModules);

/// <summary>
/// Canonical preset registry mapping all 11 multi-vertical POS business profiles to exact Layer B defaults.
/// </summary>
public static class StoreProfilePresetCatalog
{
    public static readonly StoreProfileConfigSpec DefaultFullDining = new(
        BusinessProfile: BusinessProfiles.FullDining,
        DeploymentMode: DeploymentModes.StoreHubLan,
        BillingFlow: BillingFlows.PayLater,
        KotTrigger: KotTriggers.WaiterConfirm,
        UiLayout: StoreUiLayouts.TableFloor,
        ReceiptPolicy: ReceiptPolicies.AlwaysPrint,
        TokenDisplayEnabled: false,
        WeighingScaleEnabled: false,
        BarcodeScanEnabled: false,
        PreordersEnabled: false,
        MultiBrandEnabled: false,
        OpenTabsEnabled: false,
        LiquorMlInventoryEnabled: false,
        VendorSplitEnabled: false,
        MealSubscriptionsEnabled: false,
        ConfigVersion: 1);

    public static readonly IReadOnlyList<BusinessProfilePresetDefinition> All =
    [
        new(
            BusinessProfiles.FullDining,
            "Full Service Dining",
            "Tables, floor plan, QR-to-Captain, courses, multi-station KOT, and Khata ledger.",
            "FULL_DINE_IN_TABLE",
            DefaultFullDining,
            [
                PlatformModuleFlags.PosCore, PlatformModuleFlags.Kds, PlatformModuleFlags.MenuMedia,
                PlatformModuleFlags.QrOrdering, PlatformModuleFlags.EBill, PlatformModuleFlags.Khata,
                PlatformModuleFlags.StaffAttendance, PlatformModuleFlags.PaymentsDynamicQrEdc,
                PlatformModuleFlags.PettyCashVouchers, PlatformModuleFlags.LanMultiTerminalFailover,
                PlatformModuleFlags.StaffPinNfcSwitch, PlatformModuleFlags.MenuPricingDepth,
                PlatformModuleFlags.GstAccountingExports, PlatformModuleFlags.OwnerRemoteApprovals,
                PlatformModuleFlags.KdsExpoThrottling, PlatformModuleFlags.QrPayAtTable,
                PlatformModuleFlags.WaitlistDepositReservations
            ]),
        new(
            BusinessProfiles.Cafe,
            "Cafe & Coffee House",
            "Fast drink modifiers, combos, loyalty, prepaid packs, and live token display.",
            "CAFE_BAKERY_SCALE",
            new(
                BusinessProfiles.Cafe, DeploymentModes.StoreHubLan, BillingFlows.Hybrid,
                KotTriggers.AutoOnPaid, StoreUiLayouts.CounterToken, ReceiptPolicies.AlwaysPrint,
                TokenDisplayEnabled: true, WeighingScaleEnabled: false, BarcodeScanEnabled: false,
                PreordersEnabled: false, MultiBrandEnabled: false, OpenTabsEnabled: false,
                LiquorMlInventoryEnabled: false, VendorSplitEnabled: false, MealSubscriptionsEnabled: true),
            [
                PlatformModuleFlags.PosCore, PlatformModuleFlags.Kds, PlatformModuleFlags.MenuMedia,
                PlatformModuleFlags.LoyaltyCrm, PlatformModuleFlags.EBill, PlatformModuleFlags.GiftCardsMealPacks,
                PlatformModuleFlags.MenuPricingDepth, PlatformModuleFlags.PaymentsDynamicQrEdc,
                PlatformModuleFlags.PettyCashVouchers, PlatformModuleFlags.GstAccountingExports
            ]),
        new(
            BusinessProfiles.Bakery,
            "Bakery & Confectionery",
            "Weighing scale pricing, barcode scan, custom cake pre-orders with deposits, prep batches & expiry labels.",
            "CAFE_BAKERY_SCALE",
            new(
                BusinessProfiles.Bakery, DeploymentModes.StoreHubLan, BillingFlows.PayFirst,
                KotTriggers.None, StoreUiLayouts.CounterToken, ReceiptPolicies.AlwaysPrint,
                TokenDisplayEnabled: true, WeighingScaleEnabled: true, BarcodeScanEnabled: true,
                PreordersEnabled: true, MultiBrandEnabled: false, OpenTabsEnabled: false,
                LiquorMlInventoryEnabled: false, VendorSplitEnabled: false, MealSubscriptionsEnabled: false),
            [
                PlatformModuleFlags.PosCore, PlatformModuleFlags.MenuMedia, PlatformModuleFlags.InventoryBom,
                PlatformModuleFlags.PrepSubRecipes, PlatformModuleFlags.MenuPricingDepth, PlatformModuleFlags.EBill,
                PlatformModuleFlags.PaymentsDynamicQrEdc, PlatformModuleFlags.PettyCashVouchers,
                PlatformModuleFlags.GstAccountingExports, PlatformModuleFlags.LoyaltyCrm
            ]),
        new(
            BusinessProfiles.Qsr,
            "Quick Service Restaurant (QSR)",
            "Meal combos, upsells, customer token screen, pay-first atomic KOT & delivery aggregators.",
            "QUICK_SERVICE_COUNTER",
            new(
                BusinessProfiles.Qsr, DeploymentModes.StoreHubLan, BillingFlows.PayFirst,
                KotTriggers.AutoOnPaid, StoreUiLayouts.CounterToken, ReceiptPolicies.AlwaysPrint,
                TokenDisplayEnabled: true, WeighingScaleEnabled: false, BarcodeScanEnabled: false,
                PreordersEnabled: false, MultiBrandEnabled: false, OpenTabsEnabled: false,
                LiquorMlInventoryEnabled: false, VendorSplitEnabled: false, MealSubscriptionsEnabled: false),
            [
                PlatformModuleFlags.PosCore, PlatformModuleFlags.Kds, PlatformModuleFlags.MenuMedia,
                PlatformModuleFlags.InventoryBom, PlatformModuleFlags.MenuPricingDepth,
                PlatformModuleFlags.AggregatorGateway, PlatformModuleFlags.EBill,
                PlatformModuleFlags.PaymentsDynamicQrEdc, PlatformModuleFlags.PettyCashVouchers,
                PlatformModuleFlags.LanMultiTerminalFailover, PlatformModuleFlags.GstAccountingExports
            ]),
        new(
            BusinessProfiles.TeaShop,
            "Tea Shop & Fast Counter",
            "Large 1-tap express tiles, instant cash/UPI settle, on-demand receipts & simple daily stock.",
            "QUICK_SERVICE_COUNTER",
            new(
                BusinessProfiles.TeaShop, DeploymentModes.StoreHubLan, BillingFlows.PayFirst,
                KotTriggers.None, StoreUiLayouts.ExpressOneTap, ReceiptPolicies.OnDemand,
                TokenDisplayEnabled: false, WeighingScaleEnabled: false, BarcodeScanEnabled: false,
                PreordersEnabled: false, MultiBrandEnabled: false, OpenTabsEnabled: false,
                LiquorMlInventoryEnabled: false, VendorSplitEnabled: false, MealSubscriptionsEnabled: false),
            [
                PlatformModuleFlags.PosCore, PlatformModuleFlags.MenuMedia, PlatformModuleFlags.InventoryBom,
                PlatformModuleFlags.PaymentsDynamicQrEdc, PlatformModuleFlags.PettyCashVouchers,
                PlatformModuleFlags.EBill, PlatformModuleFlags.GstAccountingExports
            ]),
        new(
            BusinessProfiles.CloudKitchen,
            "Cloud Kitchen (Multi-Brand)",
            "Multi-brand virtual menus sharing one kitchen stock/station pool, aggregator queue & rider OTP.",
            "CLOUD_KITCHEN_AGGREGATOR",
            new(
                BusinessProfiles.CloudKitchen, DeploymentModes.StoreHubLan, BillingFlows.PayFirst,
                KotTriggers.AutoOnOrder, StoreUiLayouts.DispatchOnly, ReceiptPolicies.OnDemand,
                TokenDisplayEnabled: false, WeighingScaleEnabled: false, BarcodeScanEnabled: false,
                PreordersEnabled: false, MultiBrandEnabled: true, OpenTabsEnabled: false,
                LiquorMlInventoryEnabled: false, VendorSplitEnabled: false, MealSubscriptionsEnabled: false),
            [
                PlatformModuleFlags.PosCore, PlatformModuleFlags.Kds, PlatformModuleFlags.MenuMedia,
                PlatformModuleFlags.AggregatorGateway, PlatformModuleFlags.InventoryBom,
                PlatformModuleFlags.VendorsPoGrn, PlatformModuleFlags.PrepSubRecipes,
                PlatformModuleFlags.KdsExpoThrottling, PlatformModuleFlags.DirectOrderingLogistics,
                PlatformModuleFlags.GstAccountingExports
            ]),
        new(
            BusinessProfiles.BarLounge,
            "Bar, Pub & Lounge",
            "Open bar tabs, ml/peg-to-bottle liquor stock, happy hour pricing & dual Food/Liquor tax.",
            "FULL_DINE_IN_TABLE",
            new(
                BusinessProfiles.BarLounge, DeploymentModes.StoreHubLan, BillingFlows.PayLater,
                KotTriggers.WaiterConfirm, StoreUiLayouts.TableFloor, ReceiptPolicies.AlwaysPrint,
                TokenDisplayEnabled: false, WeighingScaleEnabled: false, BarcodeScanEnabled: false,
                PreordersEnabled: false, MultiBrandEnabled: false, OpenTabsEnabled: true,
                LiquorMlInventoryEnabled: true, VendorSplitEnabled: false, MealSubscriptionsEnabled: false),
            [
                PlatformModuleFlags.PosCore, PlatformModuleFlags.Kds, PlatformModuleFlags.MenuMedia,
                PlatformModuleFlags.InventoryBom, PlatformModuleFlags.MenuPricingDepth,
                PlatformModuleFlags.PaymentsDynamicQrEdc, PlatformModuleFlags.PettyCashVouchers,
                PlatformModuleFlags.OwnerRemoteApprovals, PlatformModuleFlags.GstAccountingExports
            ]),
        new(
            BusinessProfiles.FoodCourt,
            "Food Court Multi-Stall",
            "Central counter billing splitting KOTs per vendor stall, shared wallet & vendor settlement ledger.",
            "QUICK_SERVICE_COUNTER",
            new(
                BusinessProfiles.FoodCourt, DeploymentModes.StoreHubLan, BillingFlows.PayFirst,
                KotTriggers.AutoOnPaid, StoreUiLayouts.CounterToken, ReceiptPolicies.AlwaysPrint,
                TokenDisplayEnabled: true, WeighingScaleEnabled: false, BarcodeScanEnabled: false,
                PreordersEnabled: false, MultiBrandEnabled: false, OpenTabsEnabled: false,
                LiquorMlInventoryEnabled: false, VendorSplitEnabled: true, MealSubscriptionsEnabled: false),
            [
                PlatformModuleFlags.PosCore, PlatformModuleFlags.Kds, PlatformModuleFlags.MenuMedia,
                PlatformModuleFlags.EBill, PlatformModuleFlags.PaymentsDynamicQrEdc,
                PlatformModuleFlags.PettyCashVouchers, PlatformModuleFlags.GiftCardsMealPacks,
                PlatformModuleFlags.GstAccountingExports
            ]),
        new(
            BusinessProfiles.DessertBar,
            "Ice Cream & Dessert Bar",
            "Scoop/topping builder, tare-weight scale pricing, token queue & fast flavor 86.",
            "CAFE_BAKERY_SCALE",
            new(
                BusinessProfiles.DessertBar, DeploymentModes.StoreHubLan, BillingFlows.PayFirst,
                KotTriggers.AutoOnPaid, StoreUiLayouts.CounterToken, ReceiptPolicies.AlwaysPrint,
                TokenDisplayEnabled: true, WeighingScaleEnabled: true, BarcodeScanEnabled: false,
                PreordersEnabled: false, MultiBrandEnabled: false, OpenTabsEnabled: false,
                LiquorMlInventoryEnabled: false, VendorSplitEnabled: false, MealSubscriptionsEnabled: false),
            [
                PlatformModuleFlags.PosCore, PlatformModuleFlags.Kds, PlatformModuleFlags.MenuMedia,
                PlatformModuleFlags.MenuPricingDepth, PlatformModuleFlags.InventoryBom,
                PlatformModuleFlags.PaymentsDynamicQrEdc, PlatformModuleFlags.EBill
            ]),
        new(
            BusinessProfiles.CateringMess,
            "Catering & Mess Subscriptions",
            "Bulk event quotes, advance/milestone deposits & daily/monthly prepaid meal plans.",
            "ENTERPRISE_FRANCHISE",
            new(
                BusinessProfiles.CateringMess, DeploymentModes.StoreHubLan, BillingFlows.Hybrid,
                KotTriggers.AutoOnOrder, StoreUiLayouts.CounterToken, ReceiptPolicies.AlwaysPrint,
                TokenDisplayEnabled: true, WeighingScaleEnabled: false, BarcodeScanEnabled: false,
                PreordersEnabled: true, MultiBrandEnabled: false, OpenTabsEnabled: false,
                LiquorMlInventoryEnabled: false, VendorSplitEnabled: false, MealSubscriptionsEnabled: true),
            [
                PlatformModuleFlags.PosCore, PlatformModuleFlags.Kds, PlatformModuleFlags.MenuMedia,
                PlatformModuleFlags.InventoryBom, PlatformModuleFlags.PrepSubRecipes,
                PlatformModuleFlags.GiftCardsMealPacks, PlatformModuleFlags.Khata,
                PlatformModuleFlags.EBill, PlatformModuleFlags.GstAccountingExports
            ]),
        new(
            BusinessProfiles.MicroAndroid,
            "Single-Phone Standalone Android POS",
            "Offline SQLite/Room engine on 1 Android phone, 1-tap grid, Bluetooth 58mm/80mm print, UPI QR & Khata.",
            "QUICK_SERVICE_COUNTER",
            new(
                BusinessProfiles.MicroAndroid, DeploymentModes.StandaloneMobile, BillingFlows.PayFirst,
                KotTriggers.None, StoreUiLayouts.ExpressOneTap, ReceiptPolicies.OnDemand,
                TokenDisplayEnabled: false, WeighingScaleEnabled: false, BarcodeScanEnabled: false,
                PreordersEnabled: false, MultiBrandEnabled: false, OpenTabsEnabled: false,
                LiquorMlInventoryEnabled: false, VendorSplitEnabled: false, MealSubscriptionsEnabled: false),
            [
                PlatformModuleFlags.PosCore, PlatformModuleFlags.MenuMedia, PlatformModuleFlags.Khata,
                PlatformModuleFlags.EBill, PlatformModuleFlags.PaymentsDynamicQrEdc,
                PlatformModuleFlags.PettyCashVouchers
            ])
    ];

    private static readonly Dictionary<string, BusinessProfilePresetDefinition> ById =
        All.ToDictionary(p => p.Id, StringComparer.OrdinalIgnoreCase);

    public static BusinessProfilePresetDefinition GetPresetOrDefault(string? businessProfile)
    {
        if (!string.IsNullOrWhiteSpace(businessProfile) && ById.TryGetValue(businessProfile.Trim(), out var found))
        {
            return found;
        }
        return ById[BusinessProfiles.FullDining];
    }

    public static string FromLegacyPosProfile(string? legacyPosProfile) =>
        (legacyPosProfile?.Trim().ToUpperInvariant()) switch
        {
            "QUICK_SERVICE_COUNTER" => BusinessProfiles.Qsr,
            "CAFE_BAKERY_SCALE" => BusinessProfiles.Cafe,
            "CLOUD_KITCHEN_AGGREGATOR" => BusinessProfiles.CloudKitchen,
            _ => BusinessProfiles.FullDining
        };

    public static StoreProfileConfigSpec NormalizeAndValidate(StoreProfileConfigSpec spec)
    {
        var bp = spec.BusinessProfile.Trim().ToUpperInvariant();
        var dm = spec.DeploymentMode.Trim().ToUpperInvariant();
        var bf = spec.BillingFlow.Trim().ToUpperInvariant();
        var kt = spec.KotTrigger.Trim().ToUpperInvariant();
        var ul = spec.UiLayout.Trim().ToUpperInvariant();
        var rp = spec.ReceiptPolicy.Trim().ToUpperInvariant();

        if (!BusinessProfiles.All.Contains(bp)) throw new ArgumentException($"Invalid business_profile: '{spec.BusinessProfile}'.", nameof(spec));
        if (!DeploymentModes.All.Contains(dm)) throw new ArgumentException($"Invalid deployment_mode: '{spec.DeploymentMode}'.", nameof(spec));
        if (!BillingFlows.All.Contains(bf)) throw new ArgumentException($"Invalid billing_flow: '{spec.BillingFlow}'.", nameof(spec));
        if (!KotTriggers.All.Contains(kt)) throw new ArgumentException($"Invalid kot_trigger: '{spec.KotTrigger}'.", nameof(spec));
        if (!StoreUiLayouts.All.Contains(ul)) throw new ArgumentException($"Invalid ui_layout: '{spec.UiLayout}'.", nameof(spec));
        if (!ReceiptPolicies.All.Contains(rp)) throw new ArgumentException($"Invalid receipt_policy: '{spec.ReceiptPolicy}'.", nameof(spec));
        if (spec.ConfigVersion < 1) throw new ArgumentOutOfRangeException(nameof(spec), "config_version must be >= 1.");

        return spec with
        {
            BusinessProfile = bp,
            DeploymentMode = dm,
            BillingFlow = bf,
            KotTrigger = kt,
            UiLayout = ul,
            ReceiptPolicy = rp
        };
    }
}
