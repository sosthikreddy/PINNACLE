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

export interface AdminPaymentOrderItem {
  orderId: string;
  requestId: string;
  tenantId: string;
  brandName: string;
  gateway: string;
  gatewayOrderRef: string;
  amountMinor: number;
  currencyCode: string;
  billingCycle: string;
  status: string;
  webhookVerifiedAtUtc?: string | null;
  createdAtUtc: string;
}

export interface AdminDeviceItem {
  deviceId: string;
  tenantId: string;
  brandName: string;
  outletId: string;
  outletName: string;
  deviceRole: string;
  certFingerprint: string;
  trustStatus: string;
  issuedAtUtc: string;
  revokedAtUtc?: string | null;
}

export interface AdminHeartbeatItem {
  heartbeatId?: string;
  tenantId: string;
  outletId: string;
  deviceId?: string;
  appVersion: string;
  dataBoundaryMode: string;
  receivedAtUtc: string;
}

export interface AdminAuditLogItem {
  auditId: string;
  adminUsername: string;
  action: string;
  targetTenantId?: string | null;
  metadataJson: string;
  sourceIp?: string | null;
  occurredAtUtc: string;
}

export interface AdminOperatorItem {
  adminId: string;
  username: string;
  displayName: string;
  role: string;
  isActive: boolean;
  mfaEnabled: boolean;
  lastLoginAtUtc?: string | null;
  createdAtUtc: string;
}

export interface AdminSupportTicketItem {
  ticketId: string;
  tenantId: string;
  brandName: string;
  outletId: string;
  outletName: string;
  severity: string;
  subject: string;
  status: string;
  createdAtUtc: string;
}

export interface SystemHealthReport {
  controlPlaneStatus: string;
  databaseStatus: string;
  databaseLatencyMs: number;
  migrationsApplied: number;
  ed25519KeyConfigured: boolean;
  downloadSigningConfigured: boolean;
  paymentGatewaysConfigured: Record<string, boolean>;
  checkedAtUtc: string;
}

export interface PublicPlansSnapshot {
  defaultTrialDays: number;
  supportedGateways: string[];
  posVariants: Array<{
    id: string;
    displayName: string;
    description: string;
    recommendedModules: string[];
    monthlyPriceInr: number;
    monthlyPriceUsd: number;
  }>;
  addOnModules: Array<{
    id: string;
    label: string;
    required: boolean;
  }>;
}

export interface OtaReleaseItem {
  releaseId: string;
  version: string;
  channel: string;
  platform: string;
  sha256Hex: string;
  signatureBase64: string;
  publishedAtUtc: string;
}
