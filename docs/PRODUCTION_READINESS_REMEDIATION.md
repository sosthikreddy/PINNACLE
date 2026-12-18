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
- **Status:** `TESTED`
- **Root Cause:**
  1. `LocalPosPhase1Endpoints.TryPrepare(...)` fell back to untrusted request headers `X-Staff-Aud` and `X-Staff-Role` without cryptographic proof.
  2. `Pinnacle.LocalQrHost/Program.cs` (`/api/staff/orders/void`, `IsOwnerStaffHeaderAuthorized`, `IsOwnerAuthorized`) trusted self-declared `X-Token-Audience`, `X-Staff-Role`, `X-Tenant-Id`, and `X-Outlet-Id` headers.
  3. `/api/local-pos/reconciliation/export.csv` and `/api/local-pos/status` lacked staff authentication; `GET /api/local-pos/store-config` exposed audit logs and mutated DB on unauthenticated calls.
  4. `StaffOperatorService` lacked `jti` / `token_version` / `tokens_revoked_before_utc` revocation enforcement and did not re-bind authoritative role/caps from DB.
  5. `/api/local-pos/staff/operators` lacked actor escalation bounds (allowing `Manager` to alter `Owner` or self-escalate), and `/api/local-pos/attendance/punch-demo` elevated any caller to `StaffRole.Manager`.
- **Affected Files:**
  - `src/shared/Pinnacle.Domain/Enums/PlatformEnums.cs` (`InventoryStaff = 7`, `StaffRoleExtensions.TryParseRole`)
  - `src/shared/Pinnacle.Domain/Security/RbacPolicyEngine.cs` (`InventoryStaff` permissions)
  - `src/local-hub/Pinnacle.Data/Migrations/024_StaffTokenRevocationAndSecurity.sql` (`token_version`, `tokens_revoked_before_utc`, `revoked_operator_tokens`)
  - `src/local-hub/Pinnacle.Data/Security/LocalHubTokenAuthority.cs` (HMAC-SHA256 JWT authority + JTI revocation cache)
  - `src/local-hub/Pinnacle.Data/Security/StaffOperatorService.cs` (DB-backed token validation, revocation, role re-binding, escalation guards)
  - `src/local-hub/Pinnacle.Data/Pos/PosOrderLifecycleService.cs` (typed nullable Npgsql parameters on `ListKitchenTicketsForOutletAsync`)
  - `src/local-hub/Pinnacle.LocalQrHost/LocalPosPhase1Endpoints.cs`, `LocalPosPhase2And3Endpoints.cs`, `LocalPosVerticalEndpoints.cs`, `Program.cs` (removed header spoofing, added `AuthorizePosRequestAsync` + `owner-pin-login` / `logout` / `revoke` + cross-tenant/outlet param tampering guards; fixed `dining_tables` schema column mismatch on `/floor/tables`)
  - `src/guest-qr/src/PosAndLicenseView.tsx` (pass operator/owner auth headers to `/api/local-pos/status` and `/api/outlet/menu`)
  - `tests/security/Pinnacle.SecurityTests/StaffAuthHttpSecurityTests.cs`, `Pinnacle.SecurityTests.csproj`, `tests/chaos/Pinnacle.ChaosTests/BulkMenuHostTests.cs`, `RateLimitFloodTests.cs`
- **Changes Implemented:** Replaced all spoofable `X-Staff-Aud` / `X-Staff-Role` / `X-Token-Audience` fallbacks with cryptographic HMAC-SHA256 operator JWTs (`LocalHubTokenAuthority`) + PostgreSQL token revocation & authoritative DB role/cap re-binding + strict escalation and cross-outlet guards.
- **Tests Added:** `StaffAuthHttpSecurityTests.Section5_1_AllMandatoryStaffAuthSecurityScenarios_EnforcedOverHttp` covering all 11 mandatory Section 5.1 HTTP scenarios against isolated PostgreSQL 16 + `LocalQrHost`; updated `BulkMenuHostTests` & `RateLimitFloodTests` to assert raw spoofed headers return `401 Unauthorized` while signed JWTs enforce RBAC.
- **Build Result:** `dotnet test Pinnacle.sln` passed `100/100` (`SecurityTests: 57/57`, `IntegrationTests: 32/32`, `HardwareSimTests: 2/2`, `WindowsViewModelsTests: 4/4`, `ChaosTests: 5/5`, `0 Warnings`, `0 Errors`); `scripts/verify-governance.ps1` passed (`536` dependencies).
- **Remaining Risks:** `/api/outlet/license/status` sensitive outbox redaction resolved in `ISSUE-P0-02` below.

