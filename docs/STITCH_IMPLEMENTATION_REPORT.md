# PINNACLE Google Stitch UI Redesign & Backend Integration Report

> **Phase 9 Final Engineering Delivery Report**  
> Branch: `feat/stitch-ui-integration` (branched from `codex/pinnacle-production-readiness`)  
> Legal Entity: `PINNACLE Software Technologies Pvt. Ltd.`

---

## 1. Executive Summary

Both **Application A (PINNACLE Customer Website, Onboarding & Owner Portal)** in `src/cloud/client-portal/` and **Application B (PINNACLE Platform Operations Admin Console)** in `src/cloud/admin-portal/` were redesigned through **Google Stitch MCP** as two completely independent SaaS applications and integrated cleanly with the existing ASP.NET Core 8 Control Plane (`src/cloud/Pinnacle.ControlPlane/`), PostgreSQL 16 `FORCE ROW LEVEL SECURITY` multi-tenant schema, Ed25519 offline licensing engine, and Local Outlet Hub architecture without rebuilding backend core systems or breaking POS workflows.

---

## 2. What Google Stitch Designed & Exported

Two isolated Stitch projects and design systems were generated via the connected Stitch MCP server and exported cleanly under `docs/design/` (outside application `src/` directories):

| Stitch Design Project | Project ID | Design System ID | Exported Assets |
| --- | --- | --- | --- |
| **A. PINNACLE Customer Website & Portal** | `projects/12221412524168844689` | `assets/16533728077156253602` | `docs/design/customer/screens/` (`01`–`16` HTML), `screenshots/` (6 PNGs), `design-tokens.json` |
| **B. PINNACLE Platform Operations Admin** | `projects/6212708206732762910` | `assets/2900897419316836369` | `docs/design/admin/screens/` (`01`–`12` HTML), `screenshots/` (6 PNGs), `design-tokens.json` |

