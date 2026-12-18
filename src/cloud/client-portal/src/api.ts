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

import type {
  ActivationKitPayload,
  AggregatorCatalogItem,
  BillingCycle,
  BillingOrderResponse,
  BillingTransactionItem,
  BusinessProfilePreset,
  ClientLicenseRequestEnvelope,
  ClientSession,
  CloudDashboardResponse,
  CloudPulseResponse,
  JurisdictionCatalogItem,
  PaymentProviderCatalogItem,
  PublicPlansCatalog,
  SoftwareDownloadsResponse,
  SupportTicketItem,
  TenantDeviceItem,
  TenantOutletDetail,
  TenantOutletSummary,
  TerminalCounts
} from "./types";

const SESSION_KEY = "pinnacle_client_session";

let onUnauthorizedCallback: (() => void) | null = null;

export function registerUnauthorizedHandler(cb: (() => void) | null): void {
  onUnauthorizedCallback = cb;
}

export class ApiError extends Error {
  readonly status: number;
  readonly code?: string;

  constructor(status: number, message: string, code?: string) {
    super(message);
    this.name = "ApiError";
    this.status = status;
    this.code = code;
  }
}

export function loadClientSession(): ClientSession | null {
  try {
    const raw = localStorage.getItem(SESSION_KEY);
    if (!raw) return null;
    const parsed = JSON.parse(raw) as ClientSession;
    return parsed?.accessToken ? parsed : null;
  } catch {
    return null;
  }
}

export function saveClientSession(session: ClientSession): void {
  localStorage.setItem(SESSION_KEY, JSON.stringify(session));
}

export function clearClientSession(): void {
  localStorage.removeItem(SESSION_KEY);
}

async function apiRequest<T>(
  path: string,
  options: RequestInit & { token?: string; suppressUnauthorizedHook?: boolean } = {}
): Promise<T> {
  const { token, suppressUnauthorizedHook, headers, ...rest } = options;
  const mergedHeaders = new Headers(headers);
  if (!mergedHeaders.has("Content-Type") && rest.body) {
    mergedHeaders.set("Content-Type", "application/json");
  }
  if (token) {
    mergedHeaders.set("Authorization", `Bearer ${token}`);
  }

  const res = await fetch(path, {
    ...rest,
    headers: mergedHeaders
  });

  if (res.status === 401) {
    clearClientSession();
    if (!suppressUnauthorizedHook && onUnauthorizedCallback) {
      onUnauthorizedCallback();
    }
  }

  const text = await res.text();
  let json: Record<string, unknown> | null = null;
  if (text) {
    try {
      json = JSON.parse(text) as Record<string, unknown>;
    } catch {
      json = null;
    }
  }

  if (!res.ok) {
    const msg =
      (json?.detail as string | undefined) ||
      (json?.error as string | undefined) ||
      (json?.message as string | undefined) ||
      (json?.title as string | undefined) ||
      `Request failed with status ${res.status}`;
    const code = json?.code as string | undefined;
    throw new ApiError(res.status, msg, code);
  }

  return (json as T) ?? ({} as T);
}

export function formatMoneyMinor(minor: number, currency = "INR"): string {
  const major = (minor || 0) / 100;
  try {
    return new Intl.NumberFormat(currency === "INR" ? "en-IN" : "en-US", {
      style: "currency",
      currency: currency || "INR",
      maximumFractionDigits: major % 1 === 0 ? 0 : 2
    }).format(major);
  } catch {
    return `${currency} ${major.toFixed(2)}`;
  }
}

export function formatUtcDateTime(iso?: string | null): string {
  if (!iso) return "Not recorded";
  const dt = new Date(iso);
  if (Number.isNaN(dt.getTime())) return iso;
  return dt.toLocaleString(undefined, {
    year: "numeric",
    month: "short",
    day: "2-digit",
    hour: "2-digit",
    minute: "2-digit"
  });
}

export function currencyForJurisdiction(packId?: string): "INR" | "USD" | "EUR" | "SAR" {
  switch ((packId || "").toUpperCase()) {
    case "US-SALES-TAX":
      return "USD";
    case "EU-GDPR-TSE":
      return "EUR";
    case "GCC-ZATCA":
      return "SAR";
    default:
      return "INR";
  }
}

// Public Catalogs
export function fetchPublicPlans(): Promise<PublicPlansCatalog> {
  return apiRequest<PublicPlansCatalog>("/api/v1/public/plans");
}

export function fetchJurisdictions(): Promise<JurisdictionCatalogItem[]> {
  return apiRequest<JurisdictionCatalogItem[]>("/api/v1/catalog/jurisdictions");
}

export function fetchPaymentProviders(jurisdictionPackId?: string): Promise<PaymentProviderCatalogItem[]> {
  const q = jurisdictionPackId ? `?jurisdictionPackId=${encodeURIComponent(jurisdictionPackId)}` : "";
  return apiRequest<PaymentProviderCatalogItem[]>(`/api/v1/catalog/payment-providers${q}`);
}

