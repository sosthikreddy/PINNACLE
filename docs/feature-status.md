# PINNACLE Feature & Verification Status Registry

> **Status Lifecycle:** `PLANNED` -> `SPEC_APPROVED` -> `IMPLEMENTED` -> `VERIFIED_END_TO_END` | `UNSUPPORTED`
> **Rule:** Never mark `VERIFIED_END_TO_END` until automated positive and negative tests pass after the final edit.

## Pre-Phase & Brand Foundation

| ID | Component / Step | Status | Evidence / Gate |
| --- | --- | --- | --- |
| `PRE-0` | Architectural Lock (`docs/DECISIONS_LOCKED.json`) | `VERIFIED_END_TO_END` | Committed (`0ac5a28`); multi-jurisdiction onboarding select + 4-tier data boundary locked |
| `PRE-1` | Custom PINNACLE Logo Build (`brand/`) | `VERIFIED_END_TO_END` | Master SVGs, Android VectorDrawables, WinUI 3 XAML tokens, and 33 raster/ICO/ESC-POS thermal assets generated via MIT `SkiaSharp` (`tools/Pinnacle.BrandGenerator`) & visually verified |

## Phase 0 — Security Foundation, Multi-Tenancy & Control Plane

| Step | Scope | Status | Verification Gate |
| --- | --- | --- | --- |
| `0.1` | Governance, Copyright Headers, SBOM & License/Secret/PAN Gate | `VERIFIED_END_TO_END` | `Run-GovernanceGateTests.ps1` 5/5 passed (clean repo `0`, GPL/AGPL/secret/PAN/typo fixtures rejected non-zero) |
| `0.2` | Cloud Control Plane (`Pinnacle.ControlPlane`) & PostgreSQL RLS + Signup Jurisdiction/Payment Registry | `VERIFIED_END_TO_END` | 11/11 `Pinnacle.SecurityTests` passed against PostgreSQL 16 (`pinnacle_app_runtime` `NOBYPASSRLS` + `ENABLE/FORCE RLS` + API & `control_admin` isolation) |
| `0.3` | Ed25519 Offline Licensing & Monotonic Anti-Tamper | `VERIFIED_END_TO_END` | 4/4 `LicensingTests` passed (offline activation, 1-byte tamper, clock rollback/watermark tamper, non-disruptive grace) |
| `0.4` | Local Outlet Hub (`Pinnacle.OutletService`), Private CA & mTLS Pairing | `VERIFIED_END_TO_END` | `MtlsAndDevicePairingTests` passed (plain HTTP blocked, no-cert/untrusted CA rejected, seat limits + pairing expiry enforced, wrong-role `403`, instant CRL revocation) |
| `0.5` | Encrypted Backups (Argon2id + AES-256-GCM + Optional Shamir), Snapshots & Sandbox Restore Drill | `VERIFIED_END_TO_END` | 2/2 `BackupRestoreDrillTests` passed against PostgreSQL 16 (Recovery Kit + Shamir (2,3), pre-migration rollback, drop DB -> wrong key fail -> 100% SHA-256 restore match) |
| `0.6` | Cloud Platform Admin Portal Skeleton (`src/cloud/admin-portal`) | `VERIFIED_END_TO_END` | MFA TOTP login, Ed25519 entitlement issuance, signed releases & `403/404` restaurant route isolation (`AdminPortalIsolationTests`); `tsc && vite build` + 201-dep SBOM passed |

## Phase 1 — Core Local POS, Menu + Adaptive Food Photos, Kitchen Routing & Native Apps

