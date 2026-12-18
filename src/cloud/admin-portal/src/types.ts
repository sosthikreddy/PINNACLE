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

export type ThemeMode = "light" | "dark";

export interface PosProfileDefinition {
  id: string;
  displayName: string;
  description: string;
  recommendedModules: string[];
}

export interface StoreProfileConfigSpec {
  businessProfile: string;
  deploymentMode: string;
  billingFlow: string;
  kotTrigger: string;
  uiLayout: string;
  receiptPolicy: string;
  tokenDisplayEnabled: boolean;
  weighingScaleEnabled: boolean;
  barcodeScanEnabled: boolean;
  preordersEnabled: boolean;
  multiBrandEnabled: boolean;
  openTabsEnabled: boolean;
  liquorMlInventoryEnabled: boolean;
  vendorSplitEnabled: boolean;
  mealSubscriptionsEnabled: boolean;
  configVersion: number;
}

export interface BusinessProfilePresetDefinition {
  id: string;
  displayName: string;
  description: string;
  legacyPosProfile: string;
  defaults: StoreProfileConfigSpec;
  recommendedModules: string[];
}

export interface PlatformSettingsSpec {
  approvalMode: "MANUAL" | "AUTO";
  autoApprovePaid: boolean;
  autoApproveTrial: boolean;
  defaultTrialDays: number;
  sessionTimeoutMinutes: number;
  adminIpAllowlist: string[];
  updatedAtUtc?: string;
}

export interface AdminLicenseRequestItem {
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
  createdAtUtc: string;
  brandName: string;
  jurisdictionPackId: string;
  outletName: string;
  ownerFullName: string;
  ownerEmail: string;
  ownerPhone: string;
}

export interface SoftwareReleaseCatalogItem {
  artifactId: string;
  platform: string;
  displayName: string;
  description: string;
  version: string;
  fileName: string;
  downloadPath: string;
  sha256Hex?: string | null;
  isActive: boolean;
  updatedAtUtc?: string;
}

export interface TenantMetadata {
  tenantId: string;
  primaryOutletId: string;
  legalName: string;
  brandName: string;
  countryCode: string;
  stateOrRegion: string;
  jurisdictionPackId: string;
  dataBoundaryMode: string;
  outletCount: number;
  createdAtUtc: string;
  licenseStatus?: string;
  revocationReason?: string | null;
  posProfile?: string;
  businessProfile?: string;
  configVersion?: number;
  enabledModules?: string[];
  validUntilUtc?: string | null;
  ownerUsername?: string | null;
}

export interface TenantUsageDay {
  tenantId: string;
  day: string;
  heartbeats: number;
  activeOutlets: number;
}

export interface TenantUsageOutlet {
  tenantId: string;
  outletId: string;
  appVersion: string;
  lastSeenUtc: string;
}

export interface TenantUsageReport {
  windowDays: number;
  daily: TenantUsageDay[];
  outlets: TenantUsageOutlet[];
}

export interface BootstrapCreatedResponse {
  adminId: string;
  username: string;
  displayName: string;
  totpSecretBase32: string;
  otpauthUri: string;
  currentTotpCode: string;
}