### ISSUE-P0-02 — Production Payment Simulation & Unverified Webhook Settlement
- **Severity:** Critical (P0)
- **Status:** `TESTED`
- **Root Cause:** `POST /api/local-pos/payments/simulate-webhook` generated an ephemeral random HMAC secret at request time and self-signed a `payment.captured` payload into `PaymentWebhookService`; `SimulatedP2peGatewayTransport` was registered unconditionally; `PaymentWebhookService` trusted call arguments without verifying structured JSON claims (`amount_minor`, `currency`, `tenant_id`, `outlet_id`, `invoice_id`) against DB intents; `POST /api/guest/{tokenId}/pay-at-table` accepted self-reported online tenders without verified `CAPTURED` intents; `simulate-webhook` was mapped in Production and surfaced in `PosAdaptiveRegister.tsx`.
- **Affected Files:**
  - `src/local-hub/Pinnacle.Data/Migrations/025_PaymentWebhookProviderSecretsAndAudit.sql` (encrypted provider secrets, Ed25519 keys, replay windows, consumed-intent guards, `payment_webhook_history` audit table)
  - `src/shared/Pinnacle.Security/Webhooks/WebhookSignatureValidator.cs` (per-provider configurable `maxReplayWindow`)
  - `src/local-hub/Pinnacle.Hal/Payments/PriorityPaymentDrivers.cs` (`FailClosedProductionGatewayTransport`, `HttpP2peGatewayTransport`, `PaymentTerminalRegistry.CreateForEnvironment`)
  - `src/local-hub/Pinnacle.Data/Payments/PaymentWebhookService.cs` (`ConfigureProviderWebhookAsync`, strict `ProcessVerifiedProviderWebhookAsync`, concurrency-safe `SERIALIZABLE` idempotent duplicate replay, `VerifyCapturedIntentsForGuestCheckoutAsync`, persistent `payment_webhook_history`)
  - `src/local-hub/Pinnacle.LocalQrHost/LocalPosPhase1Endpoints.cs`, `LocalPosPhase2And3Endpoints.cs`, `Program.cs` (Production unmapping of `simulate-webhook`, verified `POST /api/local-pos/payments/webhooks/{providerId}`, owner-only `/webhook-config`, `/webhooks/history`, hardened `terminal-intent` & `pay-at-table`, `IConfiguration`-isolated host config, `/api/outlet/license/status` outbox redaction when unauthenticated)
  - `src/guest-qr/src/PosAndLicenseView.tsx`, `PosAdaptiveRegister.tsx`, `App.tsx` (replaced simulation button with status check against verified intents, removed client-fabricated Pay-at-Table payment references)
  - `tests/security/Pinnacle.SecurityTests/PaymentWebhookHttpSecurityTests.cs`, `StaffAuthHttpSecurityTests.cs`
- **Changes Implemented:** Removed payment simulation from Production (`404 NotFound`), replaced default Production card transport with `FailClosedProductionGatewayTransport` (requiring live gateway or `MANUAL_DYNAMIC_UPI`), implemented `POST /api/local-pos/payments/webhooks/{providerId}` with encrypted configured secrets/Ed25519 keys, strict JSON claim verification, configurable anti-replay window, concurrent duplicate-webhook idempotency (`SERIALIZABLE` + row lock), permanent webhook event audit trail, and verified intent checks on guest self-checkout.
- **Tests Added:** `PaymentWebhookHttpSecurityTests.Section5_2_ProductionPaymentSecurity_EnforcesAllWebhookAndSimulationInvariants` testing all 11 mandatory payment security scenarios plus concurrent 6-way duplicate webhook idempotency and guest Pay-at-Table rejection (`402`) against Production-mode `LocalQrHost` + PostgreSQL 16.
- **Build Result:** `dotnet test Pinnacle.sln` passed `101/101` (`SecurityTests: 58/58`, `IntegrationTests: 32/32`, `HardwareSimTests: 2/2`, `WindowsViewModelsTests: 4/4`, `ChaosTests: 5/5`, `0 Warnings`, `0 Errors`); `src/guest-qr` `tsc && vite build` passed (`1.15s`); `scripts/verify-governance.ps1` passed (`536` dependencies).
- **Remaining Risks:** Live gateway SDK credentials (`PINNACLE_EDC_GATEWAY_URL`, provider merchant secrets) are provisioned per deployment environment.

