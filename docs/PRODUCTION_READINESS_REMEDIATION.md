# PINNACLE Production Readiness Remediation Tracker

**Branch:** `codex/pinnacle-production-readiness`  
**Baseline Commit (`main`):** `b0c3cd17f6284bb3035b2fac4df179afeaafec74`  
**Updated:** 2026-12-19

---

## Phase 0 Baseline Report

### A. Verified Passing at Baseline
- `.NET 8 Solution (Pinnacle.sln)`: Built with 0 Warnings, 0 Errors after archiving two untracked pre-merge duplicate backup files (`RecoveryKitManager.cs`, `ShamirSecretSharing.cs`) that conflicted with tracked commit `0e99673` (`RecoveryKitAndShamir.cs`) to `%LOCALAPPDATA%\PINNACLE\pre-merge-untracked-backups\`.
  - `Pinnacle.SecurityTests`: 56/56 Passed
  - `Pinnacle.IntegrationTests`: 32/32 Passed (PostgreSQL 16)
  - `Pinnacle.HardwareSimTests`: 2/2 Passed
  - `Pinnacle.WindowsViewModelsTests`: 4/4 Passed
  - `Pinnacle.ChaosTests`: 5/5 Passed
- `Android (src/android)`: `gradle projects testDebugUnitTest --no-daemon` — `BUILD SUCCESSFUL` across all 8 modules.
- `Web SPAs`: `tsc && vite build` succeeded cleanly for `src/cloud/admin-portal`, `src/cloud/client-portal`, and `src/guest-qr`.
- `Governance Gate`: `scripts/verify-governance.ps1` passed cleanly (`532` dependencies verified at bundle build).

### B. Environmental Failures at Baseline
- `src/windows/Pinnacle.Windows.sln` (`WinUI 3`): Fails locally with `MSB4062` (`Microsoft.Build.Packaging.Pri.Tasks.ExpandPriContent` / `Microsoft.Build.AppxPackage.dll` not present in standalone `.NET 8` SDK without Visual Studio 2022 AppxPackage Build Tools).
- CI workflow `.github/workflows/ci-governance-and-build.yml`: Uses Linux `services: postgres` inside `runs-on: windows-latest` (`dotnet-build-and-test`) and invokes CLI `dotnet build` for `Pinnacle.Windows.sln` without VS MSBuild / AppxPackage setup.

### C. Pre-Existing Functional / Security Gaps Identified
Tracked under P0-P3 below.

---

## Remediation Backlog

### ISSUE-P0-01 — Staff Authentication Header Spoofing, Missing Revocation & Escalation Controls
- **Severity:** Critical (P0)
- **Status:** `IN_PROGRESS`
- **Root Cause:**
  1. `LocalPosPhase1Endpoints.TryPrepare(...)` falls back to untrusted request headers `X-Staff-Aud` and `X-Staff-Role` without cryptographic proof.
  2. `Pinnacle.LocalQrHost/Program.cs` (`/api/staff/orders/void`, `IsOwnerStaffHeaderAuthorized`, `IsOwnerAuthorized`) blindly trusts self-declared `X-Token-Audience`, `X-Staff-Role`, `X-Tenant-Id`, and `X-Outlet-Id` headers.
  3. `/api/local-pos/reconciliation/export.csv` omits staff authentication completely.
  4. `StaffOperatorService.TryValidateOperatorToken(...)` validates JWT signature and expiry only; deactivated operators or explicitly revoked sessions/tokens (`jti` / `token_version` / `revoked_after_utc`) remain accepted until natural JWT expiration.
  5. `/api/local-pos/staff/operators` allows a `Manager` to enroll/promote an `Owner` or elevate their own role/caps; `Owner` PIN fallback needs explicit signed-session parity cleanly separated from anonymous header spoofing.
- **Affected Files:**
  - `src/local-hub/Pinnacle.Data/Security/StaffOperatorService.cs`
  - `src/local-hub/Pinnacle.Data/Migrations/024_StaffTokenRevocationAndSecurity.sql`
  - `src/local-hub/Pinnacle.LocalQrHost/LocalPosPhase1Endpoints.cs`
  - `src/local-hub/Pinnacle.LocalQrHost/Program.cs`
  - `src/guest-qr/src/*` (verify UI callers use real operator tokens / authenticated sessions)
  - `tests/security/Pinnacle.SecurityTests/*`, `tests/chaos/Pinnacle.ChaosTests/BulkMenuHostTests.cs`, `RateLimitFloodTests.cs`
- **Changes Implemented:** Pending implementation.
- **Tests Added:** Pending HTTP integration tests.
- **Build Result:** Pending.
- **Remaining Risks:** Pending verification.

### ISSUE-P0-02 — Production Payment Simulation & Unverified Webhook Settlement
- **Severity:** Critical (P0)
- **Status:** `NOT_STARTED`
- **Root Cause:** `POST /api/local-pos/payments/simulate-webhook` generates an ephemeral random HMAC secret at request time and self-signs a `payment.captured` payload into `PaymentWebhookService`; `SimulatedP2peGatewayTransport` is registered as default transport; `PaymentWebhookService.ProcessHmacWebhookAsync` trusts `gatewayReference`, does not enforce invoice/amount/currency/tenant/outlet equality against the webhook JSON payload and terminal intent, and simulation endpoints are exposed unconditionally regardless of `ASPNETCORE_ENVIRONMENT`.
- **Affected Files:** `src/local-hub/Pinnacle.LocalQrHost/LocalPosPhase1Endpoints.cs`, `src/local-hub/Pinnacle.Data/Payments/PaymentWebhookService.cs`, `src/local-hub/Pinnacle.Hal/Payments/PriorityPaymentDrivers.cs`, `src/guest-qr/src/PosAndLicenseView.tsx`
- **Changes Implemented:** Pending.
- **Tests Added:** Pending.
- **Build Result:** Pending.
- **Remaining Risks:** Pending.

### ISSUE-P0-03 — Unauthenticated Remote First Admin Bootstrap & Fail-Open IP Allowlist
- **Severity:** Critical (P0)
- **Status:** `NOT_STARTED`
- **Root Cause:** `/api/v1/admin/auth/bootstrap` allows any unauthenticated remote caller to initialize the first `PlatformAdmin` without a high-entropy bootstrap secret, checks `COUNT(*)` non-atomically without a single-row advisory/unique constraint guard, trusts `X-Real-IP` unconditionally, and `IsAdminIpAllowed(...)` returns `true` when the allowlist is empty even in Production.
- **Affected Files:** `src/cloud/Pinnacle.ControlPlane/Program.cs`, `src/cloud/Pinnacle.ControlPlane/Endpoints/SaasPlatformFlowEndpoints.cs`, `src/cloud/admin-portal/src/AdminAuthGate.tsx`, migrations, tests.
- **Changes Implemented:** Pending.
- **Tests Added:** Pending.
- **Build Result:** Pending.
- **Remaining Risks:** Pending.

### ISSUE-P0-04 — Exposed Internal Operational APIs & Network Boundaries
- **Severity:** Critical (P0)
- **Status:** `NOT_STARTED`
- **Root Cause:** `deploy/docker/docker-compose.yml` publishes `local-qr-host` directly on `0.0.0.0:5080:8080`, `nginx/default.conf` / Kestrel hosts need strict reverse proxy trust, CORS explicit origin allowlists, rate limiting, request-size caps, security headers, and guest-vs-staff origin separation without breaking offline LAN POS.
- **Affected Files:** `deploy/docker/docker-compose.yml`, `deploy/docker/nginx/default.conf`, `src/local-hub/Pinnacle.LocalQrHost/Program.cs`, `src/cloud/Pinnacle.ControlPlane/Program.cs`.
- **Changes Implemented:** Pending.
- **Tests Added:** Pending.
- **Build Result:** Pending.
- **Remaining Risks:** Pending.

### ISSUE-P1-01 — Ephemeral Outlet Certificate Authority Key Generation on Restart
- **Severity:** High (P1)
- **Status:** `NOT_STARTED`
- **Root Cause:** `OutletCertificateAuthority.Create(...)` generates a brand-new ECDSA P-256 CA keypair on every `Pinnacle.OutletService` startup instead of persisting and reloading the encrypted CA PFX + PFX protection envelope using platform-appropriate DPAPI (Windows) / persistent key protector (Linux).

### ISSUE-P1-02 — In-Memory Device Trust Registry Lost on Restart
- **Severity:** High (P1)
- **Status:** `NOT_STARTED`
- **Root Cause:** `DeviceTrustRegistry` in `OutletCertificateAuthority.cs` stores paired devices and revocations in an in-memory `ConcurrentDictionary` with no durable backing store, losing pairing and revocation state on restart.

### ISSUE-P1-03 — Multi-Tenant Database RLS, Constraints & Least-Privilege Verification
- **Severity:** High (P1)
- **Status:** `NOT_STARTED`
- **Root Cause:** Audit all tenant tables, `TenantDbSessionFactory`, background jobs, indexes, constraints, and `pinnacle_app_runtime` privileges to guarantee strict RLS isolation and zero cross-tenant leaks.

### ISSUE-P1-04 — Financial & Offline Transactional Integrity Verification
- **Severity:** High (P1)
- **Status:** `NOT_STARTED`
- **Root Cause:** Audit all financial calculation paths (no float math), shift reconciliation, credit notes, idempotency keys, offline SQLite/PostgreSQL survival across restarts, and cloud sync conflict/replay safety.

### ISSUE-P1-05 — CI/CD Pipeline Failures
- **Severity:** High (P1)
- **Status:** `NOT_STARTED`
- **Root Cause:** `.github/workflows/ci-governance-and-build.yml` runs Linux container `postgres` on `windows-latest`, misses Visual Studio MSBuild Appx tooling on WinUI 3, misses full portal build checks, and needs release gating verification.

### ISSUE-P2-01 — Architecture Separation & Endpoint Modularization
- **Severity:** Medium (P2)
- **Status:** `NOT_STARTED`

### ISSUE-P2-02 — Database Privilege Hardening & Observability / Structured Error Handling
- **Severity:** Medium (P2)
- **Status:** `NOT_STARTED`

### ISSUE-P2-03 — Android & Windows Client Reliability & Security Hardening
- **Severity:** Medium (P2)
- **Status:** `NOT_STARTED`

### ISSUE-P3-01 — Performance, Scalability, Developer Experience & Deployment Docs
- **Severity:** Low (P3)
- **Status:** `NOT_STARTED`
