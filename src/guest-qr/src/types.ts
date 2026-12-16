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

export interface OutletMenuItem {
  itemId: string;
  sku: string;
  name: string;
  category: string;
  unitPriceMinor: number;
  taxRateBps: number;
  hsnSacCode: string;
  dietaryTag: string;
  allergens: string[];
  kitchenStation: string;
  fssaiLicenseRef: string;
  card400Url: string;
  hero1080Url: string;
  is86Available: boolean;
  importBatchId?: string | null;
}

export interface ImportValidationError {
  lineNumber: number;
  errorCode: string;
  detail: string;
}

export interface PreviewMenuRow {
  sku: string;
  name: string;
  category: string;
  priceMinor: number;
  taxRateBps: number;
  hsnSacCode: string;
  dietaryTag: string;
  allergens: string[];
  kitchenStation: string;
  isAvailable: boolean;
}

export interface BulkUploadPreviewResponse {
  canCommit: boolean;
  totalRows: number;
  toInsertCount: number;
  toUpdateCount: number;
  previewRows: PreviewMenuRow[];
  errors: ImportValidationError[];
}

export interface BulkUploadBatchSummary {
  importBatchId: string;
  committedAtUtc: string;
  actorLabel: string;
  insertedCount: number;
  updatedCount: number;
  canUndo: boolean;
}

export interface OutletMenuSnapshotResponse {
  totalCount: number;
  availableCount: number;
  categories: string[];
  items: OutletMenuItem[];
  batches: BulkUploadBatchSummary[];
}

export interface LocalLicenseStatus {
  isActivated: boolean;
  licenseStatus: string;
  revocationReason?: string | null;
  posProfile: string;
  enabledModules: string[];
  tenantId: string;
  outletId: string;
  outletName: string;
  cloudControlPlaneUrl?: string | null;
  offlineMaxDays: number;
  lastCloudCheckUtc: string;
  lastCloudSyncUtc?: string | null;
}

export interface LocalOutboxOrderRecord {
  localOrderRef: string;
  tableOrTokenLabel: string;
  channel: string;
  orderTotalMinor: number;
  taxMinor: number;
  itemCount: number;
  status: string;
  occurredAtUtc: string;
  syncedToCloud: boolean;
}

export interface LocalCompactOutboxStats {
  todayOrdersCount: number;
  todayGrossSalesMinor: number;
  todayTaxMinor: number;
  pendingUnsyncedCount: number;
  localRetainedRowCount: number;
  compactCap: number;
  recentLocalOrders: LocalOutboxOrderRecord[];
}

export function formatMoneyMajor(minor: number): string {
  return (minor / 100).toFixed(2);
}