### ISSUE-P0-03 — Unauthenticated Remote First Admin Bootstrap & Fail-Open IP Allowlist
- **Severity:** Critical (P0)
- **Status:** `TESTED`
- **Root Cause:** `/api/v1/admin/auth/bootstrap` allowed unauthenticated remote callers to create the initial `PlatformAdmin` without a deployment-time bootstrap secret, performed non-atomic `COUNT(*)` checks without DB unique constraints, enforced only weak 8-char password rules, exposed `currentTotpCode` in HTTP JSON, lacked IP allowlist checks on bootstrap and `/api/v1/admin/*` routes, trusted spoofable `X-Real-IP` unconditionally, and `IsAdminIpAllowed` returned `true` on empty allowlists even in Production.
- **Affected Files:**
  - `src/cloud/Pinnacle.ControlPlane/Migrations/007_AdminBootstrapLockAndSecurity.sql` (`is_bootstrap_admin`, `created_by_bootstrap_hash`, partial unique index `ux_platform_admins_single_bootstrap`, `control_admin.admin_bootstrap_state` lock table)
  - `src/cloud/Pinnacle.ControlPlane/Endpoints/SaasPlatformFlowEndpoints.cs` (high-entropy `PINNACLE_ADMIN_BOOTSTRAP_SECRET` / `_FILE` validation with constant-time SHA-256 comparison, atomic `SERIALIZABLE` + advisory lock single-use bootstrap, removed `currentTotpCode` leak, strong 12-char complexity password policy, explicit environment IP policy + CIDR + trusted-proxy `PINNACLE_TRUSTED_PROXIES` header resolution)
  - `src/cloud/Pinnacle.ControlPlane/Program.cs` (`IConfiguration` support for host isolation, strong password policy on `--set-admin-credentials`, global `/api/v1/admin/*` middleware enforcing Zone isolation + `IsAdminIpAllowed`)
  - `src/cloud/admin-portal/src/AdminAuthGate.tsx`, `types.ts` (added deployment bootstrap secret field, min 12-char password guidance, removed `currentTotpCode` expectation)
  - `tests/security/Pinnacle.SecurityTests/AdminBootstrapHttpSecurityTests.cs`
- **Changes Implemented:** Enforced single-use high-entropy deployment bootstrap secret, DB advisory-lock + partial-unique-index atomicity preventing concurrent bootstrap races, fail-closed empty IP allowlist policy in `Production` (`Development`/`Testing` scoped strictly to loopback/TestServer), trusted-proxy-only `X-Real-IP`/`X-Forwarded-For` header evaluation, strong password policy, and mandatory TOTP enrollment.
- **Tests Added:** `AdminBootstrapHttpSecurityTests` covering all 8 mandatory Section 5.3 scenarios against `Production`-mode ControlPlane + isolated PostgreSQL 16 (missing/invalid/reused bootstrap secrets, weak password, 6-way simultaneous bootstrap race + unique-index check, missing Production IP allowlist failing closed even on `127.0.0.1`, spoofed `X-Real-IP`/`X-Forwarded-For` blocked vs trusted proxy CIDR match, and valid PBKDF2 + TOTP MFA login + owner exclusion).
- **Build Result:** `dotnet test Pinnacle.sln` passed `103/103` (`SecurityTests: 60/60`, `IntegrationTests: 32/32`, `HardwareSimTests: 2/2`, `WindowsViewModelsTests: 4/4`, `ChaosTests: 5/5`, `0 Warnings`, `0 Errors`); `src/cloud/admin-portal` `tsc && vite build` passed (`4.14s`); `scripts/verify-governance.ps1` passed (`536` dependencies).
- **Remaining Risks:** Operations teams must provision `PINNACLE_ADMIN_BOOTSTRAP_SECRET` (>= 24 chars), `PINNACLE_ADMIN_ALLOWED_IPS`, and `PINNACLE_TRUSTED_PROXIES` before first Production boot.

