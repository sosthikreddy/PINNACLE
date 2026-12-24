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
  validUntilUtc?: string | null;
  lastCloudCheckUtc: string;
  lastCloudSyncUtc?: string | null;
  storeProfile?: StoreProfileConfigSpec;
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

export interface OperatorSwitchSession {
  userId: string;
  outletId: string;
  fullName: string;
  role: string;
  maxDiscountBps: number;
  maxRefundMinor: number;
  switchMethod: string;
  operatorToken: string;
  expiresAtUtc: string;
}

export interface StaffOperatorSummary {
  userId: string;
  outletId: string;
  fullName: string;
  role: string;
  maxDiscountBps: number;
  maxRefundMinor: number;
  hasNfcBadge: boolean;
  isActive: boolean;
}

export interface PrinterDeviceRecord {
  printerId: string;
  outletId: string;
  friendlyName: string;
  connectionType: string;
  ipAddress: string;
  port: number;
  paperWidthMm: number;
  printerProfile: string;
  isEnabled: boolean;
  lastTestStatus: string;
  lastTestedAtUtc?: string | null;
}

export interface StationPrinterRouteRecord {
  routeId: string;
  outletId: string;
  routeType: string;
  stationOrCounterKey: string;
  primaryPrinterId: string;
  fallbackPrinterId?: string | null;
  copies: number;
  autoCut: boolean;
}

export interface PettyCashVoucherRecord {
  voucherId: string;
  shiftId: string;
  voucherNumber: string;
  expenseCategory: string;
  amountMinor: number;
  reason: string;
  approvalStatus: string;
  occurredAtUtc: string;
}

export interface KhataAgingSummary {
  bucket0To15DaysMinor: number;
  bucket16To30DaysMinor: number;
  bucket31To60DaysMinor: number;
  bucket60PlusDaysMinor: number;
  totalOutstandingMinor: number;
}

export interface KhataCustomerAgingRow {
  khataAccountId: string;
  customerId: string;
  maskedName: string;
  maskedPhone: string;
  creditLimitMinor: number;
  currentBalanceMinor: number;
  bucket0To15DaysMinor: number;
  bucket16To30DaysMinor: number;
  bucket31To60DaysMinor: number;
  bucket60PlusDaysMinor: number;
  status: string;
}

export interface ShiftRevenueAndDrawerReconciliation {
  shiftId: string;
  openingFloatMinor: number;
  todaySalesRevenueMinor: number;
  todayCashSalesMinor: number;
  khataCashCollectionsMinor: number;
  khataNonCashCollectionsMinor: number;
  cashRefundsTodayMinor: number;
  expectedCashDrawerMinor: number;
  countedCashDrawerMinor: number;
  drawerVarianceMinor: number;
  pettyCashPayoutsMinor: number;
  cashAdvanceDepositsMinor?: number;
}

export interface StockSnapshotItem {
  stockItemId: string;
  sku: string;
  name: string;
  baseUnit: string;
  purchaseUnit: string;
  currentQty: number;
  minLevelQty: number;
  parLevelQty: number;
  unitCostMinor: number;
  isPerishable: boolean;
  soonestExpiryUtc?: string | null;
}

export interface AvtVarianceLine {
  stockItemId: string;
  stockSku: string;
  openingQty: number;
  purchasesQty: number;
  transfersInQty: number;
  transfersOutQty: number;
  closingAuditedQty: number;
  actualUsageQty: number;
  theoreticalBomUsageQty: number;
  loggedWasteAndStaffQty: number;
  avTVarianceQty: number;
  avTVarianceCostMinor: number;
}

export interface TerminalIntentCreatedResult {
  terminalTxnId: string;
  invoiceId: string;
  providerId: string;
  status: string;
  dynamicQrPayload?: string | null;
  gatewayReference?: string | null;
  maskedLast4?: string | null;
  expiresAtUtc: string;
}

export interface KotTicketSummary {
  kotId: string;
  orderId: string;
  stationId: string;
  kotNumber: number;
  kotDisplayNumber: string;
  businessDate: string;
  status: string;
  firedAtUtc: string;
}

export type StoreUiLayout = "TABLE_FLOOR" | "COUNTER_TOKEN" | "EXPRESS_ONE_TAP" | "DISPATCH_ONLY";

export interface StoreProfileConfigSpec {
  businessProfile: string;
  deploymentMode: string;
  billingFlow: string;
  kotTrigger: string;
  uiLayout: StoreUiLayout;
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

export interface TokenQueueItem {
  tokenId: string;
  outletId: string;
  orderId: string;
  invoiceId: string;
  businessDate: string;
  tokenNumber: number;
  tokenDisplayNumber: string;
  status: "PREPARING" | "READY" | "COLLECTED";
  createdAtUtc: string;
  readyAtUtc?: string | null;
  collectedAtUtc?: string | null;
  invoiceNumber?: string | null;
  grandTotalMinor?: number | null;
}

export interface PayFirstCheckoutResult {
  orderId: string;
  orderNumber: string;
  invoice: {
    invoiceId: string;
    invoiceNumber: string;
    subtotalMinor: number;
    taxTotalMinor: number;
    grandTotalMinor: number;
  };
  tokenNumber?: number | null;
  tokenDisplayNumber?: string | null;
  firedKots: KotTicketSummary[];
  auto86MenuItemIds: string[];
  replayedFromIdempotency: boolean;
}

export function buildPosAuthHeaders(ownerPin: string, operatorToken?: string): Record<string, string> {
  const headers: Record<string, string> = { "Content-Type": "application/json" };
  if (operatorToken) headers["x-pinnacle-operator-token"] = operatorToken;
  if (ownerPin) headers["X-Owner-Pin"] = ownerPin;
  return headers;
}
