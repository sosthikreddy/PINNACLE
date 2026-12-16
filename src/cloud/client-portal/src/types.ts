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

export interface PosVariantPlan {
  id: string;
  displayName: string;
  description: string;
  recommendedModules: string[];
  monthlyPriceInr: number;
  monthlyPriceUsd: number;
}

export interface AddOnModuleOption {
  id: string;
  label: string;
  required: boolean;
}

export interface PublicPlansCatalog {
  defaultTrialDays: number;
  supportedGateways: string[];
  posVariants: PosVariantPlan[];
  addOnModules: AddOnModuleOption[];
}

export interface ClientAuthSession {
  accessToken: string;
  role: string;
  accountId: string;
  tenantId: string;
  primaryOutletId: string;
  fullName: string;
  email: string;
  phone: string;
  restaurantBrandName: string;
  jurisdictionPackId: string;
  licenseStatus?: string;
}

export interface LicenseRequestRecord {
  requestId: string;
  tenantId: string;
  outletId: string;
  posProfile: string;
  requestedModules: string[];
  terminalCounts: Record<string, number>;
  requirementsNotes?: string | null;
  planType: string;
  billingCycle: string;
  paymentGateway?: string | null;
  paymentReference?: string | null;
  paymentAmountMinor: number;
  paymentStatus: string;
  refundStatus: string;
  status: string;
  licenseKey?: string | null;
  rejectionReason?: string | null;
  reviewNotes?: string | null;
  trialDays: number;
  approvedAtUtc?: string | null;
  activatedAtUtc?: string | null;
  expiresAtUtc?: string | null;
  boundDeviceName?: string | null;
  brandName: string;
  jurisdictionPackId: string;
  outletName: string;
}

export interface DownloadArtifactItem {
  artifactId: string;
  platform: string;
  displayName: string;
  description: string;
  version: string;
  fileName: string;
  sha256Hex?: string | null;
  signedDownloadUrl: string;
}

export interface SoftwareDownloadsPayload {
  unlocked: boolean;
  requestId?: string;
  status: string;
  licenseKey?: string | null;
  posProfile?: string | null;
  planType?: string;
  trialDays?: number;
  approvedAtUtc?: string | null;
  activatedAtUtc?: string | null;
  expiresAtUtc?: string | null;
  rejectionReason?: string | null;
  message?: string;
  artifacts: DownloadArtifactItem[];
}

export interface OwnerCloudDashboardPayload {
  tenant: {
    tenantId: string;
    brandName: string;
    legalName: string;
    jurisdictionPackId: string;
    licenseStatus: string;
    revocationReason?: string | null;
  };
  totals: {
    outletCount: number;
    totalOrdersToday: number;
    totalGrossSalesMinorToday: number;
    totalTaxMinorToday: number;
  };
  outlets: Array<{
    outletId: string;
    outletCode: string;
    displayName: string;
    posProfile: string;
    status: string;
    menuItemCount: number;
    activeTablesCount: number;
    pendingOutboxCount: number;
    todayOrdersCount: number;
    todayGrossSalesMinor: number;
    todayTaxMinor: number;
    lastSyncUtc?: string | null;
    enabledModules: string[];
  }>;
  recentSyncedOrders: Array<{
    syncRecordId: string;
    outletName: string;
    localOrderRef: string;
    channel: string;
    orderTotalMinor: number;
    taxMinor: number;
    itemCount: number;
    status: string;
    occurredAtUtc: string;
  }>;
}

export interface OwnerCloudPulsePayload {
  metrics: Array<{
    outletId: string;
    outletName: string;
    cashVarianceMinor: number;
    voidCountToday: number;
    refundCountToday: number;
    unacknowledgedMarginAlerts: number;
    overloadedKitchenStations: number;
  }>;
  approvals: Array<{
    approvalId: string;
    outletId: string;
    outletName: string;
    requestType: string;
    requestedByName: string;
    requestedAmountMinor: number;
    reason: string;
    status: string;
    signedOverrideToken?: string | null;
  }>;
}

export function formatMoney(minor: number, pack = "IN-GST-DPDP"): string {
  const major = (minor / 100).toFixed(2);
  if (pack.startsWith("US")) return `$${major}`;
  if (pack.startsWith("EU")) return `EUR ${major}`;
  if (pack.startsWith("GCC")) return `SAR ${major}`;
  return `INR ${major}`;
}