export function fetchAggregators(jurisdictionPackId?: string): Promise<AggregatorCatalogItem[]> {
  const q = jurisdictionPackId ? `?jurisdictionPackId=${encodeURIComponent(jurisdictionPackId)}` : "";
  return apiRequest<AggregatorCatalogItem[]>(`/api/v1/catalog/aggregators${q}`);
}

export function fetchBusinessProfiles(): Promise<BusinessProfilePreset[]> {
  return apiRequest<BusinessProfilePreset[]>("/api/v1/catalog/business-profiles");
}

// Customer Auth & Registration
export interface RegisterClientPayload {
  fullName: string;
  email: string;
  password: string;
  phone: string;
  restaurantBrandName: string;
  legalName?: string;
  countryCode?: string;
  stateOrRegion?: string;
  jurisdictionPackId?: string;
  primaryOutletCode?: string;
  primaryOutletName?: string;
}

export async function registerClient(payload: RegisterClientPayload): Promise<ClientSession> {
  const session = await apiRequest<ClientSession>("/api/v1/client/auth/register", {
    method: "POST",
    body: JSON.stringify(payload),
    suppressUnauthorizedHook: true
  });
  saveClientSession(session);
  return session;
}

export async function loginClient(emailOrUsername: string, password: string): Promise<ClientSession> {
  try {
    const session = await apiRequest<ClientSession>("/api/v1/client/auth/login", {
      method: "POST",
      body: JSON.stringify({ emailOrUsername, password }),
      suppressUnauthorizedHook: true
    });
    saveClientSession(session);
    return session;
  } catch (err) {
    // Support owner accounts provisioned via platform admin using /api/v1/owner/auth/login
    if (err instanceof ApiError && err.status === 401 && !emailOrUsername.includes("@")) {
      const ownerRes = await apiRequest<{
        accessToken: string;
        tenantId: string;
        primaryOutletId: string;
        brandName: string;
        displayName: string;
        jurisdictionPackId: string;
        licenseStatus: string;
      }>("/api/v1/owner/auth/login", {
        method: "POST",
        body: JSON.stringify({ username: emailOrUsername, password }),
        suppressUnauthorizedHook: true
      });
      const adapted: ClientSession = {
        accessToken: ownerRes.accessToken,
        role: "RESTAURANT_OWNER",
        tenantId: ownerRes.tenantId,
        primaryOutletId: ownerRes.primaryOutletId,
        fullName: ownerRes.displayName || emailOrUsername,
        email: emailOrUsername,
        phone: "",
        restaurantBrandName: ownerRes.brandName,
        jurisdictionPackId: ownerRes.jurisdictionPackId,
        licenseStatus: ownerRes.licenseStatus
      };
      saveClientSession(adapted);
      return adapted;
    }
    throw err;
  }
}

// Onboarding & License Requests
export function fetchLicenseRequest(token: string): Promise<ClientLicenseRequestEnvelope> {
  return apiRequest<ClientLicenseRequestEnvelope>("/api/v1/client/license-request", { token });
}

export function saveLicenseDraft(
  token: string,
  payload: {
    posProfile: string;
    enabledModules: string[];
    terminalCounts: TerminalCounts;
    requirementsNotes: string;
    primaryOutletName: string;
    outletCountRequested: number;
  }
): Promise<{ requestId: string; status: string; posProfile: string; requestedModules: string[] }> {
  return apiRequest("/api/v1/client/license-request", {
    method: "POST",
    token,
    body: JSON.stringify(payload)
  });
}

export function submitFreeTrialRequest(
  token: string,
  payload: { requestId: string; billingCycle?: BillingCycle }
): Promise<{
  requestId: string;
  status: string;
  autoApproved: boolean;
  licenseKey?: string;
  paymentReference: string;
  paymentStatus: string;
  trialDays: number;
  expiresAtUtc?: string;
}> {
  return apiRequest("/api/v1/client/license-request/submit", {
    method: "POST",
    token,
    body: JSON.stringify({
      requestId: payload.requestId,
      planType: "FREE_TRIAL",
      billingCycle: payload.billingCycle || "FREE_TRIAL"
    })
  });
}

export function createVerifiedBillingOrder(
  token: string,
  payload: {
    requestId: string;
    billingCycle: "MONTHLY" | "ANNUAL";
    paymentGateway: string;
  }
): Promise<BillingOrderResponse> {
  return apiRequest<BillingOrderResponse>("/api/v1/client/billing/create-order", {
    method: "POST",
    token,
    body: JSON.stringify(payload)
  });
}

export function fetchBillingHistory(token: string): Promise<{ items: BillingTransactionItem[] }> {
  return apiRequest<{ items: BillingTransactionItem[] }>("/api/v1/client/billing/history", { token });
}

