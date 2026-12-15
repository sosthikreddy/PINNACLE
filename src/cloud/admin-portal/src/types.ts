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

export interface TenantMetadata {
  tenantId: string;
  legalName: string;
  brandName: string;
  countryCode: string;
  stateOrRegion: string;
  jurisdictionPackId: string;
  dataBoundaryMode: string;
  outletCount: number;
  createdAtUtc: string;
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
  "local_ai"
] as const;

export const ALLOWED_ADMIN_ROUTES = new Set([
  "tenants",
  "entitlements",
  "payments",
  "releases",
  "heartbeats"
]);
