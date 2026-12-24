# PINNACLE Google Stitch UI Redesign & Backend Integration Report

> **Phase 9 Final Engineering Delivery Report**  
> Branch: `feat/stitch-ui-integration` (branched from `codex/pinnacle-production-readiness`)  
> Legal Entity: `PINNACLE Software Technologies Pvt. Ltd.`

---

## 1. Executive Summary

**Application A (PINNACLE Customer Website, Onboarding & Owner Portal)** in `src/cloud/client-portal/`, **Application B (PINNACLE Platform Operations Admin Console)** in `src/cloud/admin-portal/`, and **Application C (PINNACLE Local Counter POS, Kitchen Token Display, Mobile Guest QR & Native WebView2 Windows Desktop App)** in `src/guest-qr/`, `src/local-hub/Pinnacle.LocalQrHost/`, and `src/windows/Pinnacle.DesktopApp/` were redesigned through **Google Stitch MCP** and integrated cleanly with the existing ASP.NET Core 8 Control Plane (`src/cloud/Pinnacle.ControlPlane/`), PostgreSQL 16 `FORCE ROW LEVEL SECURITY` multi-tenant schema, Ed25519 offline licensing engine, auto-provisioned outlet database (`pinnacle_outlet`), and Local Outlet Hub architecture without rebuilding backend core systems or breaking POS workflows.

---

## 2. What Google Stitch Designed & Exported

Three isolated Stitch projects and design systems were generated via the connected Stitch MCP server and exported cleanly under `docs/design/` (outside application `src/` directories):

| Stitch Design Project | Project ID | Design System ID | Exported Assets |
| --- | --- | --- | --- |
| **A. PINNACLE Customer Website & Portal** | `projects/12221412524168844689` | `assets/16533728077156253602` | `docs/design/customer/screens/` (`01`–`16` HTML), `screenshots/` (6 PNGs), `design-tokens.json` |
| **B. PINNACLE Platform Operations Admin** | `projects/6212708206732762910` | `assets/2900897419316836369` | `docs/design/admin/screens/` (`01`–`12` HTML), `screenshots/` (6 PNGs), `design-tokens.json` |
| **C. PINNACLE Local POS, Token Display & Guest QR** | `projects/10180514553520975066` | `assets/594d20b6e73f4f94a94b498ad80b18c7` | `docs/design/local-pos/screens/` (`01`–`08` HTML), `screenshots/` (8 PNGs), `design-tokens.json` |