| Step | Scope | Status | Verification Gate |
| --- | --- | --- | --- |
| `1.1` | Shared gRPC Protobuf Contracts (20 services) & RBAC/ABAC Middleware | `VERIFIED_END_TO_END` | 20 Protobuf gRPC services compiled (`0` warnings); 25/25 `RbacMatrixTests` passed (6 staff roles, delegation, override, UUIDv7, customer `403`, live gRPC mTLS) |
| `1.2` | Jurisdiction Tax Pack Engine (`IN-GST-DPDP`, `US-SALES-TAX`, `EU-GDPR-TSE`, `GCC-ZATCA`) & Immutable Invoice Ledger | `VERIFIED_END_TO_END` | Inclusive/exclusive math, Ed25519 pack verify, 20-thread `SERIALIZABLE` concurrency (zero gaps), DB immutability triggers & tamper detection (`TaxAndInvoiceLedgerTests` 2/2) |
| `1.3` | Menu Engine, `Pinnacle.Media` (4 renditions, EXIF strip, magic bytes) & Core Order Lifecycle | `VERIFIED_END_TO_END` | 2/2 `MenuMediaAndOrderTests` passed (4 bounded profiles, zero EXIF, SVG/polyglot rejected, ETag 304, modifier validation, zero duplicate KOTs, zero-variance blind close) |
| `1.4` | Native Hardware Abstraction Layer (`Pinnacle.Hal`) + `tests/hardware-sim/` | `VERIFIED_END_TO_END` | 1,000-ticket soak with injected Offline/PaperOut/drop faults recovered (`0` drops/dupes), dual-language ESC/POS + PINNACLE `GS v 0` thermal logo + RJ11 kick (`HardwareSoakTests` 2/2) |
| `1.5` | Native Windows Apps (WinUI 3: Owner Studio, Manager Desk, Cashier POS, Windows KDS) | `VERIFIED_END_TO_END` | WinUI 3 `net8.0-windows10.0.22621.0` + MicaBackdrop + custom PINNACLE `.ico`/MSIX PNGs + Windows Hello `UserConsentVerifier` (`Pinnacle.Windows.sln`, `windows-latest` CI MSIX job); shared `.NET 8` ViewModels, mTLS HTTPS pinning, ETag 304 photo cache, WCAG `48dp` targets & strict role isolation verified (`Pinnacle.WindowsViewModelsTests` 3/3) |
| `1.6` | Native Android Apps (Floor & Kitchen: `app-captain`, `app-kds`) | `VERIFIED_END_TO_END` | Compiled Gradle 8.9 multi-module Android Kotlin + Compose (`core-network` Protobuf/gRPC-Kotlin mTLS + StrongBox, `core-database` Room + SQLCipher + WorkManager FIFO outbox, `core-ui` PINNACLE adaptive icons & Color+Shape+Text SLA, `app-captain`, `app-kds`), assembled debug APKs, verified 157 Maven deps zero GPL/AGPL/LGPL/SSPL, and passed 8/8 unit tests (50 FIFO mutations zero dupes, 86 prompt, zero PII/pricing) |
| `1.7` | Native Android Apps (Management: `app-owner`, `app-manager`) | `VERIFIED_END_TO_END` | Assembled `app-owner` (`com.pinnacle.owner`) & `app-manager` (`com.pinnacle.manager`) Jetpack Compose APKs + `android-gradle-build` CI job; verified Mode A LAN mTLS zero-internet operation, `FLAG_SECURE`, `BiometricPrompt` step-up device revocation, unassigned-outlet & Owner-RPC `403`, single-use 60s override token consumption/expiry, 30s Attendance QR HMAC + Biller delegation, zero Tier 1 PII (`10/10` Android tests across 6 test classes) |

## Phase 2 — Advanced Hospitality, Payments, Khata, Customer Auth, Loyalty, Discounts, E-Bills & Feedback

