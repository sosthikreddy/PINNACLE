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

export interface JurisdictionPack {
  packId: string;
  version: string;
  countryCode: string;
  displayName: string;
  currencyCode: string;
  privacyRegime: string;
  foodSafetyLabel: string;
}

export interface PaymentProviderSpec {
  providerId: string;
  displayName: string;
  supportedJurisdictions: string[];
  supportedModes: string[];
  apiDocsUrl: string;
  driverType: string;
  requiresOnlineRelay: boolean;
  complianceNotes: string;
}

export interface PosProfileDefinition {
  id: string;
  displayName: string;
  description: string;
  recommendedModules: string[];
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
  enabledModules?: string[];
  validUntilUtc?: string | null;
  ownerUsername?: string | null;
}

export interface HeartbeatSummary {
  heartbeatId: string;
  tenantId: string;
  outletId: string;
  appVersion: string;
  dataBoundaryMode: string;
  receivedAtUtc: string;
}

export interface ReleaseArtifact {
  releaseId: string;
  channel: string;
  platform: string;
  version: string;
  sha256Hex: string;
  ed25519Signature: string;
  publishedAtUtc: string;
}

export interface CloudOwnerOutletSummary {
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
  validUntilUtc?: string | null;
}

export interface CloudOwnerSyncedOrder {
  syncRecordId: string;
  outletId: string;
  outletName: string;
  localOrderRef: string;
  channel: string;
  orderTotalMinor: number;
  taxMinor: number;
  itemCount: number;
  status: string;
  occurredAtUtc: string;
  syncedAtUtc: string;
}

export interface CloudOwnerDashboardResponse {
  tenant: {
    tenantId: string;
    legalName: string;
    brandName: string;
    countryCode: string;
    stateOrRegion: string;
    jurisdictionPackId: string;
    licenseStatus: string;
    revocationReason?: string | null;
    dataBoundaryMode: string;
  };
  totals: {
    outletCount: number;
    totalOrdersToday: number;
    totalGrossSalesMinorToday: number;
    totalTaxMinorToday: number;
  };
  outlets: CloudOwnerOutletSummary[];
  recentSyncedOrders: CloudOwnerSyncedOrder[];
}

export const ALL_MODULE_FLAGS = [
  "pos_core",
  "kds",
  "menu_media",
  "inventory_bom",
  "khata",
  "loyalty_crm",
  "ebill",
  "feedback_google",
  "qr_ordering",
  "staff_attendance",
  "advanced_analytics",
  "aggregator_gateway",
  "multi_outlet_sync",
  "commissary",
  "reservations",
  "forecasting",
  "local_ai"
] as const;

export const MODULE_LABELS: Record<string, string> = {
  pos_core: "POS Billing Register",
  kds: "Kitchen Display (KDS)",
  menu_media: "Bulk Menu & Media",
  qr_ordering: "Table QR Ordering",
  inventory_bom: "Inventory & Recipe BOM",
  khata: "Credit / Khata Ledger",
  loyalty_crm: "Guest CRM & Loyalty",
  ebill: "Digital E-Bills",
  feedback_google: "Google Feedback Flow",
  staff_attendance: "Staff QR Attendance",
  advanced_analytics: "Smart Owner Analytics",
  aggregator_gateway: "Swiggy / Zomato / ONDC",
  multi_outlet_sync: "Multi-Outlet Cloud Sync",
  commissary: "Central Commissary",
  reservations: "Table Reservations",
  forecasting: "AI Demand Forecasting",
  local_ai: "Local AI Assistant"
};

export const ALLOWED_ADMIN_ROUTES = new Set([
  "tenants",
  "entitlements",
  "payments",
  "releases",
  "heartbeats"
]);
