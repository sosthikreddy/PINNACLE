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

export const STUDIO_STYLES = {
  card: {
    background: "#1E293B",
    borderRadius: 12,
    padding: 18,
    border: "1px solid rgba(212, 175, 55, 0.28)",
    marginBottom: 16
  },
  input: {
    padding: "9px 11px",
    borderRadius: 8,
    border: "1px solid #334155",
    background: "#0F172A",
    color: "#F8FAFC",
    fontSize: 13
  },
  goldBtn: {
    padding: "9px 14px",
    borderRadius: 8,
    border: "none",
    background: "#D4AF37",
    color: "#090E1A",
    fontWeight: 700,
    cursor: "pointer",
    fontSize: 13
  },
  darkBtn: {
    padding: "9px 14px",
    borderRadius: 8,
    border: "1px solid rgba(212, 175, 55, 0.45)",
    background: "#0F172A",
    color: "#F8FAFC",
    fontWeight: 600,
    cursor: "pointer",
    fontSize: 13
  },
  dangerBtn: {
    padding: "9px 14px",
    borderRadius: 8,
    border: "1px solid rgba(239, 68, 68, 0.7)",
    background: "#7F1D1D",
    color: "#FEE2E2",
    fontWeight: 700,
    cursor: "pointer",
    fontSize: 13
  }
} as const;

export function formatMoneyMajor(minor: number): string {
  return (minor / 100).toFixed(2);
}