| Step | Scope | Status | Verification Gate |
| --- | --- | --- | --- |
| `2.1` | Advanced POS, Floor Plan Editor, Splits & Credit Notes | `VERIFIED_END_TO_END` | Fractional/timed/combo allocation, schedule resolver, floor dwell heatmaps, transfer/merge, course hold/fire, equal/ratio/item splits, statutory gap-free Credit Notes (`CN-000001`+) & replacement invoices; 100 randomized PG16 scenarios balanced (`0` discrepancy) + negative checks (`AdvancedPosConservationTests` 2/2) |
| `2.2` | Certified Payment Terminal SDK (`Manual+DynamicUPI`, `PineLabs`, `RazorpayPOS`, `PaytmPOS`, `StripeTerminal`) & Webhook Validation | `VERIFIED_END_TO_END` | 5 `IPaymentTerminalDriver` adapters + `PaymentTerminalRegistry` (Dynamic UPI QR + P2PE masked last-4 + gateway ref only), HMAC-SHA256 & Ed25519 `<5m` webhook validator + PG16 `payment_webhook_events` replay ledger (`401` forged/expired, `409` replay, `400` PAN block; `WebhookSecurityTests` 2/2) |
| `2.3` | Privacy-First CRM, Loyalty & Isolated Customer Auth | `VERIFIED_END_TO_END` | AES-256-GCM PII vault + salted phone hash + API masking + `SensitiveLogScrubber` (zero canary leakage), 60s `no-store` audited reveal (`403` without `Permissions.CustomerPiiReveal`), loyalty verification + refund clawback, DPDP/GDPR Right-to-Erasure, offline counter codes, opt-in OTP flood guard (`3/phone/15m -> 429`), and `aud=pinnacle-customer` staff `403` (`PiiAndCustomerAuthTests` 2/2) |
| `2.4` | Due Bills as "Khata" & Shift Reconciliation | `VERIFIED_END_TO_END` | `SERIALIZABLE` limit + 60s override check, FIFO/targeted allocation & `KH-000001` settlement receipts, 0-15d/16-30d/31-60d/60+d aging buckets, prior-day cash collection separated from Today's Sales Revenue (`0` drawer variance), Credit Note Khata reversal, consent gating & PG immutable trigger (`KhataAccountingTests` 1/1) |
| `2.5` | Repeat-Customer Discounts, E-Bills & Google-Linked Feedback | `VERIFIED_END_TO_END` | `PromotionEngineService` (annual milestone cap, caps/exclusions, `>3`/day phone-farming alert), `EBillService` (30-min offline QR + valid `%PDF-1.4` GSTIN/FSSAI/HSN/hash + messaging hard-blocked without Owner opt-in & customer `DIGITAL_RECEIPT` consent + `RECEIPT_REISSUE` log), `FeedbackService` (identical Google Review URL for 1-star & 5-star, recovery alerts, duplicate rejected; `PromotionsEBillAndFeedbackTests` 1/1) |

## Phase 3 — Inventory/BOM, Analytics, Employee Shifts & Rotating-QR Attendance App

| Step | Scope | Status | Verification Gate |
| --- | --- | --- | --- |
| `3.1` | Stocks/Inventory, Prep Batches, BOM Auto-Deduction & AvT Variance | `VERIFIED_END_TO_END` | FEFO batches, immutable `stock_movements` trigger, `OFF_PREMISE_PACKAGING` channel filter, pre/post-KOT void restock vs `COOKED_WASTE`, draft POs below `min_level`, exact AvT variance, & concurrent last-2-unit `SERIALIZABLE` sale race + `auto_86_from_stock` (`InventoryBomAndAvtTests` 1/1) |
| `3.2` | Smart Reporting, Business Optimization Suite, Tip Pooling & Loss Prevention | `VERIFIED_END_TO_END` | Offline `BusinessOptimizationEngine` (Menu Engineering Kasavana-Smith matrix, Market Basket pairs, RevPASH, Kitchen SLA percentiles, RFM/Churn, SPLH, Profit Recovery Scorecard), ledger-reconciled `SmartReportingService` + `009_TipsRiderCodAndAnomalies.sql`, exact 100% tip pool allocation, Rider COD ledger, & seeded anomaly detection (`ReportingAndLossPreventionTests` 2/2) |
| `3.3` | Employee Shifts & Native Android Staff Attendance App (`com.pinnacle.attendance`) | `VERIFIED_END_TO_END` | `010_EmployeeShiftsAndAttendance.sql`, `AttendanceShiftService.cs` (30s HMAC QR, time-boxed <=24h revocable Biller delegation, StrongBox 1:1 device ownership `403 DEVICE_OWNER_MISMATCH`, split/overnight shifts, Hub UTC clock, Kiosk PIN fallback, Manager override + CSV SPLH), & native Jetpack Compose `app-attendance` APK (`AttendanceAntiProxyTests` 1/1, `ShiftAttendanceTests` 1/1, Gradle `:app-attendance:testDebugUnitTest` + `assembleDebug`) |

## Phase 4 — Guest QR Ordering, High Availability, Opt-In Sync & Zero-Trust Support

