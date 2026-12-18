# PINNACLE Repository Inspection Report (Phase 1)

**Date:** 2026-12-19  
**Repository:** `https://github.com/sosthikreddy/PINNACLE.git`  
**Active Branch Observed:** `codex/pinnacle-production-readiness`  
**Latest Commit Observed During Inspection:** `0f8640b` (`security(p0): harden network boundaries, docker ports, nginx gateway, CORS and rate limiting (phase 3)`)

---

## 1. Git Branch & Working Tree State

During Phase 1 inspection, `git status` and `git log` showed active, ongoing concurrent work on `codex/pinnacle-production-readiness`:
- At the start of inspection, `HEAD` was `6f4eb10` with uncommitted P0-04 changes (`deploy/docker/`, `Pinnacle.ControlPlane`, `Pinnacle.EdgeRelay`, `Pinnacle.LocalQrHost`, `Pinnacle.OutletService`, `Pinnacle.Security/Network`, `Pinnacle.SecurityTests`).
- Minutes later, `0f8640b` was committed externally, and new uncommitted P1-01/P1-02 modifications appeared in `deploy/docker/docker-compose.yml`, `src/local-hub/Pinnacle.OutletService/`, `src/shared/Pinnacle.Security/Certificates/`, and `tests/security/Pinnacle.SecurityTests/PersistentCaAndDeviceTrustTests.cs`.
- **Safety Decision:** No existing uncommitted work was modified, reverted, or overwritten. Because another local process was actively staging/committing on `codex/pinnacle-production-readiness` inside the same working directory, switching `HEAD` with `git checkout -b` during Phase 1 was deferred until safe or isolated.

---

## 2. Verified Solution & Workspace Architecture

### 2.1 Backend & Local Services (`Pinnacle.sln`, .NET 8.0.428)
- `src/cloud/Pinnacle.ControlPlane/` — ASP.NET Core 8 Minimal APIs (`Program.cs`, `Endpoints/SaasPlatformFlowEndpoints.cs`, `Endpoints/SaaSLicensingAndCloudOwnerEndpoints.cs`, `Endpoints/StoreProfileConfigEndpoints.cs`), `Auth/` (`ControlPlaneJwtService`, `PlatformAdminAuthenticator`, `SignedDownloadTokenService`), `Data/` (`TenantDbSessionFactory`, `ControlPlaneMigrator`), and `Migrations/` (`001`–`007`).
- `src/cloud/Pinnacle.EdgeRelay/` — Ephemeral zero-retention relay for opt-in remote guest QR envelopes.
- `src/cloud/Pinnacle.SyncVault/` — Opt-in Mode B/C/D sync vault (`001_SyncVaultRls.sql`).
- `src/cloud/Pinnacle.SupportBroker/` — Time-boxed (15/30/60 min) zero-trust support grant engine (`ZeroTrustSupportBrokerService`).
- `src/local-hub/Pinnacle.OutletService/` — Local restaurant hub with gRPC mTLS, Private CA, and device trust.
- `src/local-hub/Pinnacle.LocalQrHost/` — Local LAN POS / Menu Studio / Guest QR web host (`LocalLicenseAndSyncEngine.cs` polls `/api/v1/license/lease-check` and pushes to `/api/v1/owner/cloud/sync`).
- `src/local-hub/Pinnacle.Data/`, `Pinnacle.Hal/`, `Pinnacle.Media/` — Outlet PostgreSQL migrations (`001`–`025`), POS engines, HAL drivers, and image pipeline.
- `src/shared/Pinnacle.Domain/`, `Pinnacle.Security/`, `Pinnacle.Contracts/` — Shared enums, compliance validators (`SignupComplianceValidator`), store presets (`StoreProfilePresetCatalog`), Ed25519 licensing, webhook signature validation, and `NetworkBoundaryPolicy`.