Full screenshot QA inspection and layout adjustments are documented in [DESIGN_REVIEW.md](file:///c:/Users/DELL/Desktop/THE%20APP/PINNACLE/docs/design/DESIGN_REVIEW.md) and API mappings in [STITCH_UI_TO_API_MAPPING.md](file:///c:/Users/DELL/Desktop/THE%20APP/PINNACLE/docs/STITCH_UI_TO_API_MAPPING.md).

---

## 3. Implemented Screens & Application Ownership

### 3A. Application A — Customer Website, Onboarding & Portal (`src/cloud/client-portal/`)

- **Router & Core**: `src/router.tsx` (zero-dependency History API router), `src/api.ts` (`ApiError`, 401 session expiration handler, DTO adapters), `src/types.ts`, `src/theme.css` (self-contained CSP-safe styling), `src/components/Icons.tsx`, `index.html`.
- **Public Marketing (`src/components/PublicLayout.tsx`, `src/components/PublicMarketingPages.tsx`)**:
  - Homepage (`/`) with live LAN card visual metaphor, 5-Android app lineup, interactive 11-preset Hospitality Vertical switcher, architecture cards, and 5-step deployment summary.
  - Product & POS Features (`/features`, `/features/pos`), Inventory (`/features/inventory`), Billing & Tax Packs (`/features/billing`), Multi-Outlet Sync (`/features/multi-outlet`).
  - Certified Integrations directory (`/integrations`) dynamically filterable by jurisdiction pack (`IN-GST-DPDP`, `US-SALES-TAX`, `EU-GDPR-TSE`, `GCC-ZATCA`).
  - Transparent Pricing & Plans (`/pricing`) with INR/USD selector, Monthly/Annual billing toggle, Add-On Module directory.
  - Company About (`/about`), searchable FAQ (`/faq`), and Contact (`/contact`).
- **Authentication & Verification (`src/components/AuthPages.tsx`)**:
  - Owner Sign In (`/login` — strict `TenantOwner` scope), Restaurant Registration (`/signup`), Account Verification Status (`/verify`), Signup Confirmation (`/signup-success`).
- **Customer Onboarding & Owner Portal (`src/components/PortalLayout.tsx`, `OnboardingWizardPage.tsx`, `PortalOperationsPages.tsx`, `PortalBillingAndAccountPages.tsx`)**:
  - 5-step Outlet Provisioning & Trial/Order Wizard (`/portal/onboarding`).
  - Owner Dashboard (`/portal/dashboard`) with live KPIs, Multi-Outlet Sync overview, Owner Mobile Pulse exceptions, One-Tap Remote Manager Approvals, and Recent Synced Orders ledger.
  - Restaurant Brand Profile (`/portal/restaurant`), Outlets & Terminal Payment Gateway Binding (`/portal/outlets`), Subscription & Plan Changes (`/portal/subscription`), Billing History & Authoritative Server Checkout (`/portal/billing`), Printable Tax Invoices (`/portal/invoices`), Master License Key & Activation Kit JSON Export (`/portal/licenses`), Paired Devices Inventory (`/portal/devices`), Signed Software Vault (`/portal/downloads`), Password Rotation & Security (`/portal/settings`), and Support Desk (`/portal/support`).

### 3B. Application B — Platform Operations Admin Console (`src/cloud/admin-portal/`)

- **Router & Core**: `src/router.tsx` (isolated admin URL routing), `src/opsTypes.ts`, `src/theme.css` (Obsidian Rail `#0f172a` + Operations Slate `#f6fafe` with mobile-scrollable rail), `index.html` (CSP-clean, zero Google Fonts CDN links), `vite.config.ts` (`:5500` dev/preview proxy fix).
- **Screens**:
  - Split Operator Sign In (`/login`), dedicated RFC-6238 TOTP MFA step (`/mfa`), and one-time Deployment Bootstrap panel (`src/AdminAuthGate.tsx`).
  - Platform Operations Overview (`/dashboard` -> `src/AdminDashboardView.tsx`) with Pending Approvals, Tenant KPIs, 14-Day Anonymised Fleet Heartbeat Bar Chart, App Version Rollout Distribution, and Quick Action License Queue.
  - Tenants & Isolation Registry (`/tenants` -> `src/TenantsView.tsx`) and deep Tenant Detail Inspection (`/tenants/:id` -> `src/TenantDetailView.tsx`) composing Revoke/Restore, Branch Outlet Creation, Owner Credential Provisioning, Activation Kit Export, 11-Preset Store Profile Config Editor (`TenantPresetEditor` with mandatory Audit Reason), and 26-Module Entitlement Matrix (`TenantFeatureEditor`).
  - Subscription & License Queue (`/subscriptions`, `/licenses` -> `src/LicenseQueueView.tsx` & `LicenseRequestCard.tsx`).
  - Plans, Editions & Audited Trial Extensions (`/plans` -> `src/PlansAndPaymentsViews.tsx`).
  - Verified Payment Orders & Webhook Ledger (`/payments` -> `src/PlansAndPaymentsViews.tsx`).
  - Software Releases Catalog & Signed Ed25519 OTA Manifest Publisher (`/releases` -> `src/ReleasesAndDevicesView.tsx` & `ReleasesView.tsx`).
  - Fleet Paired Devices & Revocation (`/devices` -> `src/ReleasesAndDevicesView.tsx`).
  - Immutable Audit Logs (`/audit-logs`), Operators & RBAC Matrix (`/admin-users`, `/roles`), Support Tickets & Live System Health (`/support`, `/system-health` -> `src/OpsGovernanceViews.tsx`), and Platform Policy & IP Allowlist Settings (`/settings` -> `src/PolicyView.tsx`).

---

## 4. Complete Route Maps

### Customer Application (`src/cloud/client-portal/` — Port `:5000`/`:80/:443/:8443`)

- **Public**: `/`, `/features`, `/features/pos`, `/features/inventory`, `/features/billing`, `/features/multi-outlet`, `/integrations`, `/pricing`, `/about`, `/contact`, `/faq`, `/login`, `/signup`, `/verify`, `/signup-success` (15 routes)
- **Protected (`TenantOwner` JWT)**: `/portal/onboarding`, `/portal/dashboard`, `/portal/restaurant`, `/portal/outlets`, `/portal/subscription`, `/portal/billing`, `/portal/invoices`, `/portal/licenses`, `/portal/devices`, `/portal/downloads`, `/portal/settings`, `/portal/support` (12 routes)

### Admin Console (`src/cloud/admin-portal/` — Isolated Port `:5500`/`:8543`)

- **Auth**: `/login`, `/mfa`
- **Protected (`PlatformAdmin` JWT + IP Allowlist + Non-`public-client` Zone)**: `/dashboard`, `/tenants`, `/tenants/:id`, `/subscriptions`, `/licenses`, `/plans`, `/payments`, `/releases`, `/devices`, `/audit-logs`, `/admin-users`, `/roles`, `/settings`, `/support`, `/system-health` (17 routes total; note `/system-health` avoids colliding with the backend `/health` liveness probe).

---

## 5. Reused APIs, Frontend Adapters & Additive Backend Changes

### Existing APIs Reused Directly

- Public & Catalog: `/health`, `GET /api/v1/public/plans`, `/api/v1/catalog/jurisdictions`, `/api/v1/catalog/payment-providers`, `/api/v1/catalog/aggregators`, `/api/v1/catalog/pos-profiles`, `/api/v1/catalog/business-profiles`.
- Customer Auth & Licensing: `/api/v1/client/auth/register`, `/api/v1/client/auth/login`, `/api/v1/owner/auth/login`, `/api/v1/client/license-request`, `/api/v1/client/license-request/submit`, `/api/v1/client/software-downloads`, `/api/v1/downloads/file/{artifactId}`.
- Owner Portal: `/api/v1/tenants/me/outlets`, `/api/v1/tenants/me/outlets/{outletId}`, `/api/v1/tenants/me/outlets/{outletId}/payment-providers`, `/api/v1/owner/cloud/activation-kit`, `/api/v1/owner/cloud/dashboard`, `/api/v1/owner/cloud/pulse`, `/api/v1/owner/cloud/remote-approvals/{approvalId}/resolve`, `/api/v1/license/master-activate`, `/api/v1/license/lease-check`.
- Admin Console: `/api/v1/admin/auth/bootstrap-status`, `/api/v1/admin/auth/bootstrap`, `/api/v1/admin/auth/login`, `/api/v1/admin/tenants`, `/api/v1/admin/tenants/{id}/{revoke|restore|outlets|owner-account|modules|activation-kit}`, `/api/v1/admin/outlets/{outletId}/store-profile`, `/api/v1/admin/license-requests`, `/api/v1/admin/license-requests/{id}/{approve|reject|suspend|restore}`, `/api/v1/admin/software-releases`, `/api/v1/admin/releases`, `/api/v1/admin/settings`, `/api/v1/admin/heartbeats`, `/api/v1/admin/tenant-usage`.

### Frontend Adapters Created (`src/cloud/client-portal/src/api.ts`)

- Normalized `/api/v1/owner/cloud/dashboard` (`totals.outletCount` -> `activeOutlets`, `totalOrdersToday` -> `ordersToday`, `outlets[].displayName` -> `outletName`, `recentSyncedOrders[].syncRecordId/localOrderRef/orderTotalMinor`).
- Aggregated `/api/v1/owner/cloud/pulse` outlet `metrics[]` array cleanly into dashboard summary totals (`totalCashVarianceMinor`, `totalVoidCount`, `totalRefundCount`, `totalMarginAlertCount`) and mapped `approvals[].requestType/requestedByName/requestedAmountMinor`.
- Adapted `/api/v1/tenants/me/outlets` & `/api/v1/tenants/me/outlets/{id}` (`displayName` -> `outletName`, fetching `/payment-providers` detail safely with empty array fallback).
- Added fallback login routing in `loginClient()` so both owner emails and admin-created owner usernames work seamlessly in Customer Portal without exposing Admin routes.

### Additive Backend Functionality (`src/cloud/Pinnacle.ControlPlane/Endpoints/PortalAndOpsExtensionEndpoints.cs`)

- **Verified Checkout & Fail-Closed Webhooks**: `POST /api/v1/client/billing/create-order`, `GET /api/v1/client/billing/history`, `POST /api/v1/webhooks/payments/{provider}`.
- **Customer Portal Self-Service**: `PUT /api/v1/tenants/me/profile`, `GET /api/v1/tenants/me/outlets/{outletId}/payment-providers`, `POST /api/v1/tenants/me/outlets`, `GET /api/v1/tenants/me/devices`, `PUT /api/v1/client/account/password`, `GET/POST /api/v1/client/support-tickets`.
- **Admin Operations Extensions**: `GET /api/v1/admin/payments`, `POST /api/v1/admin/tenants/{tenantId}/extend-trial`, `GET /api/v1/admin/devices`, `POST /api/v1/admin/devices/{deviceId}/revoke`, `GET /api/v1/admin/audit-logs`, `GET /api/v1/admin/operators`, `GET/PATCH /api/v1/admin/support-tickets`, `GET /api/v1/admin/system-health`.

---

## 6. Database & Security Changes

### Additive Database Migration (`src/cloud/Pinnacle.ControlPlane/Migrations/009_BillingSecurityAndPortalExtensions.sql`)

- Created `public.payment_orders` with `ENABLE` + `FORCE ROW LEVEL SECURITY`, `tenant_isolation_policy`, composite tenant/order indexes, and least-privilege grants to `pinnacle_app_runtime`.
- Created `control_admin.payment_webhook_events` with `UNIQUE (provider, event_id)` for idempotent webhook replay protection (`REVOKE ALL` from `pinnacle_app_runtime`).
- Created `control_admin.admin_audit_logs` (`REVOKE ALL` from `pinnacle_app_runtime`) for immutable platform operator action auditing.
- Added safe additive columns: `device_certificates_meta.issued_at_utc` and `outlets.pos_profile`.

### Critical Security Remediations

1. **Paid Subscription Trust Boundary (`SaasPlatformFlowEndpoints.cs` & `PortalAndOpsExtensionEndpoints.cs`)**:
   - Browser `POST /api/v1/client/license-request/submit` no longer marks `PAID_PREMIUM` requests as `PAID` or auto-approves them using client-supplied `paymentReference` / `paymentAmountMinor`.
   - `POST /api/v1/client/billing/create-order` computes authoritative plan pricing on the server using `SaasPlatformFlowEndpoints.ComputeAuthoritativePlanAmountMinor()`.
   - `POST /api/v1/webhooks/payments/{provider}` fails closed with `503 SERVICE_UNAVAILABLE` if the provider webhook secret (`PaymentGateways:{Provider}:WebhookSecret` or `PINNACLE_PAY_{PROVIDER}_WEBHOOK_SECRET`) is unset, enforces constant-time HMAC-SHA256 verification (`401` on invalid signature), checks amount & currency parity (`400` on mismatch), ignores duplicate deliveries idempotently (`control_admin.payment_webhook_events`), and preserves monotonic `PAID` state when late failure events arrive out-of-order.
2. **Free Trial Expiration Determinism**:
   - Approval (`submit` auto-approve or admin `/approve`) sets `expires_at_utc` on `license_requests` and passes the exact UTC timestamp to `IssueBundleWithinSessionAsync`.
   - Repeat calls to `POST /api/v1/license/master-activate` anchor cleanly to `expires_at_utc`, reject expired licenses with `403 LICENSE_SUSPENDED_OR_EXPIRED`, and never reset or extend the trial window.
3. **Gateway, CSP & Admin Dev Proxy Isolation**:
   - Updated `src/cloud/admin-portal/vite.config.ts` dev/preview `/api` proxy target from `5000` (client gateway) to `5500` (isolated admin gateway).
   - Removed external Google Fonts CDN links from `src/cloud/admin-portal/index.html` and eliminated CDN Tailwind scripts in both SPAs to satisfy Nginx CSP (`script-src 'self'; style-src 'self' 'unsafe-inline';`).
   - Updated `scripts/local-gateway.mjs` and `deploy/docker/nginx/default.conf` so Admin gateway proxies `/api/v1/public/*` (for catalog plans) and Customer Nginx proxies `/api/v1/webhooks/*`.

---

## 7. Verification, Build & Test Results

- **Full Solution Build (`dotnet build Pinnacle.sln -c Release -m:1 --nologo`)**: **Succeeded** — 0 Warnings, 0 Errors (all 19 projects including `Pinnacle.ControlPlane`, `Pinnacle.LocalQrHost`, `Pinnacle.OutletService`, `Pinnacle.Hal`, `Pinnacle.Data`, `Pinnacle.Ui.ViewModels`).
- **Full `.NET` Automated Test Suites (`dotnet test Pinnacle.sln --no-build -c Release -m:1 --nologo`) — 113 / 113 Passed**:
  - `Pinnacle.SecurityTests`: **69 / 69 passed** (includes new [PortalBillingAndBoundaryTests.cs](file:///c:/Users/DELL/Desktop/THE%20APP/PINNACLE/tests/security/Pinnacle.SecurityTests/PortalBillingAndBoundaryTests.cs), `AdminPortalIsolationTests`, `TenantIsolationTests`, `AdminBootstrapHttpSecurityTests`).
  - `Pinnacle.IntegrationTests`: **33 / 33 passed**.
  - `Pinnacle.HardwareSimTests`: **2 / 2 passed**.
  - `Pinnacle.WindowsViewModelsTests`: **4 / 4 passed**.
  - `Pinnacle.ChaosTests`: **5 / 5 passed**.
- **Governance Gate (`./tests/governance/Run-GovernanceGateTests.ps1`)**: **5 / 5 passed** (`GOVERNANCE GATE PASSED: 586 dependencies verified, 0 copyright/branding/secret/PCI/license violations`). Note: running standalone `scripts/verify-governance.ps1` after building desktop Windows targets locally flags pre-existing Windows App SDK NuGet metadata (`Microsoft.Web.WebView2`, `Microsoft.Windows.SDK.BuildTools`, `Microsoft.WindowsAppSDK`) whose `.nuspec` license types require file-based expressions rather than SPDX expressions on Windows builds.
- **Frontend Production Vite Builds**:
  - `src/cloud/client-portal`: `tsc && vite build` **Succeeded** (`41 modules transformed`, `✓ built in 1.45s`).
  - `src/cloud/admin-portal`: `tsc && vite build` **Succeeded** (`2261 modules transformed`, `✓ built in 4.70s`).
- **Live Local Gateway End-to-End Probe (`scripts/local-gateway.mjs` + live `Pinnacle.ControlPlane`)**:
  - Verified HTTP `200`, `X-Frame-Options: DENY`, right SPA document titles, and zero external CDN links across **all 27 client routes** (`:5100`) and **all 17 admin routes** (`:5600`).
  - Verified `/owner-dashboard` `302 -> /` redirect, `/api/v1/admin/*` returning `404` on client gateway, and live customer signup -> license draft -> free trial submit -> server billing order creation (`349900` minor INR) -> portal dashboard/pulse/outlets/payment-providers/billing/devices/downloads/support-tickets API calls (`200`/`201`). Synthetic test tenant cleaned up from PostgreSQL (`DELETE 1`).
- **Limitation Observed — Interactive Headless Chrome Verification**:
  - Invoking the `browser` subagent (`chrome_devtools` MCP) failed to connect (`Could not find DevToolsActivePort for chrome at C:\Users\DELL\AppData\Local\Google\Chrome\User Data\DevToolsActivePort (ENOENT)`). Therefore, while HTTP SPA delivery, API integration, and CSS responsive rules (`@media` breakpoints down to `390px`/`640px`/`960px`) were verified directly, live Chromium viewport rendering / visual pixel inspection requires launching Chrome with remote debugging enabled on a workstation.

---

## 8. Features Marked Requiring Future Backend Configuration / Work

- **Email / SMS OTP Delivery (`/verify`)**: Customer registration creates active owner credentials directly; automated OTP email/SMS challenge delivery requires an SMTP / SMS provider integration.
- **Public Pre-Sales Inquiry Inbox (`/contact`)**: Anonymous public contact submission requires a backend mailer/CRM relay; authenticated owners use `/portal/support` backed by `support_ticket_headers`.
- **Multi-Role Admin RBAC Management (`/admin-users`, `/roles`)**: Current database enforces a single `PlatformAdmin` super-operator tier; inviting delegated secondary staff roles requires an RBAC permissions table extension.
- **Tokenized Stored Card Vault (`/portal/billing`)**: Only masked gateway metadata and server-verified orders exist cleanly without storing raw PAN data.

---

## 9. Production Deployment Requirements

1. Apply migration `009_BillingSecurityAndPortalExtensions.sql` automatically via `ControlPlane` startup with `PINNACLE_PG_ADMIN_CONN` configured.
2. Configure live gateway webhook secrets in environment / secrets vault (`PaymentGateways:RAZORPAY:WebhookSecret` / `PINNACLE_PAY_RAZORPAY_WEBHOOK_SECRET`, `PaymentGateways:STRIPE:WebhookSecret` / `PINNACLE_PAY_STRIPE_WEBHOOK_SECRET`) before enabling live commercial auto-activation.
3. Build and deploy updated `src/cloud/client-portal/dist/` (public website `www.*` + portal `portal.*`), `src/cloud/admin-portal/dist/` (isolated admin `ops.*`), and `deploy/docker/nginx/default.conf`.
4. Ensure `PINNACLE_CONTROL_ED25519_PRIVATE_KEY_B64` (or key vault) is configured in production so Ed25519 signatures remain deterministic across container restarts.