| Step | Scope | Status | Verification Gate |
| --- | --- | --- | --- |
| `4.1` | Guest QR Ordering (`Pinnacle.LocalQrHost` + Opt-In `Pinnacle.EdgeRelay`) | `VERIFIED_END_TO_END` | `Pinnacle.LocalQrHost` (`GuestQrHostEngine`: LAN Wi-Fi default, `card_400`/`hero_1080` & FSSAI/allergens, `PENDING_APPROVAL` cart, zero-gating feedback, per-IP/token `429` flood limit, revocable `401` token, `aud=pinnacle-customer` blocked `403` on staff), `src/guest-qr` React+TS Vite SPA, & `Pinnacle.EdgeRelay` (Mode A disabled `403`, zero-retention post-ACK wipe) (`RateLimitFloodTests` 1/1, Vite build OK) |
| `4.2` | High Availability (Primary + Warm-Standby WAL Failover $<15\text{s}$) | `VERIFIED_END_TO_END` | `WarmStandbyFailoverService` + `HubResilientConnectionRouter`: live PostgreSQL 16 WAL streaming replication (`pg_basebackup`), sudden primary crash kill, split-brain epoch fencing (`STALE_PRIMARY_EPOCH_FENCED`), `<15s` `pg_promote()` + recovery exit, & seamless post-failover contiguous invoice hashing (`FailoverDrillTests` 1/1) |
| `4.3` | Four-Tier Opt-In Sync, Consent Contract & Remote Mobile Reporting | `VERIFIED_END_TO_END` | `011_SyncConsentAndVault.sql`, `Pinnacle.SyncVault` (PostgreSQL `ENABLE/FORCE RLS`, Mode A hard-block, Mode B AES-256-GCM zero-knowledge DR, Mode C zero-PII financial summaries + `PARTIAL_SYNC` / `SYNCED_CLOUD` freshness, Mode D opt-in CRM/loyalty, Pause Sync, DEK cryptographic purge + signed ErasureCertificate), & `SyncConsentAndFreshnessViewModel` (`SyncVaultConsentTests` 1/1, `OptInSyncAndPurgeTests` 1/1) |
| `4.4` | Zero-Trust Exceptional Support Access (`Pinnacle.SupportBroker`) | `VERIFIED_END_TO_END` | `012_SupportGrantsAndAudit.sql`, `ZeroTrustSupportBrokerService` (zero standing access `403`, time-boxed 15/30/60m Owner grant, `DiagnosticsOnly`/`ReadOnlyConfig`/`GuidedRemediate` scope enforcement, TTL expiry, instant `[REVOKE NOW]` fence, live Owner banner, & immutable `audit_events`) (`SupportBrokerTests` 1/1) |

## Phase 5 — Food Delivery Integrations, Commissary & On-Premise Intelligence

| Step | Scope | Status | Verification Gate |
| --- | --- | --- | --- |
| `5.1` | Opt-In Aggregator Gateway (`Zomato`, `Swiggy`, `ONDC`, `UberEats`, `DoorDash`) | `VERIFIED_END_TO_END` | `013_AggregatorsAndReconciliation.sql`, `AggregatorGatewayService` (Mode A `403` disable, zero local CRM export, all 5 `IAggregatorAdapter` plugins, HMAC/Ed25519 `<5m` + `409` replay guard, `NEEDS_SKU_MAPPING` quarantine, 2-way 86 + Busy Mode, Rider OTP, & Settlement CSV discrepancy detection) (`AggregatorWebhookSecurityTests` 1/1, `AggregatorGatewayAndReconTests` 1/1) |
| `5.2` | Commissary / Central Kitchen, Franchise Locks & Reservations | `VERIFIED_END_TO_END` | `014_CommissaryAndReservations.sql`, `CommissaryAndFranchiseService` (indent -> batch -> dispatch -> receipt variance recon + audit, `CORPORATE_LOCKED` 403 / `PRICE_FLEXIBLE` / `OUTLET_LOCAL` RBAC governance, Reservations & Waitlist + VIP/Allergy KOT safety banner) (`FranchiseLockSecurityTests` 1/1, `CommissaryFranchiseAndReservationsTests` 1/1) |
| `5.3` | On-Premise Zero-PII Forecasting & Legacy CSV/Excel Importer | `VERIFIED_END_TO_END` | `OfflineForecastingEngine` (7-day zero-PII/zero-network seasonal + EWMA Prep Plan, BOM Suggested POs & Staffing forecast), `015_ImportBatches.sql`, `StagedLegacyImporterService` (Owner-only 403 gate across 6 domains: Menu/Customers/Stock/OpeningKhata/Employees/Suppliers, Dry-Run validation abort, `import_batch_id` tagging & atomic rollback + audit) (`ImporterAccessSecurityTests` 1/1, `ForecastingAndImporterTests` 1/1) |
