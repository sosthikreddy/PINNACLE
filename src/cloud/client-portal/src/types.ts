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

export type BillingCycle = "FREE_TRIAL" | "MONTHLY" | "ANNUAL";

export interface PosVariantCatalogItem {
  id: string;
  displayName: string;
  description: string;
  recommendedModules: string[];
  monthlyPriceInr: number;
  monthlyPriceUsd: number;
}

export interface AddOnModuleItem {
  id: string;
  label: string;
  required: boolean;
}

export interface PublicPlansCatalog {
  defaultTrialDays: number;
  supportedGateways: string[];
  posVariants: PosVariantCatalogItem[];
  addOnModules: AddOnModuleItem[];
}

export interface JurisdictionCatalogItem {
  packId: string;
  version: string;
  countryCode: string;
  displayName: string;
  currencyCode: string;
  privacyRegime: string;
  foodSafetyLabel: string;
}

export interface PaymentProviderCatalogItem {
  providerId: string;
  displayName: string;
  supportedJurisdictions: string[];
  supportedModes: string[];
  apiDocsUrl: string;
  driverType: string;
  requiresOnlineRelay: boolean;
  complianceNotes: string;
}

export interface AggregatorCatalogItem {
  aggregatorId: string;
  displayName: string;
  supportedJurisdictions: string[];
  apiDocsUrl: string;
  adapterType: string;
}

export interface BusinessProfilePreset {
  id: string;
  displayName: string;
  description: string;
  legacyPosProfile: string;
  recommendedModules: string[];
}

export interface ClientSession {
  accessToken: string;
  role: string;
  accountId?: string;
  tenantId: string;
  primaryOutletId: string;
  fullName: string;
  email: string;
  phone: string;
  restaurantBrandName: string;
  jurisdictionPackId: string;
  licenseStatus?: string;
}

export interface TerminalCounts {
  owner: number;
  manager: number;
  cashier: number;
  captain: number;
  kitchenStaff: number;
  employee: number;
}

export interface ClientLicenseRequestRecord {
  requestId: string;
  tenantId: string;
  outletId: string;
  outletName: string;
  posProfile: string;
  requestedModules: string[];
  terminalCounts: Record<string, number>;
  requirementsNotes: string;
  planType: string;
  billingCycle: string;
  paymentGateway?: string;
  paymentReference?: string;
  paymentStatus: string;
  paymentAmountMinor: number;
  trialDays: number;
  outletCountRequested: number;
  status: string;
  licenseKey?: string;
  rejectionReason?: string;
  createdAtUtc: string;
  submittedAtUtc?: string;
  approvedAtUtc?: string;
  activatedAtUtc?: string;
  expiresAtUtc?: string;
}

export interface ClientLicenseRequestEnvelope {
  exists: boolean;
  request?: ClientLicenseRequestRecord;
}

export interface SoftwareArtifact {
  artifactId: string;
  platform: string;
  displayName: string;
  description: string;
  version: string;
  fileName: string;
  sha256Hex: string;
  signedDownloadUrl: string;
}

export interface SoftwareDownloadsResponse {
  unlocked: boolean;
  requestId?: string;
  status: string;
  licenseKey?: string;
  posProfile?: string;
  planType?: string;
  trialDays?: number;
  approvedAtUtc?: string;
  activatedAtUtc?: string;
  expiresAtUtc?: string;
  rejectionReason?: string;
  message: string;
  artifacts: SoftwareArtifact[];
}

export interface CloudDashboardResponse {
  tenant: {
    tenantId: string;
    brandName: string;
    legalName: string;
    jurisdictionPackId: string;
    posProfile: string;
    licenseStatus: string;
    licenseRevokedReason?: string;
  };
  totals: {
    activeOutlets: number;
    ordersToday: number;
    grossSalesMinor: number;
    taxCollectedMinor: number;
  };
  outlets: Array<{
    outletId: string;
    outletCode: string;
    outletName: string;
    isOnline: boolean;
    activeShiftId?: string;
    ordersToday: number;
    grossSalesMinor: number;
    outboxBacklog: number;
    lastSyncUtc?: string;
  }>;
  recentSyncedOrders: Array<{
    syncEventId: string;
    outletId: string;
    orderNumber: string;
    channel: string;
    grandTotalMinor: number;
    taxTotalMinor: number;
    occurredAtUtc: string;
    syncedAtUtc: string;
  }>;
}

export interface CloudPulseResponse {
  metrics: {
    totalCashVarianceMinor: number;
    totalVoidCount: number;
    totalRefundCount: number;
    totalMarginAlertCount: number;
    outletSnapshots: Array<{
      outletId: string;
      outletCode: string;
      outletName: string;
      cashVarianceMinor: number;
      voidCount: number;
      refundCount: number;
      marginAlertCount: number;
      capturedAtUtc: string;
    }>;
  };
  approvals: Array<{
    approvalId: string;
    outletId: string;
    outletName?: string;
    actionType: string;
    requestedBy: string;
    amountMinor: number;
    reason: string;
    status: string;
    createdAtUtc: string;
  }>;
}

export interface TenantOutletSummary {
  outletId: string;
  outletCode: string;
  outletName: string;
  posProfile: string;
  status: string;
  createdAtUtc?: string;
}

export interface TenantOutletDetail {
  outletId: string;
  outletCode: string;
  outletName: string;
  posProfile: string;
  status: string;
  paymentProviders: Array<{
    providerId: string;
    paymentMode: string;
    merchantRefMasked: string;
    isEnabled: boolean;
    updatedAtUtc?: string;
  }>;
}

export interface BillingOrderResponse {
  orderId: string;
  requestId: string;
  gateway: string;
  gatewayOrderRef: string;
  expectedAmountMinor: number;
  currencyCode: string;
  billingCycle: string;
  status: string;
  verificationRequired: boolean;
  gatewayConfigured: boolean;
  message: string;
  createdAtUtc: string;
}

export interface BillingTransactionItem {
  orderId: string;
  invoiceNumber: string;
  planType: string;
  billingCycle: string;
  gateway: string;
  gatewayOrderRef: string;
  amountMinor: number;
  currencyCode: string;
  status: string;
  webhookVerifiedAtUtc?: string;
  createdAtUtc: string;
}

export interface TenantDeviceItem {
  deviceId: string;
  outletId: string;
  outletName: string;
  deviceRole: string;
  certFingerprint: string;
  trustStatus: string;
  issuedAtUtc: string;
  revokedAtUtc?: string;
}

export interface SupportTicketItem {
  ticketId: string;
  outletId: string;
  outletName?: string;
  severity: string;
  subject: string;
  status: string;
  createdAtUtc: string;
}

export interface ActivationKitPayload {
  schemaVersion: string;
  tenantId: string;
  outletId: string;
  outletCode: string;
  brandName: string;
  jurisdictionPackId: string;
  licenseStatus: string;
  posProfile: string;
  cloudControlPlaneUrl: string;
  cloudSyncToken: string;
  publicKeyBase64: string;
  signedBundleJson: string;
  signedBundleSignature: string;
}