### ISSUE-P0-04 — Exposed Internal Operational APIs & Network Boundaries
- **Severity:** Critical (P0)
- **Status:** `TESTED`
- **Root Cause:** `deploy/docker/docker-compose.yml` published `local-qr-host` directly on `0.0.0.0:5080:8080`, `edge-relay` on `0.0.0.0:5090:8080`, and Admin HTTP `0.0.0.0:5500:5500`; `nginx/default.conf` omitted rate limiting and `/api/local-pos/`, `/api/direct-order/`, `/direct-order/` proxy blocks; ASP.NET Core hosts lacked Kestrel server-header removal, `ForwardedHeaders` trusted-proxy restriction, request body limits, non-wildcard CORS, per-IP rate limiting, security response headers, and public-vs-LAN boundary separation.
- **Affected Files:**
  - `src/shared/Pinnacle.Security/Network/NetworkBoundaryPolicy.cs` (shared CIDR/IP matching, RFC1918 LAN check, trusted-proxy extraction, non-wildcard CORS validation, security header builder, rate-limit parser)
  - `src/cloud/Pinnacle.ControlPlane/Program.cs`, `Endpoints/SaasPlatformFlowEndpoints.cs` (4 MB request cap, trusted `ForwardedHeaders`, strict CORS, auth/API rate limiters, security headers, deduplicated IP policy)
  - `src/local-hub/Pinnacle.LocalQrHost/Program.cs` (4 MB request cap, trusted `ForwardedHeaders`, strict CORS, auth/API rate limiters, security headers, Production internal API boundary allowing offline store RFC1918 LAN + trusted proxies while blocking unproxied public direct access)
  - `src/cloud/Pinnacle.EdgeRelay/Program.cs` (1 MB request cap, strict CORS, rate limiter, security headers)
  - `src/local-hub/Pinnacle.OutletService/OutletHubHostBuilder.cs` (Kestrel `AddServerHeader = false`, 2 MB request limit)
  - `deploy/docker/docker-compose.yml`, `.env.example`, `deploy/docker/nginx/default.conf` (bound `5080`, `5090`, HTTP `5000`/`5500` to `127.0.0.1` forcing remote traffic through TLS `:8443`/`:8543` and mTLS `:5443`, added `limit_req_zone`, `server_tokens off`, TLS hardening, CSP/HSTS/security headers, complete API proxy locations)
  - `tests/security/Pinnacle.SecurityTests/NetworkAndApiSecurityTests.cs`, `PaymentWebhookHttpSecurityTests.cs`, `Pinnacle.SecurityTests.csproj`
- **Changes Implemented:** Eliminated `0.0.0.0` exposure of internal backends, configured gateway TLS + rate limits + security headers, added defense-in-depth CORS/rate-limit/size/proxy-trust/security-header enforcement across all 4 .NET services while preserving full offline RFC1918 store LAN operation.
- **Tests Added:** `NetworkAndApiSecurityTests` verifying CIDR/LAN/CORS policy, `LocalQrHost`/`ControlPlane`/`EdgeRelay` security headers, explicit CORS allow/deny, 413 payload caps, 429 rate limiting, public-vs-LAN boundary (`403` vs `401`), and `docker-compose.yml`/`nginx/default.conf` port & TLS invariants.
- **Build Result:** `dotnet test Pinnacle.sln` passed `107/107` (`SecurityTests: 64/64`, `IntegrationTests: 32/32`, `HardwareSimTests: 2/2`, `WindowsViewModelsTests: 4/4`, `ChaosTests: 5/5`, `0 Warnings`, `0 Errors`); `scripts/verify-governance.ps1` passed (`536` dependencies).
- **Remaining Risks:** Gateway `server.crt` uses self-signed certificate generation in `99-gen-tls.sh` unless replaced with CA-signed/ACME TLS certificates in cloud deployments.

### ISSUE-P1-01 — Ephemeral Outlet Certificate Authority Key Generation on Restart
- **Severity:** High (P1)
- **Status:** `TESTED`
- **Root Cause:** `OutletCertificateAuthority.Create(...)` generated a brand-new ECDSA P-256 CA keypair on every `Pinnacle.OutletService` startup instead of persisting and reloading an encrypted CA PFX + PFX PIN envelope using platform-appropriate DPAPI (`Windows`) or `0600` key protector (`Linux`).
- **Affected Files:**
  - `src/shared/Pinnacle.Security/Certificates/KeyProtector.cs` (`PersistentKeyProtectorFactory.CreateForStore` selecting DPAPI on Windows, env secret / `0600` key file on Linux)
  - `src/shared/Pinnacle.Security/Certificates/OutletCertificateAuthority.cs` (`LoadOrCreate`, `Load`, `SaveToFile`, `ExportEncryptedBackup` / `RestoreFromEncryptedBackup` PBKDF2-SHA256 210k + AES-256-GCM, `ReWrapWithNewProtector`, `RotateCaAuthority`, `PreviousCaPublicCertificates` rollover validation, `utcNow` expiration check)
  - `src/local-hub/Pinnacle.OutletService/Program.cs`, `OutletHubHostBuilder.cs` (persist `hub-identity.json` + encrypted `outlet-ca.pfx.enc` under `PINNACLE_HUB_DATA_DIR`)
  - `deploy/docker/docker-compose.yml` (`pinnacle_outlet_data:/app/data` volume + `PINNACLE_HUB_DATA_DIR=/app/data/hub-pki`)
  - `tests/security/Pinnacle.SecurityTests/PersistentCaAndDeviceTrustTests.cs`