### 2.2 Frontend Applications (Node.js v20.20.2 / npm 10.8.2)
1. **Customer Website + Portal (`src/cloud/client-portal/`)**
   - **Stack:** React `^18.3.1`, TypeScript `^5.6.3`, Vite `^5.4.11`. Zero external routing or UI libraries installed.
   - **Components:** `App.tsx`, `AuthView.tsx`, `LandingPitchView.tsx`, `LicenseWizardView.tsx`, `SoftwareDownloadsView.tsx`, `types.ts`, `theme.css`.
   - **Routing:** State-based tabs (`"home" | "auth" | "apply" | "downloads"`) without URL routing.
   - **Observed UI Defect:** `App.tsx` and child components use `.topbar`, `.glass-card`, `.nav-pill`, `.btn`, `.pill`, `.field`, `.alert`, whereas `src/theme.css` defines `.pnc-topbar`, `.pnc-card`, `.pnc-pill`, `.pnc-btn`, `.pnc-badge`, `.pnc-input`, `.pnc-toast` — leaving almost the entire customer UI unstyled.
   - **Gateway:** `nginx/default.conf` (`app.*`, `:5000`/`:8443`) and `scripts/local-gateway.mjs` (`127.0.0.1:5000`) serve `dist/` with SPA fallback `index.html`, proxy `/api/v1/*` with `X-Pinnacle-Zone: public-client`, and explicitly return `404` on `/api/v1/admin/*`.

2. **Platform Admin Console (`src/cloud/admin-portal/`)**
   - **Stack:** React `^18.3.1`, TypeScript `^5.6.3`, Vite `^5.4.11`, `lucide-react` `^1.94.0`.
   - **Components:** `App.tsx`, `AdminAuthGate.tsx`, `Sidebar.tsx`, `LicenseQueueView.tsx`, `LicenseRequestCard.tsx`, `TenantsView.tsx`, `TenantEditors.tsx`, `TenantUsage.tsx`, `ReleasesView.tsx`, `PolicyView.tsx`, `api.ts`, `types.ts`, `ui.tsx`, `theme.css`.
   - **Routing:** State-based tabs (`"queue" | "tenants" | "releases" | "policy"`) without URL routing.
   - **Observed Config Defect:** `admin-portal/vite.config.ts` proxies `/api` to `http://127.0.0.1:5000` (the public Client Gateway, which blocks `/api/v1/admin/*` with `404`) rather than the Isolated Admin Gateway (`5500`) or Control Plane (`5050`). Also `index.html` loads Google Fonts CDN stylesheets, which conflicts with the strict Nginx CSP `style-src 'self' 'unsafe-inline'` in `deploy/docker/nginx/default.conf`.

3. **Local Guest QR & POS SPA (`src/guest-qr/`)**
   - React `^18.3.1` + TypeScript + Vite; served via `LocalQrHost`. Not part of Control Plane redesign, must remain intact.

---

## 3. Security, Tenant Isolation & Licensing Architecture

### 3.1 Authentication & Zone Separation
- **Customer JWT (`ControlPlaneJwtService.IssueTenantOwnerToken`):** ECDSA P-256 (`ES256`), `iss = https://control.pinnacle-hospitality.local`, `aud = pinnacle-tenant-owner`, claims `tenant_id`, `outlet_id`, `jurisdiction_pack_id`, `role = Owner`, default lifetime 4h (12h on login/register). Satisfies `"TenantOwner"` policy.
- **Admin JWT (`ControlPlaneJwtService.IssuePlatformAdminToken`):** `aud = pinnacle-platform-admin`, claims `sub`, `unique_name`, `role = PlatformAdmin`, lifetime `session_timeout_minutes` (default 20m). Satisfies `"PlatformAdmin"` policy.
- **Admin Isolation:**
  - `Program.cs` middleware rejects `/api/v1/admin/*` with `404` when `X-Pinnacle-Zone: public-client` or `LocalPort == 5000`, and enforces `IsAdminIpAllowed` (fail-closed when empty in Production; loopback/TestServer in non-Production; `PINNACLE_TRUSTED_PROXIES`-gated forwarded IP headers).
  - Admin accounts live in `control_admin.platform_admins`, from which `pinnacle_app_runtime` is explicitly `REVOKE ALL`ed.
  - First-admin bootstrap (`/api/v1/admin/auth/bootstrap`) enforces a >=24-char deployment secret (`PINNACLE_ADMIN_BOOTSTRAP_SECRET`), serializable advisory lock + single-bootstrap DB index (`007`), strong 12-char mixed complexity password, and mandatory TOTP MFA.

