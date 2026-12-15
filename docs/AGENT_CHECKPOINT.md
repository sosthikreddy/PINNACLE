# PINNACLE Agent Execution Checkpoint

## Active Phase & Decisions
- **Stop-Gate (`docs/DECISIONS_LOCKED.json`):** Locked and committed (`0ac5a28`).
- **Key Locked Policies:**
  - `launch_jurisdiction`: Multi-jurisdiction onboarding selection (`IN-GST-DPDP`, `US-SALES-TAX`, `EU-GDPR-TSE`, `GCC-ZATCA` — explicit mandatory selection during signup).
  - `priority_payment_terminals`: `Manual+DynamicUPI`, `PineLabs`, `RazorpayPOS`, `PaytmPOS`, `StripeTerminal` (with extensible region/compliance catalog).
  - `priority_aggregators`: `Zomato`, `Swiggy`, `ONDC`, `UberEats`, `DoorDash`.
  - `copyright_legal_entity`: `PINNACLE Software Technologies Pvt. Ltd.`
- **Custom Logo Build:** Obsidian Slate (`#0F172A`) & Warm Gold (`#D4AF37`) architectural apex crest.

## Section 8.1 Toolchain Verification Log
- **.NET 8 SDK:** `8.0.428` (Installed via `winget`, verified `dotnet --version`)
- **Node.js 20 LTS:** `v20.20.2` / `npm 10.8.2` (Installed via `winget`, verified `node --version`)
- **Protocol Buffers (`protoc`):** `libprotoc 36.2` (Installed via `winget`, verified `protoc --version`)
- **Java / Gradle / Android SDK:** `OpenJDK 17.0.21.1` (`JAVA_HOME`), `Gradle 8.9`, `Android SDK android-34` / `build-tools 34.0.0` (`ANDROID_HOME`)
- **PostgreSQL 16:** `16.16` installed (`C:\Program Files\PostgreSQL\16\bin\psql.exe`); isolated test cluster initialized on `127.0.0.1:5433` (`scram-sha-256`, `pinnacle_app_runtime` `NOSUPERUSER NOBYPASSRLS`)

## Phase 0 Step Log
- **Custom Logo Build (`PRE-1`):** `VERIFIED_END_TO_END` — Created clean-room Obsidian Slate (`#0F172A`) & Warm Gold (`#D4AF37`) master SVGs (`brand/logo/`), Android VectorDrawables (`brand/android/`), WinUI 3 XAML resource dictionary (`brand/windows/`), and `tools/Pinnacle.BrandGenerator` (MIT `SkiaSharp` `2.88.9`) producing 33 verified raster/ICO/ESC-POS 1-bit thermal artifacts in `brand/dist/`.
- **Step 0.1 (`Governance, Copyright Headers & CI Gate`):** `VERIFIED_END_TO_END` — Created `compliance/copyright-header.txt`, `scripts/verify-governance.ps1`, `tests/governance/Run-GovernanceGateTests.ps1`, CI workflow `.github/workflows/ci-governance-and-build.yml`, declarative packs (`compliance/jurisdiction-packs/*.json`, `compliance/payment-providers.json`, `compliance/aggregators.json`), and PostgreSQL self-setup guide (`docs/POSTGRES_SETUP.md`, `scripts/setup-postgres.ps1`). Gate verified 5/5 positive & negative checks.
- **Step 0.2 (`Cloud Control Plane & PostgreSQL RLS`):** `VERIFIED_END_TO_END` — Built `Pinnacle.sln`, `Pinnacle.Domain`, `Pinnacle.ControlPlane` (`Migrations/001_ControlPlaneAndRls.sql`, `TenantDbSessionFactory`, `ControlPlaneJwtService`, `Program.cs`), and `Pinnacle.SecurityTests`. All 11/11 tests (`OnboardingComplianceTests` + live PostgreSQL 16 `TenantIsolationTests`) passed.
- **Step 0.3 (`Ed25519 Offline Licensing & Monotonic Anti-Tamper`):** `VERIFIED_END_TO_END` — Implemented `Pinnacle.Security` (`Ed25519LicenseAuthority`, `MonotonicClockGuard`, `OfflineLicenseEvaluator` using MIT `BouncyCastle.Cryptography 2.4.0`). All 4/4 `LicensingTests` passed.
- **Step 0.4 (`Local Outlet Hub, Private CA & mTLS Pairing`):** `VERIFIED_END_TO_END` — Implemented `OutletCertificateAuthority`, `DpapiKeyProtector`/`AesGcmKeyProtector`, `DeviceTrustRegistry`, `OutletPairingManager`, and `Pinnacle.OutletService`. `MtlsAndDevicePairingTests` verified plain HTTP failure, untrusted CA rejection, seat-limit & pairing-code expiry checks, role `403`, and instant CRL revocation.
- **Step 0.5 (`Encrypted Backups, Pre-Migration Snapshots & Sandbox Restore Drill`):** `VERIFIED_END_TO_END` — Implemented `RecoveryKitManager` (24-word checksummed + onboarding challenge), `ShamirSecretSharing` (GF(256)), `EncryptedBackupArchive` (Argon2id + AES-256-GCM + SHA-256 manifest), `BackupRestoreDrillService`, and `SafeMigrationRunner`. All 2/2 `BackupRestoreDrillTests` passed against PostgreSQL 16.
- **Step 0.6 Plan:** Add Platform Admin endpoints to `Pinnacle.ControlPlane` (MFA-ready `platform_admins` auth, tenant/outlet provisioning with mandatory location/compliance selection, Ed25519 entitlement issuance, signed releases, anonymized heartbeats, zero restaurant data routes), build `src/cloud/admin-portal` (React + TypeScript + Vite with custom PINNACLE SVG branding), verify npm SBOM licenses, and run Step 0.6 end-to-end verification + full Phase 0 suite.
- **Step 0.3 Plan:** `src/shared/Pinnacle.Security` Ed25519 licensing + monotonic anti-tamper + grace behavior tests.
- **Step 0.4 Plan:** `src/local-hub/Pinnacle.OutletService` single-outlet binding, Private CA (DPAPI), QR/short-code pairing, mTLS + CRL revocation + seat limits + tests.
- **Step 0.5 Plan:** Argon2id + AES-256-GCM encrypted backup/restore + optional Shamir key-split + pre-migration snapshots + sandbox restore SHA-256 verification drill.
- **Step 0.6 Plan:** `src/cloud/admin-portal` (React + TS + custom PINNACLE SVG logo, MFA-ready, tenant/outlet provisioning, entitlements, releases, heartbeats, zero restaurant data routes).