export function fetchSoftwareDownloads(token: string): Promise<SoftwareDownloadsResponse> {
  return apiRequest<SoftwareDownloadsResponse>("/api/v1/client/software-downloads", { token });
}

// Owner Cloud Portal
export async function fetchOwnerDashboard(token: string): Promise<CloudDashboardResponse> {
  const raw = await apiRequest<CloudDashboardResponse>("/api/v1/owner/cloud/dashboard", { token });
  return {
    tenant: raw.tenant,
    totals: raw.totals ?? { activeOutlets: 0, ordersToday: 0, grossSalesMinor: 0, taxCollectedMinor: 0 },
    outlets: Array.isArray(raw.outlets) ? raw.outlets : [],
    recentSyncedOrders: Array.isArray(raw.recentSyncedOrders) ? raw.recentSyncedOrders : []
  };
}

export async function fetchOwnerPulse(token: string): Promise<CloudPulseResponse> {
  const raw = await apiRequest<CloudPulseResponse>("/api/v1/owner/cloud/pulse", { token });
  return {
    metrics: raw.metrics ?? {
      totalCashVarianceMinor: 0,
      totalVoidCount: 0,
      totalRefundCount: 0,
      totalMarginAlertCount: 0,
      outletSnapshots: []
    },
    approvals: Array.isArray(raw.approvals) ? raw.approvals : []
  };
}

export function resolveRemoteApproval(
  token: string,
  approvalId: string,
  approve: boolean
): Promise<{ approvalId: string; status: string }> {
  return apiRequest(`/api/v1/owner/cloud/remote-approvals/${encodeURIComponent(approvalId)}/resolve`, {
    method: "POST",
    token,
    body: JSON.stringify({ approve })
  });
}

export function fetchActivationKit(token: string): Promise<ActivationKitPayload> {
  return apiRequest<ActivationKitPayload>("/api/v1/owner/cloud/activation-kit", { token });
}

export async function fetchOutlets(token: string): Promise<TenantOutletSummary[]> {
  const res = await apiRequest<TenantOutletSummary[] | { items: TenantOutletSummary[] }>(
    "/api/v1/tenants/me/outlets",
    { token }
  );
  return Array.isArray(res) ? res : res.items || [];
}

export function fetchOutletDetail(token: string, outletId: string): Promise<TenantOutletDetail> {
  return apiRequest<TenantOutletDetail>(`/api/v1/tenants/me/outlets/${encodeURIComponent(outletId)}`, {
    token
  });
}

export function saveOutletPaymentProvider(
  token: string,
  outletId: string,
  payload: {
    providerId: string;
    paymentMode: string;
    merchantRefMasked: string;
    isEnabled: boolean;
  }
): Promise<unknown> {
  return apiRequest(`/api/v1/tenants/me/outlets/${encodeURIComponent(outletId)}/payment-providers`, {
    method: "POST",
    token,
    body: JSON.stringify(payload)
  });
}

export function createBranchOutlet(
  token: string,
  payload: { outletCode: string; outletName: string; posProfile?: string }
): Promise<TenantOutletSummary> {
  return apiRequest<TenantOutletSummary>("/api/v1/tenants/me/outlets", {
    method: "POST",
    token,
    body: JSON.stringify(payload)
  });
}

export function updateRestaurantProfile(
  token: string,
  payload: { brandName: string; legalName: string; stateOrRegion?: string }
): Promise<{ tenantId: string; brandName: string; legalName: string; updatedAtUtc: string }> {
  return apiRequest("/api/v1/tenants/me/profile", {
    method: "PUT",
    token,
    body: JSON.stringify(payload)
  });
}

export async function fetchTenantDevices(token: string): Promise<TenantDeviceItem[]> {
  const res = await apiRequest<TenantDeviceItem[] | { items: TenantDeviceItem[] }>(
    "/api/v1/tenants/me/devices",
    { token }
  );
  return Array.isArray(res) ? res : res.items || [];
}

export function changeOwnerPassword(
  token: string,
  payload: { currentPassword: string; newPassword: string }
): Promise<{ updated: boolean; updatedAtUtc: string }> {
  return apiRequest("/api/v1/client/account/password", {
    method: "PUT",
    token,
    body: JSON.stringify(payload)
  });
}

export async function fetchSupportTickets(token: string): Promise<SupportTicketItem[]> {
  const res = await apiRequest<SupportTicketItem[] | { items: SupportTicketItem[] }>(
    "/api/v1/client/support-tickets",
    { token }
  );
  return Array.isArray(res) ? res : res.items || [];
}

export function createSupportTicket(
  token: string,
  payload: { outletId: string; severity: string; subject: string }
): Promise<SupportTicketItem> {
  return apiRequest<SupportTicketItem>("/api/v1/client/support-tickets", {
    method: "POST",
    token,
    body: JSON.stringify(payload)
  });
}