### 3.2 PostgreSQL Tenant Isolation (RLS)
- `TenantDbSessionFactory` opens connections via `pinnacle_app_runtime` (`NOSUPERUSER NOBYPASSRLS`) and runs `SELECT set_config('app.current_tenant_id', @tid, true);` inside the transaction.
- All tenant tables (`tenants`, `outlets`, `outlet_payment_configs`, `outlet_aggregator_configs`, `entitlement_bundles`, `device_certificates_meta`, `license_heartbeats`, `support_ticket_headers`, `tenant_owner_accounts`, `cloud_outlet_live_status`, `cloud_synced_order_ledger`, `license_requests`, `cloud_owner_pulse_metrics`, `cloud_remote_approval_queue`, `store_profile_config`, `store_profile_audit_logs`) have `ENABLE` and `FORCE ROW LEVEL SECURITY`.
- **Zero restaurant operational data** (POS bills, menus, customers, attendance, Khata) is stored in `Pinnacle.ControlPlane`.

### 3.3 Critical Security & Workflow Findings in Existing Control Plane
1. **Paid Subscription Payment Bypass (`SaasPlatformFlowEndpoints.cs:572-676`):**
   - `POST /api/v1/client/license-request/submit` accepts `PaymentAmountMinor` and `PaymentReference` from the browser (or auto-generates a synthetic reference if omitted) and immediately sets `payment_status = 'PAID'`.
   - When `approval_mode = 'AUTO'` and `auto_approve_paid = TRUE`, a browser can obtain a 365-day Ed25519 commercial license bundle with zero provider order creation, signature check, or webhook confirmation.
   - **Action Required:** Paid checkout must never trust browser-submitted amounts or mark `PAID` without server-side order creation + verified provider signature/webhook (with idempotency and out-of-order protection), OR paid checkout must be disabled/gated behind unverified/pending payment states until verified webhooks are integrated.
2. **Free Trial Activation vs. Entitlement Expiration Mismatch (`SaasPlatformFlowEndpoints.cs:662, 1148, 1505, 1551`):**
   - Approving a `FREE_TRIAL` immediately calls `IssueBundleWithinSessionAsync(..., validDays = trialDays, ...)` at **approval time** (`valid_until_utc = approval + 14 days`), whereas `license_requests.activated_at_utc` and `expires_at_utc` remain `NULL` until `POST /api/v1/license/master-activate` sets `activated_at_utc = NOW()` and `expires_at_utc = NOW() + 14 days` and mints a second bundle.
   - Calling `GET /api/v1/owner/cloud/activation-kit` prior to `master-activate` yields the approval-time bundle, and re-calling `master-activate` resets the minted bundle `valid_until_utc` to `NOW() + trialDays` instead of anchoring consistently to `license_requests.expires_at_utc`.
   - **Action Required:** Do not claim "trial starts at first local activation" unless backend entitlement issuance is anchored consistently at activation (or align bundle expiration with `expires_at_utc`).

---

## 4. Existing Control Plane API Surface Inventory

### Public & Catalog Endpoints
- `GET /health`
- `GET /api/v1/public/plans`
- `GET /api/v1/catalog/jurisdictions`
- `GET /api/v1/catalog/payment-providers?jurisdictionPackId=`
- `GET /api/v1/catalog/aggregators?jurisdictionPackId=`
- `GET /api/v1/catalog/pos-profiles`
- `GET /api/v1/catalog/business-profiles`

### Client & Tenant Owner Endpoints (`TenantOwner` JWT unless auth/activate)
- `POST /api/v1/onboarding/signup` (public tenant+outlet onboarding; no `tenant_owner_accounts` user created)
- `POST /api/v1/client/auth/register` (creates `tenants`, `outlets`, and `tenant_owner_accounts` `RESTAURANT_OWNER` user)
- `POST /api/v1/client/auth/login` (email/username + password login)
- `POST /api/v1/owner/auth/login` (legacy owner login returning `brandName`/`displayName`)
- `GET /api/v1/client/license-request`
- `POST /api/v1/client/license-request` (save/update POS requirements draft -> `PENDING_PAYMENT`)
- `POST /api/v1/client/license-request/submit` (submit trial or payment)
- `GET /api/v1/client/software-downloads` (returns gated signed download URLs for active artifacts)
- `GET|HEAD /api/v1/downloads/file/{artifactId}?tid=&rid=&exp=&sig=` (HMAC-verified binary download)
- `GET /api/v1/tenants/me/outlets`
- `GET /api/v1/tenants/me/outlets/{outletId}`
- `POST /api/v1/tenants/me/outlets/{outletId}/payment-providers`
- `GET /api/v1/owner/cloud/activation-kit`
- `GET /api/v1/owner/cloud/dashboard`
- `POST /api/v1/owner/cloud/sync`
- `GET /api/v1/owner/cloud/pulse`
- `POST /api/v1/owner/cloud/pulse-sync`
- `POST /api/v1/owner/cloud/remote-approvals/{approvalId}/resolve`
- `POST /api/v1/heartbeats`
- `POST /api/v1/license/master-activate` (public credential + license key activation from local hub)
- `POST /api/v1/license/lease-check` (TenantOwner JWT lease check from local hub)