- **Changes Implemented:** Persisted outlet identity and DPAPI/key-sealed ECDSA P-256 CA material across restarts, added password-protected encrypted CA backup/restore, key-protector re-wrapping, zero-downtime CA rollover with previous CA cert trust, and certificate expiration enforcement.
- **Tests Added:** `PersistentCaAndDeviceTrustTests.Section6_CaAndDeviceTrust_SurviveMultipleRestarts_EnforceRevocationExpirationUnknownCa_And_SupportBackupRotationRenewal`.
- **Build Result:** `dotnet test Pinnacle.sln` passed `108/108` (`SecurityTests: 65/65`, `IntegrationTests: 32/32`, `HardwareSimTests: 2/2`, `WindowsViewModelsTests: 4/4`, `ChaosTests: 5/5`); `scripts/verify-governance.ps1` passed (`536` dependencies).
- **Remaining Risks:** Operator must supply strong password (>= 12 chars) for offline CA backup exports (`PCA1`) stored safely off-host.

### ISSUE-P1-02 — In-Memory Device Trust Registry Lost on Restart
- **Severity:** High (P1)
- **Status:** `TESTED`
- **Root Cause:** `DeviceTrustRegistry` stored paired device records and revocation state in an in-memory `ConcurrentDictionary` with no durable backing store, losing device trust and revocations on restart.
- **Affected Files:**
  - `src/shared/Pinnacle.Security/Certificates/OutletCertificateAuthority.cs` (`DeviceTrustRegistry.OpenPersistent` atomic encrypted JSON store protected via `IKeyProtector`, revoked certificate thumbprint blocklist, `TryRenewDeviceCertificate`, `ExpiresAtUtc`)
  - `src/shared/Pinnacle.Security/Certificates/OutletPairingManager.cs` (`RenewPairedDevice`, persistent expiration tracking)
  - `src/local-hub/Pinnacle.OutletService/Program.cs`, `OutletHubHostBuilder.cs` (durable `device-trust.enc` store, owner device inventory `/hub/v1/owner/devices`, certificate renewal `/hub/v1/device/renew`, revocation persistence)
  - `tests/security/Pinnacle.SecurityTests/PersistentCaAndDeviceTrustTests.cs`