Full screenshot QA inspection and layout adjustments are documented in [DESIGN_REVIEW.md](file:///c:/Users/DELL/Desktop/THE%20APP/PINNACLE/docs/design/DESIGN_REVIEW.md) and API mappings across all three applications in [STITCH_UI_TO_API_MAPPING.md](file:///c:/Users/DELL/Desktop/THE%20APP/PINNACLE/docs/STITCH_UI_TO_API_MAPPING.md).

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

### 3C. Application C — Local Counter POS, Token Display, Guest QR & Native Desktop App (`src/guest-qr/` + `src/windows/Pinnacle.DesktopApp/`)

- **Native Windows WebView2 Desktop Shell (`src/windows/Pinnacle.DesktopApp/`)**:
  - `MainWindow.xaml` & `MainWindow.xaml.cs` embed `Microsoft.Web.WebView2` (`PosWebView`) using `%LOCALAPPDATA%\PINNACLE\WebView2Cache`, auto-supplying `?desktopPin=` on loopback startup (immediately scrubbed via `window.history.replaceState`), hosting a 2nd-screen WebView2 `TokenDisplayWindow` (`TokenDisplayWindow.xaml/.cs`), Cloud Portal launcher, Sync, and Hub & LAN Settings panel.
  - `LocalHubRuntimeManager.cs` resolves `PINNACLE_PG_ADMIN_CONN` and auto-provisioned `PINNACLE_OUTLET_PG_CONN` into `Pinnacle.OutletService.exe` and `Pinnacle.LocalQrHost.exe`.
  - Packaged via `src/windows/Pinnacle.DesktopInstaller/` (`PINNACLE-Desktop-Setup.exe`) + portable ZIP for clean single-file customer installation.
- **Stitch Local POS Web UI (`src/guest-qr/src/`)**:
  - Persistent **12-module Left Rail** with React `PanelErrorBoundary` isolation, `posLicense ?? license` sync readout, and `Lock Staff` operator logout (`PosAndLicenseView.tsx`):
    1. `Counter Billing` (`PosAdaptiveRegister.tsx`: `+ Add Dish`, `Seed Starter Dishes & Pack`, `Recent Bills / Print` + Audited Credit Note `POST /api/local-pos/orders/credit-note`, Pay-First QSR Atomic Instant Token `POST /api/local-pos/orders/pay-first-checkout`, live table picker, `CASH`/`UPI`/`CARD`/`SPLIT_50_50`/`KHATA` settlement, and `@media print` GST Tax Invoice modal).
    2. `Floor & Tables` (`PosFloorWaitlistSandboxPanel.tsx`: interactive dining floor plan, Transfer Running Table `POST /api/local-pos/floor/transfer-table`, Kitchen Expo with defensive `exD.board ?? []`, Waitlist, Sandbox Mode, Attendance, and Feature Self-Toggles).
    3. `KOT & Token Display` (`TokenDisplayBoardView.tsx` over SSE `/api/local-pos/tokens/stream`).
    4. `Menu & CSV Studio` (`MenuStudioView.tsx`: single-dish CRUD, two-step CSV dry-run/commit/undo, combos, happy hour schedules, and channel markups).
    5. `Day-End & Khata` (`PosDayEndKhataPanel.tsx`: register shift open/blind-close, petty cash vouchers, DPDP-masked Khata ledger, Tally/Zoho/GSTR-1 exports).
    6. `Inventory & POs` (`PosStockCountPanel.tsx` + `PosBackOfficePanel.tsx`: stock count & AvT variance, Owner Pulse KPIs `netSalesMinor`/`highVoidCount`/`lowStockAlerts.length`, Purchase Order GRN Receive, Prep Recipes create/produce, and Inter-Outlet Transfers create/dispatch/receive).
    7. `Printers & Staff` (`PosPrintersPanel.tsx`: LAN thermal printers, station routes, PIN/NFC operator enrollment & payroll CSV export).
    8. `Reports & AI Forecast` (`PosReportsAndAnalyticsPanel.tsx`: executive pulse KPIs, Kasavana-Smith Menu Engineering with `unitContributionMinor` & mapped `Star`/`Plowhorse`/`Puzzle`/`Dog` quadrants, offline zero-PII 7-day prep/PO/staffing forecast, tip pool distribution, rider COD cash settlement, and fraud anomaly scan).
    9. `Aggregators & CRM` (`PosAggregatorsCrmPanel.tsx`: Swiggy/Zomato/ONDC aggregator gateway enablement, busy mode, SKU mapping, webhook order simulation, SKU resolution, rider pickup OTP verification, DPDP-masked CRM customers/loyalty/consent/erasure, and coupon promotions engine).
    10. `Hospitality Verticals` (`PosVerticalsPanel.tsx`: Bakery pre-orders `BOOKED -> IN_PREP -> READY -> FULFILLED` & scale barcode weight parser, Bar open-tabs + shift warning + 750ml liquor dip variance, Cloud Kitchen virtual brand mapping & checkout, Food Court stall mapping & checkout, Catering BEO demand preview & completion, and Gift Cards `gcJ.cards ?? []` / 20-Meal Mess Packs).
    11. `Data, Import & Backup` (`PosDataOpsPanel.tsx`: payment webhook simulator & replay-guarded history, WhatsApp logs & Direct Web orders, Central Commissary replenishment indents, staged legacy CSV dry-run/commit/rollback importer, and AES-GCM encrypted `.pncbak` snapshots).
    12. `License & LAN Hub` (`PosAndLicenseView.tsx`: Ed25519 license activation/sync, Store Mode preset switcher, and diagnostic telemetry).
  - Authenticated file download helper (`src/guest-qr/src/posHelpers.ts` -> `downloadAuthenticatedPosFile`) attaches operator auth headers via `fetch` + Blob for TallyPrime XML, Zoho CSV, Shift Recon CSV, Payroll CSV, and Menu CSV exports.
  - Mobile-first 390px Guest QR ordering (`App.tsx` `/guest/` with guarded `demo-session`, live `GET /api/guest/{id}/ebill`, and real `POST /api/guest/{id}/feedback`), Direct Web Order (`/direct-order/` via `GET /api/direct-order/menu`), and Android Companion Installer (`InstallAppsView.tsx` routing cloud downloads cleanly to `${cloudPortalUrl}/portal/downloads`), built with `base: "/"` in `src/guest-qr/vite.config.ts` so nested routes resolve `/assets/*` cleanly without 404s.

---

## 4. Complete Route Maps

### Customer Application (`src/cloud/client-portal/` — Port `:5000`/`:80/:443/:8443`)

- **Public**: `/`, `/features`, `/features/pos`, `/features/inventory`, `/features/billing`, `/features/multi-outlet`, `/integrations`, `/pricing`, `/about`, `/contact`, `/faq`, `/login`, `/signup`, `/verify`, `/signup-success` (15 routes; `/owner-dashboard` 302-redirects to `/portal/dashboard`).
- **Protected (`TenantOwner` JWT)**: `/portal/onboarding`, `/portal/dashboard`, `/portal/restaurant`, `/portal/outlets`, `/portal/subscription`, `/portal/billing`, `/portal/invoices`, `/portal/licenses`, `/portal/devices`, `/portal/downloads`, `/portal/settings`, `/portal/support` (12 routes).

### Admin Console (`src/cloud/admin-portal/` — Isolated Port `:5500`/`:8543`)

- **Auth**: `/login`, `/mfa`
- **Protected (`PlatformAdmin` JWT + IP Allowlist + Non-`public-client` Zone)**: `/dashboard`, `/tenants`, `/tenants/:id`, `/subscriptions`, `/licenses`, `/plans`, `/payments`, `/releases`, `/devices`, `/audit-logs`, `/admin-users`, `/roles`, `/settings`, `/support`, `/system-health` (17 routes total; note `/system-health` avoids colliding with the backend `/health` liveness probe).

### Local Counter Hub & Desktop App (`src/guest-qr/` served by `Pinnacle.LocalQrHost` — Port `:5080`)

- `/local-pos/` (12-module Counter POS Hub & License Console), `/local-pos/token-display` (Kitchen & Customer Token Display Board), `/menu-studio/` (Owner Menu Studio), `/guest/` (Mobile 390px Guest QR Ordering), `/direct-order/` (Direct Delivery/Takeaway Checkout), `/?view=apps` / `/install-apps/` (LAN Pairing & Companion App Directory).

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
- **ControlPlane License Expiry Sync (`SaasPlatformFlowEndpoints.cs`, `LocalLicenseAndSyncEngine.cs`)**: Added `validUntilUtc` propagation in `/api/v1/license/master-activate` and local persistence across both activation and `/api/outlet/license/sync-now`.
- **Local Hub Auto-PostgreSQL, Phase 4/5 Endpoints & SQL/Static Fixes (`src/local-hub/Pinnacle.LocalQrHost/` & `src/local-hub/Pinnacle.Data/`)**:
  - `OutletPostgresProvisioner.cs` + `Program.cs`: Resolves `PINNACLE_OUTLET_PG_CONN` or derives & creates `Database=pinnacle_outlet` from `PINNACLE_PG_ADMIN_CONN` (unless `PINNACLE_DISABLE_AUTO_OUTLET_PG=true`) and runs `OutletSchemaBootstrapper.ApplyAllOutletMigrationsAsync`; added `/guest` and `/install-apps` `UseStaticFiles` mounts alongside `/local-pos`, `/menu-studio`, and `/direct-order`.
  - `GuestQrHostEngine.cs` + `Program.cs`: Added single-dish CRUD (`POST /api/outlet/menu/items`, `DELETE /api/outlet/menu/items/{itemId:guid}`) and 10-dish hospitality starter pack (`POST /api/outlet/menu/seed-starter`).
  - `LocalPosPhase1Endpoints.cs`, `LocalPosPhase2And3Endpoints.cs`, `LocalPosVerticalEndpoints.cs`: Added `GET /api/local-pos/status` diagnostics (`pgConfigured`, `pgError`, `validUntilUtc`, `lastCloudSyncUtc`), `POST /api/local-pos/starter-pack`, `GET /api/local-pos/orders/recent`, `POST /api/local-pos/floor/tables`, `POST /api/local-pos/khata/customers`, idempotent `POST /api/local-pos/inventory/stock-items`, `GET /api/local-pos/bar/tabs`, `GET /api/local-pos/catering/events`, transactional `pos_orders` + `public.payments` / Khata posting, and fixed untyped `DBNull.Value` parameters (`NpgsqlDbType.Text` in `BakeryPreorderAndScaleService.cs` and `NpgsqlDbType.Uuid` in `PettyCashService.cs`, eliminating PG `42P18` errors).
  - `LocalPosPhase4And5Endpoints.cs` (`MapPhase4And5Routes`): Added `POST /api/local-pos/orders/credit-note`, `POST /api/local-pos/floor/transfer-table`, `GET /api/local-pos/reports/executive-summary`, `POST /api/local-pos/reports/{tip-pool|rider-cod|scan-anomalies}`, `GET/POST /api/local-pos/aggregators/{overview|config|busy-mode|sku-map|orders/{id}/resolve|verify-rider-otp|simulate-order}`, `GET/POST /api/local-pos/crm/{lookup|customers|loyalty/earn|loyalty/redeem|consent|erase/{id}}`, `GET/POST /api/local-pos/promotions`, `GET/POST /api/local-pos/commissary/{overview|indents}`, `POST /api/local-pos/importer/{dry-run|commit/{id}|rollback/{id}}`, and `GET/POST /api/local-pos/backups{/create}` (using valid `o.created_at_utc` and `tip_pool_distributions.created_at_utc` schema columns).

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

- **Full Solution Build (`dotnet build PINNACLE.sln -c Release --disable-build-servers -m:1`)**: **Succeeded** — **0 Warning(s), 0 Error(s)** across all 19 projects (`Pinnacle.ControlPlane`, `Pinnacle.EdgeRelay`, `Pinnacle.LocalQrHost`, `Pinnacle.OutletService`, `Pinnacle.Data`, `Pinnacle.Hal`, `Pinnacle.Media`, `Pinnacle.Ui.ViewModels`, and all test projects).
- **Full `.NET` Automated Test Suites (run sequentially post-final-code-edit — `dotnet test <project> -c Release --no-build`) — 121 / 121 Passed, 0 Failed, 0 Skipped**:
  - `Pinnacle.WindowsViewModelsTests`: **8 / 8 passed** (`DesktopLauncherConfigTests` + `WindowsViewModelsTests` enforcing role isolation, mTLS HTTPS, and `Pinnacle.DesktopApp` loopback WebView2 scope).
  - `Pinnacle.ChaosTests`: **8 / 8 passed** (includes [LocalPosStarterAndMenuTests.cs](file:///C:/Users/DELL/Desktop/THE%20APP/PINNACLE/tests/chaos/Pinnacle.ChaosTests/LocalPosStarterAndMenuTests.cs) verifying `OutletPostgresProvisioner`, `seed-starter`, Owner-scoped single-dish create/update/delete, root `/assets/` SPA bundle paths, and isolated PG checks for `bakery/preorders`, `petty-cash`, `gift-cards`, `reports/executive-summary`, `aggregators/overview`, `crm/lookup`, `promotions`, `commissary/overview`, and `backups/create`).
  - `Pinnacle.HardwareSimTests`: **2 / 2 passed**.
  - `Pinnacle.SecurityTests`: **70 / 70 passed** (includes [PortalBillingAndBoundaryTests.cs](file:///C:/Users/DELL/Desktop/THE%20APP/PINNACLE/tests/security/Pinnacle.SecurityTests/PortalBillingAndBoundaryTests.cs), `AdminPortalIsolationTests`, `TenantIsolationTests`, `AdminBootstrapHttpSecurityTests`, `StaffAuthHttpSecurityTests`).
  - `Pinnacle.IntegrationTests`: **33 / 33 passed**.
- **Governance Gate & Dependency Compliance**:
  - `tests/governance/Run-GovernanceGateTests.ps1`: **5 / 5 passed** (`ALL GOVERNANCE POSITIVE & NEGATIVE GATE TESTS PASSED (5/5)`).
  - `scripts/verify-governance.ps1`: **GOVERNANCE GATE PASSED: 606 dependencies verified, 0 copyright/branding/secret/PCI/license violations** ([pinnacle-sbom.cdx.json](file:///C:/Users/DELL/Desktop/THE%20APP/PINNACLE/sbom/pinnacle-sbom.cdx.json)).
- **Frontend & Single-File Windows Installer Packaging (`scripts/Build-DesktopInstaller.ps1` + Vite builds)**:
  - `src/cloud/client-portal`: `tsc && vite build` **Succeeded** (`41 modules transformed`, `3.86s`).
  - `src/cloud/admin-portal`: `tsc && vite build` **Succeeded** (`2261 modules transformed`, `11.96s`).
  - `src/guest-qr`: `tsc && vite build` **Succeeded** (`47 modules transformed`, `3.94s`).
  - `Pinnacle.DesktopApp` (`PinnacleDesktop.exe`) + `PINNACLE-Desktop-Setup.exe` (`240975797 bytes, sha256=07ee8290f566287930252d5e2568ffec3954153fcc4c4097f50ac38589cee46a`) built cleanly and installed silently (`--silent --no-launch`, exit code `0`).
- **Standalone Live Host & Edge CDP E2E Verification (`C:\Users\DELL\Desktop\THE APP\PINNACLE-Live-Host` + `PinnacleDesktop.exe`)**:
  - Verified live APIs via `verify-live.ps1`: Cloud `/api/v1/public/plans` (`5` variants) & `/owner-dashboard` `302 -> /portal/dashboard`, `GET /api/local-pos/status` (`pgConfigured: true`, `validUntilUtc: 2027-01-07T09:00:48.404197+00:00`), `POST /api/local-pos/starter-pack`, `POST /api/outlet/menu/seed-starter`, single-dish CRUD & delete, table creation (`V-01`), Khata account enrollment, idempotent stock item (`ING-LIVE-1`), `CASH` + `KHATA` KOT & invoice (`INV-000010`, `INV-000011`), `orders/recent`, `bakery/preorders` (`200 OK`), `petty-cash` (`200 OK`), `reports/executive-summary` (`execNetMinor=687230`), `orders/pay-first-checkout` (`200 OK`), `reports/scan-anomalies` (`200 OK`, `count=0`), `backups/create` (`pinnacle-outlet-20261224-122957.pncbak`), `bar/tabs`, `catering/events`, and all 5 authenticated file exports (`200 OK`).
  - Verified **31 live browser routes/tabs via Headless Microsoft Edge CDP** (`--disable-extensions`): all 12 Local POS Left-Rail tabs (`Counter Billing`, `Floor & Tables`, `KOT & Token Display`, `Menu & CSV Studio`, `Day-End & Khata`, `Inventory & POs`, `Printers & Staff`, `Reports & AI Forecast`, `Aggregators & CRM`, `Hospitality Verticals`, `Data, Import & Backup`, `License & LAN Hub`), all 6 Hospitality Verticals (`Bakery & Weight Scale`, `Bar Tabs & Liquor ml`, `Cloud Kitchen Brands`, `Food Court Stalls`, `Catering Events & BEO`, `Gift Cards & Mess Packs`), `/local-pos/token-display`, `/guest/` (`390x844` mobile layout + item `+ Add` + `Save Rating` feedback submit), `/direct-order/`, `/install-apps/`, Customer Website (`/`, `/pricing`, `/features`, `/integrations`), Customer Auth Gate (`/portal/dashboard`), full authenticated Customer Signup -> `/portal/onboarding` -> `/portal/dashboard` -> `/portal/{restaurant|subscription|licenses|downloads|settings}` (with synthetic test tenant cleanly deleted from `pinnacle_control`, leaving only `BAHUBALI`), and isolated Admin Auth Gate (`:5500/`). Every route passed with zero blank screens, zero JS exceptions, zero horizontal overflow, and zero unexpected HTTP >= 400 responses.
  - Visually inspected native desktop window screenshot [22-native-desktop-webview2-pos.png](file:///C:/Users/DELL/.gemini/antigravity/brain/1c68c750-6fc1-47d2-a8ef-4ec3c08f2674/screenshots/live/22-native-desktop-webview2-pos.png) (`1386 x 788`) and live CDP captures (`28-pos-counter-fixed.png`, `29-pos-reports-ai.png`, `30-pos-aggregators-crm.png`, `31-pos-dataops-backup.png`, `32-guest-qr-mobile-390.png`) confirming `₹250.25` Margin/Unit, `Star` badge, live KPI cards, encrypted backup list, and 390px mobile responsiveness.
- **Note on Interactive Browser Tool**:
  - Invoking the `browser` subagent (`chrome_devtools` MCP) could not attach because the workstation Chrome instance does not have `DevToolsActivePort` enabled (`chrome://inspect/#remote-debugging`); full DOM, console, network, click-through, and screenshot E2E verification was executed directly via Headless Microsoft Edge CDP alongside the live `PinnacleDesktop.exe` WebView2 shell.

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