### Isolated Platform Admin Endpoints (`PlatformAdmin` JWT + IP Allowlist + Non-Public Zone)
- `GET /api/v1/admin/auth/bootstrap-status`
- `POST /api/v1/admin/auth/bootstrap`
- `POST /api/v1/admin/auth/login`
- `GET /api/v1/admin/settings`
- `PUT /api/v1/admin/settings`
- `GET /api/v1/admin/license-requests`
- `POST /api/v1/admin/license-requests/{requestId}/approve`
- `POST /api/v1/admin/license-requests/{requestId}/reject`
- `POST /api/v1/admin/license-requests/{requestId}/suspend`
- `POST /api/v1/admin/license-requests/{requestId}/restore`
- `GET /api/v1/admin/tenants`
- `POST /api/v1/admin/tenants/{tenantId}/outlets`
- `POST /api/v1/admin/tenants/{tenantId}/revoke`
- `POST /api/v1/admin/tenants/{tenantId}/restore`
- `PUT /api/v1/admin/tenants/{tenantId}/modules`
- `POST /api/v1/admin/tenants/{tenantId}/owner-account`
- `GET /api/v1/admin/tenants/{tenantId}/activation-kit`
- `GET /api/v1/admin/outlets/{outletId}/store-profile`
- `PUT /api/v1/admin/outlets/{outletId}/store-profile`
- `GET /api/v1/admin/heartbeats`
- `GET /api/v1/admin/tenant-usage?days=`
- `GET /api/v1/admin/software-releases`
- `PUT /api/v1/admin/software-releases/{artifactId}`
- `GET /api/v1/admin/releases`
- `POST /api/v1/admin/releases`
- `POST /api/v1/admin/payment-providers`

### Missing Backend Functionality Relative to Requested Portal Screens
Currently **NOT implemented** in `Pinnacle.ControlPlane`:
- Email/phone OTP verification (`POST /verify`) and password reset / change password / account security settings.
- Customer self-service restaurant profile editing (`PUT /tenants/me`), self-service branch outlet creation/editing, plan upgrade/downgrade after activation, billing history / invoice PDF generation, payment method vault, device certificates listing/revocation (`device_certificates_meta` table exists in `001` but has no Control Plane endpoints!), and support ticket CRUD (`support_ticket_headers` table exists in `001` but has no Control Plane endpoints!).
- Admin endpoints for: multi-admin user CRUD, roles & RBAC permissions management, dedicated platform audit log viewer, payment transactions / webhook ledger viewer, trial extension/conversion actions, platform-wide support ticket management, and device trust management across tenants.

---

## 5. Documentation vs. Implementation Verification

- `README.md` omits `src/cloud/client-portal` and `src/guest-qr` from the repository layout list.
- `docs/feature-status.md` accurately marks `0.6` (`admin-portal` skeleton) and Phases 0–5 as `VERIFIED_END_TO_END`, while `admin-portal` actually contains a newer `v0/admin-portal-redesign` implementation with `lucide-react` and fleet heartbeat charts.
- `docs/PRODUCTION_READINESS_REMEDIATION.md` documents P0-01 through P0-04 (`TESTED`) and open P1–P3 items.
- **Baseline Verification (Read-Only Checks):**
  - `dotnet build Pinnacle.sln -c Release -m:1`: **0 Warnings, 0 Errors**.
  - `src/cloud/client-portal`: `npm run build` (`tsc && vite build`) **succeeded** (`1.05s`).
  - `src/cloud/admin-portal`: `npm run build` (`tsc && vite build`) **succeeded** (`3.76s`).
  - `./scripts/verify-governance.ps1`: **PASSED** (`536` dependencies verified, `0` copyright/branding/secret/PCI/license violations).
  - Local Windows PostgreSQL 16 service (`postgresql-x64-16`) is **Running** with `PINNACLE_PG_ADMIN_CONN` and `PINNACLE_PG_APP_CONN` configured.