- **Changes Implemented:** Replaced transient RAM-only trust store with crash-safe atomic sealed persistence (`device-trust.enc`) preserving paired devices, revocations, thumbprint blacklists, and certificate renewals across multiple host restarts.
- **Tests Added:** Covered end-to-end over live Kestrel HTTPS + mTLS across two full host restarts in `PersistentCaAndDeviceTrustTests` (paired device remains trusted after Restart #1, renewed cert succeeds while old cert is rejected immediately, expired & unknown CA certs rejected, revoked device remains blocked after Restart #2).
- **Build Result:** `dotnet test Pinnacle.sln` passed `108/108`; `scripts/verify-governance.ps1` passed (`536` dependencies).
- **Remaining Risks:** None for local store PKI persistence; cloud-side `device_certificates_meta` sync continues via Control Plane when online.

### ISSUE-P1-03 — Multi-Tenant Database RLS, Constraints & Least-Privilege Verification
- **Severity:** High (P1)
- **Status:** `TESTED`
- **Root Cause:** (1) `005_CloudOwnerPulseAndApprovals.sql` omitted `pinnacle_app_runtime` grants; (2) outlet-owned tables had single-column `outlet_id` FKs allowing cross-tenant `tenant_id`+`outlet_id` mismatches at the FK layer; (3) `lease-check`, `cloud/sync`, `cloud/pulse-sync`, `heartbeats`, `dashboard`, and `remote-approvals/resolve` lacked same-tenant cross-outlet scope enforcement (`outlet_only` vs `tenant_owner`) and outlet ownership checks; (4) ControlPlane and Local-Hub SQL migrations both copied into `Migrations\` allowing outlet operational tables (`attendance_qr_delegations`, etc.) to collide in combined test outputs; (5) forged `X-Tenant-Id` / `tenantId` overrides were ignored rather than explicitly rejected.
- **Affected Files:**
  - `src/cloud/Pinnacle.ControlPlane/Migrations/008_MultiTenantConstraintsIndexesAndGrants.sql` *(new)*
  - `src/cloud/Pinnacle.ControlPlane/Pinnacle.ControlPlane.csproj`, `Program.cs` (isolated `Migrations\ControlPlane\`, forged tenant/outlet override rejection middleware, outlet scope enforcement on `tenants/me/outlets*` and `heartbeats`)
  - `src/cloud/Pinnacle.ControlPlane/Auth/ControlPlaneJwtService.cs` (`token_scope = "tenant_owner"` vs `IssueOutletScopedToken` `"outlet_only"`)
  - `src/cloud/Pinnacle.ControlPlane/Data/TenantDbSessionFactory.cs` (`Guid.Empty` tenant guard, `GetAuthenticatedOutletScope`, `CheckOutletAccessAsync`)
  - `src/cloud/Pinnacle.ControlPlane/Endpoints/SaaSLicensingAndCloudOwnerEndpoints.cs`, `SaasPlatformFlowEndpoints.cs` (outlet ownership + `outlet_only` scope filtering on `lease-check`, `cloud/sync`, `pulse-sync`, `dashboard`, `pulse`, `remote-approvals/resolve`; outlet-scoped `cloudSyncToken` on activation)
  - `src/cloud/Pinnacle.SyncVault/SyncVaultService.cs` (tenant + outlet scoped `ReadConsentStateAsync` and `CryptographicCloudPurgeAsync` consent reset)
  - `tests/security/Pinnacle.SecurityTests/MultiTenantIsolationAuditTests.cs` *(new)*, `PaymentWebhookHttpSecurityTests.cs`, `StaffAuthHttpSecurityTests.cs`
  - `tests/integration/Pinnacle.IntegrationTests/StoreProfileConfigTests.cs`
- **Changes Implemented:** Enforced composite `(tenant_id, outlet_id)` foreign keys across all 13 outlet-scoped ControlPlane tables + trigger on `license_requests`, swept `ENABLE + FORCE RLS` across all 16 tenant-scoped tables, repaired `pinnacle_app_runtime` least-privilege grants, isolated ControlPlane migration directory from Local-Hub schemas, added composite query indexes, enforced `outlet_only` vs `tenant_owner` JWT boundaries across all ControlPlane endpoints, and rejected forged tenant/outlet override headers/query params with `403`.
- **Tests Added:** `MultiTenantIsolationAuditTests.Section8_Enforces_LeastPrivilege_CompositeFks_Rls_TenantAndOutletIsolation` (covering `pinnacle_app_runtime` `NOSUPERUSER`/`NOBYPASSRLS` + `42501` blocks, all 16+ tenant tables `FORCE RLS`, 13 composite FKs, 0 leaked local-hub tables, 2 tenants + 3 outlets HTTP & direct SQL read/update/delete/report/same-tenant-cross-outlet isolation, and forged header/query rejections).
- **Build Result:** `dotnet test Pinnacle.sln` passed `109/109` (`SecurityTests: 66/66`, `IntegrationTests: 32/32`, `HardwareSimTests: 2/2`, `WindowsViewModelsTests: 4/4`, `ChaosTests: 5/5`); `scripts/verify-governance.ps1` passed (`536` dependencies).
- **Remaining Risks:** None in ControlPlane/SyncVault tenant boundaries; per-outlet local PostgreSQL databases remain single-outlet physically isolated at store level.

### ISSUE-P1-04 — Financial & Offline Transactional Integrity Verification
- **Severity:** High (P1)
- **Status:** `TESTED`
- **Root Cause:** (1) `PosOrderLifecycleService.CloseOrderAndRecordPaymentsAsync` and `AdvancedPosService.SettleOrderWithSplitsAndKhataAsync` issued and committed closed invoices before validating payment tenders and before inserting payments/closing orders, leaving orphaned unpaid invoices on tender mismatch; (2) `AdvancedPosService.IssueAuditedCreditNoteAsync` checked `SUM(credit_notes)` outside `Serializable` tx (`TOCTOU` over-refund race), lacked `40001`/`40P01` retry handling, and committed replacement invoices outside the Credit Note transaction; (3) `PosOrderLifecycleService.BlindCloseShiftAsync` updated `register_shifts` without a transaction, without locking `status = 'OPEN'`, and without an `audit_events` entry; (4) `LocalLicenseAndSyncEngine.RecordLocalPosOrder` generated `LocalOrderRef` using `UuidV7.NewGuid()[..6]` (constant timestamp MSB bits across seconds), causing same-second offline orders to collide and drop silently on `ON CONFLICT DO NOTHING` during cloud sync.
- **Affected Files:**
  - `src/local-hub/Pinnacle.Data/Pos/PosOrderLifecycleService.cs` (atomic `Serializable` `CloseOrderAndRecordPaymentsAsync` with `OPEN` lock + tender conservation check + retries; atomic `BlindCloseShiftAsync` locking `OPEN` shift + `SHIFT_BLIND_CLOSED` audit event)
  - `src/local-hub/Pinnacle.Data/Pos/AdvancedPosService.cs` (atomic `SettleOrderWithSplitsAndKhataAsync` + shared `SettleOrderWithSplitsAndKhataWithinTxAsync`; `IssueAuditedCreditNoteAsync` single `Serializable` tx with `FOR UPDATE` on `invoices`, inside-tx refund sum guard, retry loop, and shared-tx replacement invoice)
  - `src/local-hub/Pinnacle.Data/Khata/KhataLedgerService.cs` (optional `NpgsqlTransaction? tx` parameter on `ComputeShiftReconciliationAsync`)
  - `src/local-hub/Pinnacle.Data/Pos/PayFirstAtomicCheckoutService.cs` (raised `Serializable` contention retry limit to 25 + clean idempotency replay commit)
  - `src/local-hub/Pinnacle.LocalQrHost/LocalLicenseAndSyncEngine.cs` (millisecond + random UUIDv7 tail `[^8..]` `LocalOrderRef` eliminating same-second outbox collisions)
  - `tests/integration/Pinnacle.IntegrationTests/Phase5FinancialIntegrityTests.cs` *(new)*
  - `tests/security/Pinnacle.SecurityTests/OfflineRestartAndCloudSyncTests.cs` *(new)*
- **Changes Implemented:** Eliminated split-transaction settlement commits, eliminated Credit Note TOCTOU double-refund races and non-atomic replacements, serialized shift closure with audit logging, verified zero floating-point money arithmetic across `Pinnacle.Data` and `Pinnacle.Domain`, and eliminated outbox reference collisions across process restarts and cloud replay.
- **Tests Added:** `Phase5FinancialIntegrityTests.AtomicSettlement_RollsBackCleanly_And_ConcurrentCreditNotes_Prevent_OverRefund` and `OfflineRestartAndCloudSyncTests.OfflineOrders_SurviveProcessRestart_And_CloudSyncIsStrictlyIdempotent`.
- **Build Result:** `dotnet test Pinnacle.sln` passed `111/111` (`SecurityTests: 67/67`, `IntegrationTests: 33/33`, `HardwareSimTests: 2/2`, `WindowsViewModelsTests: 4/4`, `ChaosTests: 5/5`); `scripts/verify-governance.ps1` passed (`536` dependencies).
- **Remaining Risks:** Android local Room/SQLite financial flows verified in separate Gradle suite during Phase 6/8.

### ISSUE-P1-05 — CI/CD Pipeline Failures
- **Severity:** High (P1)
- **Status:** `TESTED` (Linux/PostgreSQL, Governance/Vulnerability/SBOM, Web Portals, Android Gradle, and .NET Release verified locally; `windows-winui3-build` configured with `microsoft/setup-msbuild@v2` + `msbuild` on `windows-latest` because local machine lacks Visual Studio BuildTools)
- **Root Cause:** `.github/workflows/ci-governance-and-build.yml` ran Linux container `postgres` on `windows-latest`, invoked `dotnet build` instead of Visual Studio `msbuild` for WinUI 3 Appx packaging (`MSB4062 ExpandPriContent`), omitted `client-portal` and `guest-qr` from portal builds, lacked non-superuser `pinnacle_app_runtime` DB initialization, lacked NuGet/npm vulnerability scans and mandatory release gating, and `scripts/verify-governance.ps1` crashed on Linux `pwsh` (`$env:USERPROFILE` null) and flagged restored Windows SDK `.nuspec` license references as `UNKNOWN`.
- **Affected Files:**
  - `.github/workflows/ci-governance-and-build.yml`
  - `scripts/verify-governance.ps1`
- **Changes Implemented:**
  - Moved `dotnet-build-and-test` to `ubuntu-latest` with `postgres:16-alpine` service health checks, non-superuser `pinnacle_app_runtime` (`NOBYPASSRLS`) role provisioning, full `-c Release` compilation, and explicit execution of all 5 `.NET` test projects.
  - Added NuGet transitive vulnerability scanning (`dotnet list Pinnacle.sln package --vulnerable --include-transitive`), production `npm audit --omit=dev --audit-level=high` across `admin-portal`, `client-portal`, and `guest-qr`, and CycloneDX SBOM artifact upload.
  - Expanded `web-portals-build` into a fail-fast matrix across `admin-portal`, `client-portal`, and `guest-qr`.
  - Updated `android-gradle-build` with valid SDK components (`platform-tools platforms;android-34 build-tools;34.0.0`) and `gradle verifyNoCopyleftDeps testDebugUnitTest assembleDebug --no-daemon`.
  - Configured `windows-winui3-build` with `microsoft/setup-msbuild@v2` and `msbuild ... /p:AppxBundle=Never /p:UapAppxPackageBuildMode=SideloadOnly` on `windows-latest`.
  - Added mandatory `release-gate` job (`if: ${{ always() }}`) requiring `success` on every upstream job.
  - Fixed `scripts/verify-governance.ps1` Linux `$HOME` fallback and inspected embedded `.nuspec`/Microsoft WinSDK license files (`BSD-3-Clause`, `MS-Windows-SDK`) instead of marking restored Windows SDK packages as `UNKNOWN`.
- **Verification Results:**
  - `dotnet test Pinnacle.sln` (`-c Release`): `111/111` passed (`SecurityTests: 67`, `IntegrationTests: 33`, `HardwareSimTests: 2`, `WindowsViewModelsTests: 4`, `ChaosTests: 5`), 0 warnings/errors.
  - `gradle verifyNoCopyleftDeps testDebugUnitTest --rerun-tasks --no-daemon`: `BUILD SUCCESSFUL`, `157` Maven deps verified, `16/16` debug unit tests passed across 10 test suites.
  - `npm run build` & `npm audit --omit=dev --audit-level=high`: `admin-portal`, `client-portal`, and `guest-qr` built cleanly with 0 high/critical vulnerabilities.
  - `Run-GovernanceGateTests.ps1`: `5/5` passed; `verify-governance.ps1`: `586` dependencies verified cleanly; `dotnet list Pinnacle.sln package --vulnerable --include-transitive`: 0 vulnerable packages.
  - **Environment Boundary:** `dotnet build src\windows\Pinnacle.Windows.sln -c Release -p:Platform=x64` fails on this workstation (`MSB4062` missing Visual Studio `Microsoft.Build.Packaging.Pri.Tasks.dll`); WinUI 3 Appx build executes via `windows-latest` + `setup-msbuild` in CI.

### ISSUE-P2-01 — Architecture Separation & Endpoint Modularization
- **Severity:** Medium (P2)
- **Status:** `IN_PROGRESS` (centralized error boundary done and tested; splitting the 1,000-1,800 line endpoint files is NOT done)
- **Done:** New shared `src/shared/Pinnacle.Hosting` project with `GlobalExceptionMiddleware` wired first in the pipeline of ControlPlane, LocalQrHost, EdgeRelay and OutletService. Unhandled exceptions are logged server-side and return `{error, message, traceId}` with `X-Correlation-Id`; no exception text or stack trace reaches the client.
- **Tests Added:** `GlobalExceptionBoundaryTests` (2 tests).
- **Verification:** `dotnet test Pinnacle.sln -c Release`: Security 69/69, Integration 33/33, HardwareSim 2/2, WindowsViewModels 4/4; Chaos failed 1 of 5 once in the full run (message not captured), then passed 5/5 in 4 separate reruns - treat as an intermittent test, cause unknown. Governance gate passed (536 deps).
- **Remaining:** Endpoint files not split. Many handlers still return `ex.Message` for validation errors (e.g. LocalPosPhase1Endpoints); `CancellationToken` already flows through the async handlers.

### ISSUE-P2-02 — Database Privilege Hardening & Observability / Structured Error Handling
- **Severity:** Medium (P2)
- **Status:** `NOT_STARTED`

### ISSUE-P2-03 — Android & Windows Client Reliability & Security Hardening
- **Severity:** Medium (P2)
- **Status:** `NOT_STARTED`

### ISSUE-P3-01 — Performance, Scalability, Developer Experience & Deployment Docs
- **Severity:** Low (P3)
- **Status:** `NOT_STARTED`

