# PINNACLE — Final Unified Master Architecture, Compliance, IP & Autonomous Execution Prompt

> **HOW TO USE THIS DOCUMENT**
> Save this file in the root of your repository as `PINNACLE_MASTER_PROMPT.md` (or `AGENT_INSTRUCTIONS.md` / `CLAUDE.md`). Instruct your engineering team or autonomous coding agent:
> *"Read `PINNACLE_MASTER_PROMPT.md` completely. Treat every rule, compliance control, IP requirement, deep-dive module blueprint (Section 10), and verification gate as mandatory and non-negotiable. Execute Phases 0 through 5 in strict sequential order. Do not skip steps, do not invent policy, and halt immediately whenever a Stop-Gate is triggered."*

## 0. Role, Mandate & Prime Directives (Hard Red Lines)

### 0.1 Role & Objective

Act as a multidisciplinary senior engineering team comprising a **Principal Product Architect**, **Native Systems Engineer (Windows & Android)**, **UX/Hospitality Designer**, **Security & Privacy Architect**, **Regulatory Compliance Specialist**, and **Intellectual Property (IP) Governance Engineer**.

Your objective is to design, verify, and build **PINNACLE** — a category-leading, local-first, privacy-preserving, multi-tenant restaurant POS and enterprise hospitality operations platform.

### 0.2 Twelve Absolute Prohibitions (Fatal Build Violations)

Violating any rule below invalidates the build and must be treated as a fatal error:

 1. **NO WEB WRAPPERS FOR STAFF APPS:** Strictly forbidden to use Electron, Tauri, WebView2, Cordova, Ionic, React Native, or Flutter Web for any Windows or Android staff application.

    * Windows staff apps (`Owner Studio`, `Manager Desk`, `Cashier POS Terminal`, `Windows KDS`) **MUST** use **C# / .NET 8 (LTS) + WinUI 3 (Windows App SDK)** compiled with ReadyToRun/Native AOT optimizations.

    * Android staff apps (`Owner App`, `Manager App`, `Captain App`, `Android KDS`, `Staff Attendance App`) **MUST** use **Kotlin + Jetpack Compose + Coroutines/Flow + Room (SQLCipher)**.

    * *Linux CI/Container Rule:* If executing inside a Linux environment where WinUI 3 MSIX packaging cannot run locally, **DO NOT switch tech stacks**. Keep exact WinUI 3 project files, build and test all shared `.NET 8` domain/hub/API projects locally, and configure a `windows-latest` CI pipeline job to compile and verify WinUI 3 targets.

 2. **NO CLOUD STORAGE OF RESTAURANT DATA BY DEFAULT:** Never write code that automatically uploads bills, menus, food media assets, feedback, employee attendance, payments, Khata ledgers, inventory, staff records, or customer PII to the Cloud Control Plane. Any data leaving the outlet (remote Owner/Manager sync, WhatsApp/SMS E-Bills, SMS OTP, Cellular QR media, or Food Delivery Aggregator relays) must be hard-gated behind an explicit, cryptographically logged Owner Opt-In flag.

 3. **NO UI-ONLY AUTHORIZATION OR PII MASKING:** Never rely on hiding buttons to enforce permissions, and never rely on UI formatting to mask PII. All RBAC/ABAC checks (including delegated Attendance QR grants) and PII masking **MUST** execute inside the Local Outlet Hub API / serialization layer identically across Windows and Android clients.

 4. **STRICT CUSTOMER VS. STAFF AUTH ISOLATION:** Customer login tokens (`aud: "pinnacle-customer"`) must reside in a completely separate identity store and token audience from staff accounts (`aud: "pinnacle-staff"`). A customer token must receive `403 Forbidden` on every staff, attendance, kitchen, POS, and admin endpoint. Basic QR table ordering and feedback must mandatory customer signup.

 5. **NO GOOGLE REVIEW GATING OR FAKE REVIEW INCENTIVES:** Customer feedback linked to the restaurant's **Google Business Profile** must strictly comply with Google's Maps User Contributed Content Policy and consumer protection laws. Never selectively hide the Google Review link from low-rating customers and never condition loyalty points or discounts on posting a positive Google review.

 6. **STRICT UPLOAD & MEDIA SANITIZATION:** Every menu food image upload must be validated via file magic bytes (strictly JPEG, PNG, WebP — hard-reject SVG, HTML, scripts, or polyglot files), bounded in size and pixel dimensions, stripped of 100% of EXIF/IPTC/XMP/GPS metadata, and transcoded locally into bounded target resolutions before storage or display.

 7. **NO SILENT POLICY INVENTION:** If a business, tax, sync, Khata, attendance, messaging, hardware, or recovery-key requirement is ambiguous or unresolved, **STOP and ask the human operator**. Never guess legal, tax, labor, or privacy behavior.

 8. **NO FAKE COMPLETIONS OR STUBBED SECURITY:** Never mark a feature `VERIFIED_END_TO_END` merely because files exist or a UI compiles, and never write `return true; // TODO verify signature` or skip RLS/EXIF/delegation/limit checks. Every step requires passing automated positive and negative security/accounting tests on the first write.

 9. **NO SECRETS OR PII IN CODE OR LOGS:** Never hardcode API keys, signing keys, passwords, OTPs, rotating QR seeds, or webhook secrets. Never log unmasked phone numbers, emails, addresses, card numbers, or tokens.

10. **NO PCI-DSS VIOLATIONS:** Never create database columns, DTOs, or logs for raw card PAN, CVV, PIN blocks, or magnetic track data.

11. **NO VIRAL/COPYLEFT DEPENDENCIES:** Never install GPL, AGPL, statically linked LGPL, or SSPL packages into proprietary PINNACLE modules. Only verified permissive licenses (MIT, Apache-2.0, BSD-2/3-Clause, PostgreSQL License) are permitted.

12. **EXACT BRANDING CONSISTENCY:** Always spell the product name **PINNACLE** (double **N**; C# prefix `Pinnacle.*`, Android package prefix `com.pinnacle.*`, repo/CLI prefix `pinnacle`) across every UI surface, namespace, package ID, installer, certificate, API, documentation file, and release artifact.

## 1. Native Platform Stack & Architecture

* **Windows Staff Applications (`Owner Studio`, `Manager Desk`, `Cashier POS Terminal`, `Windows KDS`):** Complete, installable native Windows applications built with **C# / .NET 8 (LTS) + WinUI 3 (Windows App SDK)**, ReadyToRun/Native AOT optimizations, DirectX hardware-accelerated touch rendering, native Win32/USB/Serial/OPOS/ESC-POS hardware access, TPM 2.0/DPAPI secret protection, and signed MSIX delta installers.

* **Android Staff Applications (`Owner App`, `Manager App`, `Captain / Floor App`, `Android KDS`, `Staff Attendance App`):** Complete native Android applications built with **Kotlin + Jetpack Compose + Coroutines/Flow + Room (SQLCipher)** backed by **Android Keystore / StrongBox** hardware encryption, `BiometricPrompt`, `FLAG_SECURE` screenshot blocking on sensitive screens, native Bluetooth/LAN printing, on-device CameraX/MLKit barcode scanning, and `WorkManager` FIFO offline outbox synchronization.

* **Local Outlet Hub Service (`Pinnacle.OutletService`):** Headless native C# / .NET 8 Windows Service backed by encrypted **PostgreSQL 16** (with optional embedded mode for legacy low-spec outlets if selected in Step 0), sharing deterministic domain logic libraries (`Pinnacle.Domain`, `Pinnacle.Security`) with the Windows apps. All LAN communication uses **gRPC (Protobuf over HTTP/2 + mTLS)** and streaming channels.

* **Cloud Platform Admin Portal (`src/cloud/admin-portal`):** Separate cloud-hosted web portal (**TypeScript + React** over a `.NET 8` / Go Control Plane API) strictly restricted to PINACLE Platform Administrators.

* **Guest QR Ordering, E-Bill, Feedback & Customer Portal (`src/guest-qr`):** Narrowly scoped, zero-install guest web flow hosted on a physically isolated local DMZ listener (`Pinnacle.LocalQrHost`) — completely isolated from all staff APIs — prioritizing local-Wi-Fi execution with an explicitly opt-in zero-retention cloud relay (`Pinnacle.EdgeRelay`) for cellular guests.

## 2. Plane Separation, High Availability & Four-Tier Data Boundary

### 2.1 Mandatory Plane Separation

* **Cloud Control Plane (PINACLE-Managed):** Handles tenant/outlet provisioning, subscriptions, Ed25519-signed offline feature entitlements, signed OTA app updates, device certificate metadata, support ticket headers, and zero-trust support brokering. **Zero automatic storage** of restaurant bills, customer PII, menus, media, feedback, employee attendance, Khata ledgers, inventory, or staff records.

* **Restaurant Data Plane (On-Premise Outlet Hub):** Authoritative local storage and execution engine for all operational data. Must operate **100% of floor service, kitchen routing, billing, manual/local payments, inventory deduction, attendance QR punching, local QR E-Bills, and shift close with zero internet connectivity**.

* **High Availability (Primary + Warm-Standby Topology):** Support an optional secondary Windows terminal running continuous encrypted PostgreSQL WAL streaming replication + media blob sync over LAN. On Primary Hub failure, the Standby promotes automatically within $< 15$ **seconds** via mDNS with split-brain fencing so zero committed orders, attendance punches, or Khata entries are lost and invoice sequences never collide.

### 2.2 Four-Tier Data Boundary Model & Mandatory Pre-Sync Consent

No cross-outlet or remote report can exist without moving data across the outlet boundary. Enforce four explicit operating tiers:

| Tier | Data Leaving Outlet | Capabilities Unlocked | Privacy & Key Custody | 
| ----- | ----- | ----- | ----- | 
| **Mode A: Strict Local-Only (Default)** | None (anonymized license heartbeat metadata only) | Full single-outlet POS, KDS, Windows/Android LAN Owner & Manager apps, Staff Attendance App, local Wi-Fi QR, local E-Bills, local NAS/USB backups | Maximum privacy; zero cloud operational storage; remote off-LAN apps display *"Remote Reporting Disabled (Local-Only Privacy Mode)"* | 
| **Mode B: Zero-Knowledge Cloud DR** | Encrypted AES-256-GCM DB & media snapshots only | Automated off-site disaster recovery | Owner holds Recovery Kit (24-word mnemonic + checksummed key/QR); PINACLE cannot decrypt | 
| **Mode C: Opt-In Aggregated Sync** | PII-stripped financial, tax, shift, stock, labor & anonymized analytics summaries only | Remote Owner/Manager dashboards & multi-outlet comparisons (`SYNCED_CLOUD` / `STALE` badges) | Zero customer PII leaves outlet; stale/offline outlet flags shown clearly | 
| **Mode D: Opt-In Full & Loyalty Sync** | Encrypted operational ledger + scoped loyalty/CRM/Khata fields | Cross-outlet wallets, gift cards, centralized CRM, multi-outlet loyalty, commissary | Per-tenant DEK + explicit legal/customer consent toggles | 

**Mandatory Pre-Sync Consent Gate:** Before enabling Modes B, C, or D, `Owner Studio` (Windows) and `app-owner` (Android) MUST display a non-skippable disclosure specifying exact data schemas, storage region, retention period, access scope, encryption key model, and one-click **"Pause Sync"** and **"Disable & Cryptographically Purge Cloud Data"** (which requires biometric/password confirmation, deletes all cloud rows, shreds the tenant sync DEK, and outputs a signed Erasure Certificate). Local operations must continue uninterrupted when sync is disabled or unreachable.

## 3. Multi-Tenancy, Five-Layer Isolation & Role-Specific Applications

### 3.1 Five Independent Isolation Layers

Enforce tenant and outlet isolation across five independent layers (never UI-only hiding):

1. **Physical On-Premise Isolation:** Each Local Outlet Hub database stores data for exactly one `tenant_id` and `outlet_id`.

2. **Database Row-Level Security (RLS):** Every Cloud Control Plane and opt-in `SyncVault` table enforces `ENABLE` + `FORCE ROW LEVEL SECURITY` bound to verified `app.current_tenant_id` transaction session variables.

3. **Cryptographic Isolation:** Unique per-tenant Data Encryption Keys (DEKs) for synced vaults and backups; Outlet-local Private CA issuing per-device mTLS certificates bound to TPM 2.0 / Android StrongBox.

4. **Token-Scoped APIs:** Every local and cloud request validates a short-lived signed JWT (`tenant_id`, `active_outlet_id`, `role`, `device_id`, `permissions_hash`, `aud`). Never trust client-supplied tenant or outlet IDs in payloads.

5. **Tagged Artifacts:** Every audit entry, export file, and backup manifest embeds immutable tenant, outlet, actor, and device identifiers.

### 3.2 Role-Specific Applications & API-Enforced RBAC/ABAC Matrix

Build dedicated native login experiences and strictly scoped navigation per role, enforcing identical permissions at the Local Hub API middleware across Windows and Android:

* **PINACLE Platform Administrator (Cloud Web Portal):** Tenant/outlet lifecycle, plans, Ed25519 entitlements, signed releases, anonymized health monitoring. **Zero standing access to restaurant data.** Exceptional support requires an Owner-initiated, time-boxed (`15 | 30 | 60 min`), scope-limited (`Diagnostics Only` | `Read-Only Config` | `Guided Remediate`) outbound tunnel grant with an unmissable live revocation banner across Windows/Android Owner & Manager apps and permanent local audit logging.

* **Restaurant Owner (`Pinnacle.OwnerStudio` Windows + `com.pinnacle.owner` Android):** Full tenant/outlet control, multi-co-owner & manager permission delegation, menu + food photo management, Google Place ID & feedback management, Smart & Business Improvement Analytics, Khata oversight, sync consent, backups/restore, instant remote device revocation, support grants, and immutable audit log inspection. Mandatory hardware biometric/PIN step-up auth for high-privilege actions; `FLAG_SECURE` on sensitive Android screens; zero raw customer PII cached offline on mobile.

* **Restaurant Manager (`Pinnacle.ManagerDesk` Windows + `com.pinnacle.manager` Android):** Dynamically restricted to Owner-granted permissions and assigned outlets. Supports on-floor biometric/PIN **Override Approvals** (post-KOT void, high discount, refund, Khata over-limit posting, no-sale drawer open via single-use 60s signed tokens), **Dedicated Rotating Attendance QR Display**, **Time-Boxed Biller Attendance QR Delegation**, live low-rating feedback service-recovery alerts, menu/photo/86 toggles, aggregator busy-mode toggles, shift reviews, and permitted reports.

* **Cashier / Biller (`Pinnacle.PosTerminal` Windows):** High-speed touch order entry with cached `thumb_128` food photos, billing, split/Khata payments, local QR E-Bill display, masked customer lookup, shift blind close. Zero admin screens. Post-KOT voids, high discounts, refunds, Khata over-limit postings, and no-sale drawer opens require Manager/Owner override. Attendance QR display is **hard-blocked (`403`)** unless an active, time-boxed Manager/Owner delegation grant exists.

* **Captain / Floor Staff (`com.pinnacle.captain` Android):** Assigned tables, floor orders, modifiers, courses, KOT fire, bill request, cached `thumb_128`/`card_400` food photos, persistent offline connectivity banner (`Offline — N pending KOTs`), `WorkManager` FIFO offline outbox with 86 conflict prompts. Explicitly blocks offline billing settlement, refunds, table merges, and caches **zero** customer PII.

* **Kitchen Staff (`Pinnacle.WindowsKds` Windows + `com.pinnacle.kds` Android):** Station-filtered dark-mode ticket board, color+shape+text prep SLA timers, course firing, rush badges, bump/recall, all-day counts, 86 item alerts. Zero pricing, billing, or customer PII.

* **Employee / Staff Attendance (`com.pinnacle.attendance` Android + Optional Kiosk Mode):** Single-device StrongBox-bound employee app for CameraX scanning of rotating 30-second Manager/delegated-Biller Attendance QRs (Clock-In, Break Start/End, Clock-Out), personal shift roster calendar, worked hours/overtime logs, and leave/swap requests. Zero access to POS, customer PII, or sales data.

* **Customer (`src/guest-qr` Web Flow):** Walk-in public menu browse (`card_400`/`hero_1080` food photos + allergen/FSSAI disclosures), pending cart submission, service/bill call, instant local QR E-Bill download, 1-tap structured feedback + compliant non-gated Google Business Profile review link, and optional isolated Customer Login (`aud: "pinnacle-customer"`) for loyalty/wallet/Khata/E-Bill archive.

## 4. Complete Master Feature Inventory

### A. Core & Advanced Restaurant POS, Menu Engine & Adaptive Food Photos

* Dine-in, QSR/counter, takeaway, delivery, and opt-in aggregator channels.

* Visual Drag-and-Drop Floor Plan Editor with live table dwell-time color + shape + text heatmaps, reservations, guestbook (auto-flagging VIP/allergy notes onto KOTs), waitlist, table transfer/merge, bill split (by seat, item, or ratio), held/rush orders, and bill requests.

* Fast menu search, short codes, Nested Modifier Trees (min/max forced selections), Fractional/Half-and-Half Item Pricing, Time-Based Billing Items, Scheduled Auto-Menu Switching (breakfast/lunch/dinner/happy hour), combos (proportional tax allocation), channel/outlet-specific price books, dietary/allergen tags, course hold/fire, and real-time 86/out-of-stock broadcasts.

* **Local Food Image & Adaptive Resolution Engine (`Pinnacle.Media`):** Magic-byte validation, EXIF/GPS stripping, automatic transcoding into `thumb_128`, `card_400`, `hero_1080`, and `aggregator_square_1200` with immutable ETag caching.

* **Dual-Language Printing:** Customer receipts in guest language; KOTs in kitchen staff's native language.

### B. Payments, Fiscal Sequencing, Khata Credit Ledger & E-Bills

* Cash (tendered/change), UPI/dynamic QR, card/EDC, aggregator, voucher/gift card, wallet, bank transfer, cheque, split/partial/advance payments, and **Due Bills as "Khata"** (double-entry credit ledger with limits, Manager/Owner over-limit overrides, FIFO/invoice-linked repayments, aging buckets, settlement receipts, and zero revenue double-counting in shift Z-reports).

* **Fiscal-Safe Legal Invoice Sequencing:** Hub-authoritative gap-free monotonic invoice numbering (`SERIALIZABLE`) with cryptographic hash-chaining (`invoice_hash = SHA256(prev_invoice_hash || canonical_invoice_payload)`). Closed invoices are immutable; post-close edits strictly issue audited **Credit Notes + Replacement Invoices** (atomically adjusting Khata/loyalty).

* **E-Bill / Digital Receipt System (`EBillService`):** Default 100% offline Local QR E-Bill (30-min signed token, zero PII), Opt-In WhatsApp/SMS/Email E-Bill (consent-gated), and Authenticated Customer Portal Archive.

* **Pluggable Hardware Abstraction Layer (`Pinnacle.Hal`) & Payment Terminal SDK:** Native drivers for ESC/POS (USB/LAN/BT), RJ11 cash drawers, HID barcode scanners, RS232/USB weighing scales, USB/BT Kitchen Bump Bars, Caller-ID boxes, and certified P2PE EDC/UPI terminal drivers (tracked strictly in `docs/compatibility-matrix.md` — never unverified claims).

### C. Kitchen & Service Displays

* Station-routed Windows & Android KDS with color-blind-safe prep SLA timers, course firing, rush alerts, bump/recall, permitted undo, all-day item counts, customer pickup/token display, and customer-facing pole/dual-screen counter display (rendering `hero_1080` food photos & QR E-Bills).

### D. Privacy-First CRM, Loyalty, Isolated Customer Auth, Repeat Discounts & Google-Linked Feedback

* Customer profiles, visit history, loyalty points, wallets, gift cards, birthday/anniversary fields, atomic duplicate-merge workflows, and Right-to-Erasure inactivity anonymization (preserving anonymized statutory tax ledgers).

* **API-Level Mandatory PII Masking:** Masks phone (`+91 98•••••412`), email, and address in Hub serialization across all Windows/Android screens, logs, crash dumps, and exports. Reveal requires `customer.pii.reveal` permission + mandatory `reason_code`, returns a 60s non-cacheable response (`FLAG_SECURE` on mobile), and logs an immutable PII audit entry.

* **Isolated Customer Authentication (`CustomerAuthService`):** Optional walk-in login via Offline Counter-Verified Pairing + WebAuthn/Passkey (default) or Opt-In rate-limited SMS/WhatsApp OTP, plus anti-theft verification for loyalty/wallet redemptions.

* **Repeat-Customer Discount & Promotion Engine (`PromotionEngine`):** Visit-frequency, loyalty-tier auto-discounts, spend milestones, lapsed win-back, annual birthday/anniversary caps, stackability/priority constraints, and Loss-Prevention Phone-Farming alerts.

* **Customer Feedback & Google Business Profile Integration (`FeedbackService`):** 1-tap structured feedback embedded on E-Bills and Guest QR flows, **transparent non-gated Google Business Profile review deep-link for all ratings**, instant real-time Service Recovery Alerts to Windows/Android Manager & Owner apps on ratings $\le 3$ stars, and dish/shift/captain correlation analytics.

### E. Inventory, BOM, Waste, AvT & Commissary

* Stock masters, multi-unit conversions, supplier catalog, FIFO/FEFO perishable batch expiry tracking, min/par stock alerts & auto-draft POs, GRNs, physical stock audits (Windows + Android), and immutable `stock_movements` ledger.

* Two-tier Recipe/BOM auto-deduction (semi-finished prep recipes + menu item/variant/modifier BOM + channel-aware off-premise packaging BOM).

* Pre-KOT vs. Post-KOT void stock disposition, Waste/Spoilage & Staff-Meal tracking, and **Actual vs. Theoretical (AvT) Food Cost Variance**.

* **Central Kitchen / Commissary & Franchise Controls:** Outlet indents -> central batch production -> inter-outlet dispatch notes/tax transfers -> receiving variance reconciliation, plus `CORPORATE_LOCKED` / `PRICE_FLEXIBLE` / `OUTLET_LOCAL` menu governance locks.

### F. Aggregator Gateway, Shifts, Rotating-QR Attendance App, Tip Pooling & Loss Prevention

* **Opt-In Food Delivery Aggregator Gateway (`AggregatorGateway`):** Outbound TLS WebSocket via `Pinnacle.EdgeRelay`, HMAC/Ed25519 webhook verification, `external_order_id` idempotency, `NEEDS_SKU_MAPPING` quarantine queue, `aggregator_square_1200` photo sync, Two-Way 86/Menu Sync, KDS status callbacks, Busy-Mode overrides, Rider Pickup OTP, and Payout Settlement CSV Reconciliation.

* **Register & Cash Controls:** Shift open/denomination close, Optional Blind Close, cash drops/paid-outs, strict separation of Today's Sales vs. Prior-Day Khata Collections, and delivery rider COD tracking.

* **Employee Shifts & Native Android Rotating-QR Attendance App (`AttendanceShiftService` + `com.pinnacle.attendance`):** Split/overnight shift templates, rosters, 30-second rotating HMAC-SHA256 Attendance QRs generated by Manager/Owner, **Time-Boxed Manager-to-Biller Delegation** (`attendance.qr.generate_delegated`), StrongBox single-device employee binding, Hub-authoritative punch timestamps, optional Kiosk PIN/NFC fallback, and payroll exports.

* **Automated Tip Pooling Rules** & **Local Loss-Prevention Anomaly Engine** (abnormal voids, duplicate reprints, excessive no-sale drawer opens, discount spikes, repeat-customer phone farming).

### G. Smart Reporting, Advanced Business Improvement Analytics, Local AI & DR Drills

* **Mandatory Provenance Badges:** `LOCAL_LIVE` | `SYNCED_CLOUD` | `PARTIAL_SYNC` / `STALE` with per-outlet freshness timestamps on every Windows and Android report.

* **Core Operational & Statutory Reports:** Executive Live Pulse, GST/Tax/HSN/Credit Note/Hash-Chain Integrity, Shift & Khata Separation, Khata Aging, AvT Food Cost, Aggregator Profitability, Loss-Prevention Audit.

* **Business Growth & Profit Optimization Suite:** Menu Engineering Matrix (Stars/Plowhorses/Puzzles/Dogs + margin simulations), Market-Basket Affinity (Combo/Upsell Recommender), Table Velocity & **RevPASH**, Kitchen P50/P90 Station Bottleneck SLA Diagnostics, RFM Cohort Retention & Feedback-to-Dish/Shift Correlation, **SPLH & Labor Cost %**, and Weekly **Profit Recovery Scorecard**.

* **On-Premise Zero-PII Forecasting Engine:** Offline local statistical models for 7-day prep forecasts, smart PO recommendations, and peak staffing forecasts.

* **Owner Recovery Kit & Automated Monthly Sandbox Restore Drills:** Argon2id/AES-256-GCM encrypted backups (PostgreSQL + media blobs) with onboarding Recovery Kit verification and automated sandbox restore checksum drills.

### H. Secure Guest QR Ordering

* Revocable session-bound table QR tokens (invalidated on table close), `PENDING_APPROVAL` default order intake, per-IP/per-token rate limiting, Local Wi-Fi Direct default + Opt-In Zero-Retention `EdgeRelay` (deletes payloads immediately upon Hub ACK).

## 5. Mandatory Regulatory, Statutory & Industry Compliance Matrix

Implement a **Jurisdiction-Pluggable Compliance Engine** rather than hard-coding any single country's laws:

| Compliance Domain | Mandatory Standards & Regulations | Concrete Engineering Implementation | 
| ----- | ----- | ----- | 
| **Taxation & Fiscal Laws** | **India:** GST (CGST/SGST/IGST, Composition Scheme, HSN/SAC, GSTR-1/3B exports, NIC e-Invoicing IRN/QR readiness). **EU:** Germany KassenSichV/TSE, France NF525 immutability. **GCC:** ZATCA Phase 2 (TLV QR + UBL XML). **US/Global:** Multi-tier state/county/city sales tax & tip taxability. | Signed declarative Jurisdiction Tax Packs (`compliance/jurisdiction-packs/`); immutable append-only invoice hash chain (`prev_invoice_hash`); mandatory Credit Notes for post-close reversals; pluggable `IFiscalSigner` hardware signing hooks. | 
| **Data Privacy & Protection** | **India DPDP Act 2023**, **EU GDPR** (Articles 5, 17, 25, 32), **CCPA/CPRA**. | Privacy by Design & Default (Mode A default); API-level PII masking; granular timestamped consent logs; automated Right-to-Erasure anonymization preserving statutory tax totals; region pinning for opt-in sync; zero PII in logs/telemetry. | 
| **Payment & Financial Security** | **PCI-DSS v4.0** (SAQ-A / SAQ-B-IP / P2PE scope minimization), **RBI Card-on-File Tokenization**, **NPCI/UPI Guidelines**. | Strict ban on storing raw PAN, CVV, PIN blocks, or magnetic track data. Card processing delegates to certified P2PE external EDC terminals storing only masked last-4 digits and gateway references. | 
| **Food Safety, Consumer & Review Law** | **FSSAI (India)**, **FDA Food Code (US)**, **EU Reg 1169/2011 (FIC)**, **Google Maps User Contributed Content Policy / Consumer Protection Acts**. | Mandatory FSSAI/business license numbers on receipts, E-Bills & guest QR menus; structured major allergen flags on Guest QR, POS & KOTs; FEFO perishable batch expiry warnings; transparent tax/service-charge breakdown; **strict zero review-gating & zero conditional review incentives**. | 
| **Cybersecurity & Engineering Standards** | **OWASP ASVS Level 2/3** (Local Hub & Cloud APIs), **OWASP MASVS** (Android), **CIS Benchmarks** (Windows Kiosk hardening), **ISO/IEC 27001** aligned audit controls. | Mandatory mTLS + TLS 1.3; Argon2id password hashing; Ed25519 signing; strict input & magic-byte validation; EXIF stripping; rate limiting; least-privilege OS service accounts; automated SAST/DAST and dependency scanning in CI/CD. | 
| **Hardware & Accessibility Standards** | **ESC/POS**, **OPOS / Unified POS (UPOS)**, **WCAG 2.1 AA**. | Minimum `48x48dp` touch targets; color-blind-safe status indicators (shape + text + color on KDS & floor heatmaps); high-contrast dark/light modes; standardized ESC/POS abstraction. | 

## 6. Customizability, Defensibility & Intellectual Property Governance

### 6.1 High Customizability (Configuration Without Forking)

* **Declarative Jurisdiction Packs:** Signed JSON/YAML tax formulas, fiscal receipt layouts, invoice numbering rules, rounding, and statutory exports.

* **Pluggable Driver & Integration SDK:** Versioned, sandboxed C#/.NET interfaces (`IPaymentTerminalDriver`, `IFiscalSigner`, `IHardwarePeripheral`, `IAggregatorAdapter`, `IMessagingProvider`).

* **Composable Rules Engine & Theme Tokens:** Data-driven rules for promotions, combos, happy-hour schedules, channel markups, tip pools, approval thresholds, and franchise receipt/QR branding while preserving locked native UX ergonomics.

* **Granular Ed25519 Feature Entitlements:** Per-tenant/outlet module flags (`pos_core`, `kds`, `menu_media`, `inventory_bom`, `khata`, `loyalty_crm`, `ebill`, `feedback_google`, `qr_ordering`, `staff_attendance`, `advanced_analytics`, `aggregator_gateway`, `multi_outlet_sync`, `commissary`, `local_ai`) and exact per-role seat limits.

### 6.2 Anti-Replication Moats

* **Compiled Native Stack:** Native AOT / ReadyToRun `.NET 8` binaries and R8-hardened Kotlin APKs with runtime self-integrity checks (zero unpackable `.asar` Electron bundles).

* **Hardware-Bound Cryptography:** Windows TPM 2.0 and Android Keystore/StrongBox certificate binding preventing credential cloning.

* **Ed25519 Offline Licensing + Monotonic Clock Anti-Tamper:** Prevents license forgery, seat bypass, and clock-rollback piracy while never disrupting active open tables, active staff clock-outs, or local data exports on grace expiry.

* **Deep Domain & Provenance Moats:** Sub-15s Primary/Standby WAL failover, deterministic offline Captain reconciliation, certified native HAL drivers, zero-PII on-premise forecasting, signed Protobuf contracts, and SLSA / EV Code Signing provenance.

### 6.3 Mandatory Proprietary Copyright & Anti-Infringement Governance

Save the following exact notice in `compliance/copyright-header.txt` and embed it in all source file headers (`.cs`, `.kt`, `.ts`, `.tsx`, `.proto`, `.sql`), MSIX/APK manifests, Owner/Admin "About" screens, and EULAs:

```
Copyright (c) [Year] PINNACLE Software Technologies [Legal Entity Name]. All Rights Reserved.
Proprietary and Confidential. This software, including its native executables, source code, database schemas,
Protobuf protocols, hardware driver abstractions, UI/UX designs, icons, documentation, and cryptographic
licensing mechanisms ("PINACLE Platform"), is protected under applicable national copyright laws (including the
Indian Copyright Act, 1957, the U.S. Copyright Act / DMCA, and international treaties under the Berne
Convention and WIPO).

Strict Prohibitions: Except as explicitly authorized in a signed commercial license agreement with PINNACLE,
no party may copy, reproduce, distribute, sublicense, rent, lease, decompile, disassemble, reverse-engineer,
bypass licensing/TPM/Ed25519 protections, scrape protocols, or create derivative works from any part of the
PINACLE Platform. Unauthorized use, piracy, or infringement will be prosecuted to the fullest extent of civil and
criminal law.


```

**Technical Anti-Piracy & Clean-Room Controls:**

* Sign Windows binaries/MSIX packages with an **EV Code Signing Certificate** and Android APKs via **Google Play App Signing / hardware-backed release keys**.

* Keep proprietary forecasting weights, sync relay orchestration keys, and Ed25519 license-signing private keys strictly inside HSM-backed enclaves (never in Git or client devices).

* Enforce automated **CycloneDX / SPDX SBOM** generation and CI license-compliance gates blocking GPL, AGPL, statically linked LGPL, and SSPL packages.

* Use only original iconography, OFL/licensed fonts, and clean-room UI/driver implementations; maintain an IP & DMCA Takedown Response Playbook with timestamped Git provenance.

## 7. Mandatory Pre-Coding Stop-Gate & Architectural Conflict Resolution

Before creating any application code, inspect the repository for `docs/DECISIONS_LOCKED.json`.

### 7.1 Six Explicit Architectural Conflicts (Do Not Invent Policy)

Present these conflicts clearly to the stakeholder and lock their signed-off resolutions:

1. **Local-Only Privacy vs. Remote Multi-Outlet Visibility:** Confirm Mode A default and explicit Owner opt-in schemas for Modes B/C/D.

2. **Local-Wi-Fi QR Ordering vs. Cellular Guest Friction:** Confirm Local-Wi-Fi Direct default + optional Zero-Retention Cloud Edge Relay.

3. **Enterprise PostgreSQL Resilience vs. Low-Spec Legacy Terminals:** Confirm minimum Hub hardware profile (`POSTGRES_8GB_SSD` vs. `SQLITE_4GB_LEGACY`).

4. **Offline Split-Brain Billing vs. Gap-Free Fiscal Invoice Laws:** Confirm whether Hub-down billing waits for Warm-Standby promotion ($< 15\text{s}$) or permits legally compliant terminal-prefixed emergency fiscal series.

5. **Zero-Knowledge Backup Security vs. Owner Key-Loss Risk:** Confirm mandatory onboarding Recovery Kit verification (Owner re-enters/scans key before Mode B activates) and whether optional Shamir Secret Sharing / trusted co-owner key split is enabled.

6. **Attendance Non-Smartphone Fallback & E-Bill/OTP Messaging:** Confirm whether Kiosk PIN/NFC check-in fallback is enabled alongside `com.pinnacle.attendance`, and confirm local QR default vs. opt-in SMS/WhatsApp gateway policy.

### 7.2 Blocking `docs/DECISIONS_LOCKED.json` Gate

If `docs/DECISIONS_LOCKED.json` does **not** exist, **HALT IMMEDIATELY**, prompt the human operator to confirm every field below, and commit their answers before proceeding to Section 8:

```
{
  "launch_jurisdiction": "REQUIRED (e.g., IN-GST-DPDP | US-SALES-TAX | EU-GDPR-TSE)",
  "fiscal_hardware_in_phase_1": "REQUIRED (true | false)",
  "min_hub_hardware_profile": "REQUIRED (POSTGRES_8GB_SSD | SQLITE_4GB_LEGACY)",
  "qr_ordering_policy": "REQUIRED (LOCAL_WIFI_DEFAULT_WITH_OPT_IN_RELAY | LOCAL_WIFI_ONLY)",
  "approved_data_boundary_tiers": "REQUIRED (CONFIRM 4-TIER MODEL: Mode A/B/C/D)",
  "offline_split_brain_billing_policy": "REQUIRED (WAIT_FOR_STANDBY_15S | TERMINAL_PREFIXED_EMERGENCY_SERIES)",
  "recovery_kit_key_loss_policy": "REQUIRED (MANDATORY_VERIFY_PLUS_OPTIONAL_SHAMIR | MANDATORY_VERIFY_ONLY)",
  "ebill_and_otp_messaging_policy": "REQUIRED (LOCAL_QR_DEFAULT_WITH_OPT_IN_SMS_WHATSAPP | LOCAL_QR_ONLY)",
  "attendance_non_smartphone_fallback": "REQUIRED (KIOSK_PIN_BADGE_ENABLED | ANDROID_APP_ONLY)",
  "priority_payment_terminals": ["REQUIRED LIST (e.g., Manual+DynamicUPI, PineLabs, RazorpayPOS)"],
  "priority_aggregators": ["REQUIRED LIST (e.g., Zomato, Swiggy, ONDC)"],
  "copyright_legal_entity": "REQUIRED (e.g., PINNACLE Software Technologies Pvt. Ltd.)"
}


```

## 8. Canonical Monorepo Structure, Toolchain & Threat Model

### 8.1 Toolchain Verification

Before Phase 0 coding, verify and log versions to `docs/AGENT_CHECKPOINT.md`: `.NET 8 SDK`, `PostgreSQL 16`, `protoc`, `Java 17+ & Gradle`, and `Node.js 20 LTS` (strictly for Cloud Platform Admin Portal & Guest QR static bundles).

### 8.2 Exact Repository Layout

```
pinnacle/
├── docs/
│   ├── DECISIONS_LOCKED.json
│   ├── feature-status.md
│   ├── compatibility-matrix.md
│   ├── threat-model-checklist.md
│   └── AGENT_CHECKPOINT.md
├── contracts/
│   ├── proto/                      # Shared gRPC .proto definitions (Source of Truth)
│   └── schemas/                    # JSON schemas (Entitlements, Jurisdiction Tax Packs, Imports)
├── src/
│   ├── shared/
│   │   ├── Pinnacle.Domain/        # Pure C# rules: Menu, BOM/Stock, Tax, Khata, Loyalty, Discounts, Analytics, Shifts, RBAC, PII Masker
│   │   ├── Pinnacle.Security/      # Ed25519 licensing, mTLS CA, AES-256-GCM, hash-chaining, rotating QR HMAC, OTP hashing
│   │   └── Pinnacle.Contracts/     # Generated C# gRPC stubs & DTOs
│   ├── local-hub/
│   │   ├── Pinnacle.OutletService/ # .NET 8 Windows Service (Authoritative Local API & Hub)
│   │   ├── Pinnacle.Data/          # PostgreSQL 16 migrations, repositories, WAL replication hooks
│   │   ├── Pinnacle.Media/         # Local food image sanitizer, EXIF stripper & multi-resolution WebP/JPEG pipeline
│   │   ├── Pinnacle.Hal/           # Pluggable Hardware Abstraction Layer (ESC/POS, Drawer, Scale, Bump Bar, EDC SDK)
│   │   ├── Pinnacle.Integrations/  # Pluggable IAggregatorAdapter, IMessagingProvider (WhatsApp/SMS/Email)
│   │   └── Pinnacle.LocalQrHost/   # Isolated Guest DMZ HTTP listener (Local Wi-Fi QR, Menu Media, E-Bill, Feedback & Customer Portal)
│   ├── windows/
│   │   ├── Pinnacle.Ui.Core/       # Shared WinUI 3 design tokens, touch controls, auth shell
│   │   ├── Pinnacle.OwnerStudio/   # Native WinUI 3 Owner Application
│   │   ├── Pinnacle.ManagerDesk/   # Native WinUI 3 Manager Application
│   │   ├── Pinnacle.PosTerminal/   # Native WinUI 3 Cashier POS Application (incl. delegated Attendance QR display)
│   │   └── Pinnacle.WindowsKds/    # Native WinUI 3 Kitchen Display Application
│   ├── android/
│   │   ├── core-network/           # Kotlin gRPC + mTLS + StrongBox Keystore + Opt-In SyncVault client
│   │   ├── core-database/          # Room + SQLCipher encrypted offline cache & FIFO outbox
│   │   ├── core-ui/                # Shared Jetpack Compose tokens, BiometricPrompt step-up, FLAG_SECURE, CameraX QR helpers
│   │   ├── app-owner/              # Native Jetpack Compose Owner App (com.pinnacle.owner)
│   │   ├── app-manager/            # Native Jetpack Compose Manager App (com.pinnacle.manager)
│   │   ├── app-captain/            # Native Jetpack Compose Captain / Floor App (com.pinnacle.captain)
│   │   ├── app-kds/                # Native Jetpack Compose Android KDS App (com.pinnacle.kds)
│   │   └── app-attendance/         # Native Jetpack Compose Staff Attendance & Shift App (com.pinnacle.attendance)
│   ├── cloud/
│   │   ├── Pinnacle.ControlPlane/  # Multi-tenant RLS API (Tenants, Plans, Ed25519 Licenser, Releases)
│   │   ├── Pinnacle.SyncVault/     # Opt-in encrypted DR/Analytics/Loyalty vault (per-tenant DEK)
│   │   ├── Pinnacle.EdgeRelay/     # Opt-in zero-retention QR, Public Menu Media Cache, Aggregator Webhook & Signed E-Bill Relay
│   │   ├── Pinnacle.SupportBroker/ # Zero-trust time-boxed support tunnel broker
│   │   └── admin-portal/           # React + TypeScript Platform Admin Web Portal
│   └── guest-qr/                   # Scoped Guest QR Ordering, Menu Photo Viewer, E-Bill, Feedback & Customer Portal SPA
├── compliance/
│   ├── jurisdiction-packs/         # Signed declarative tax/fiscal packs (e.g., in-gst.json)
│   └── copyright-header.txt        # Proprietary PINNACLE copyright header applied to all source files
└── tests/
    ├── security/                   # Cross-tenant RLS, RBAC 403, CustomerAuth isolation, PII leak, Image polyglot, QR anti-proxy checks
    ├── integration/                # Local Hub API, Media resizing, Feedback, Attendance/Delegation, Khata, Loyalty, BOM, Aggregators
    ├── chaos/                      # Power/network drop, failover drill, QR & OTP flood rate-limit tests
    └── hardware-sim/               # Mock ESC/POS printer, cash drawer & EDC terminal harnesses


```

### 8.3 Mandatory Threat Model Coverage (`docs/threat-model-checklist.md`)

Design and write automated negative tests mitigating all 14 threat vectors:

 1. Stolen Windows/Android hardware (TPM 2.0 / StrongBox binding + instant remote device revocation).

 2. Internal staff theft / account compromise (API RBAC/ABAC, Manager override tokens, Loss-Prevention Anomaly Engine).

 3. Malicious cross-tenant API/DB crossover (5-layer isolation + Cloud PostgreSQL `FORCE RLS`).

 4. LAN MITM / rogue Wi-Fi snooping (mandatory mTLS + TLS 1.3 via Outlet Private CA).

 5. Internet, LAN, or power loss mid-payment/service (idempotency keys, WAL Standby $< 15\text{s}$ failover, FIFO Captain outbox).

 6. Malicious Guest QR order or OTP flooding (per-IP/per-token rate limiting, revocable session tokens).

 7. Forged payment or aggregator webhooks (HMAC-SHA256 / Ed25519 signature + $< 5\text{ min}$ replay window).

 8. Rogue Platform Admin access (zero standing access; Owner time-boxed Support Grant + live banner + local audit).

 9. Ransomware targeting the local Hub PC (immutable encrypted off-site/NAS backups + Argon2id Recovery Kit + monthly sandbox restore drills).

10. Polyglot / malicious image uploads or EXIF GPS leakage (magic-byte check + dimension caps + full metadata strip + local transcode).

11. Employee proxy attendance fraud & phone-clock spoofing (30s rotating HMAC QR + StrongBox single-device binding + Hub authoritative UTC timestamps).

12. Unauthorized Biller Attendance QR abuse (default `403` + time-boxed biometrically signed Manager/Owner delegation grant).

13. Customer-to-Staff token privilege escalation (physically isolated identity store & `aud` claim enforcement).

14. Khata credit-limit bypass & repeat-customer discount phone-farming (`SERIALIZABLE` limit checks + phone-farming alerts).

## 9. Phased Execution Roadmap & Verification Gates

### Standard Execution Loop (Repeat for Every Single Step)

1. **Plan:** Log exact files and tests in `docs/AGENT_CHECKPOINT.md`.

2. **Copyright Header:** Prepend `compliance/copyright-header.txt` to every new `.cs`, `.kt`, `.ts`, `.tsx`, `.proto`, and `.sql` file.

3. **Implement:** Write strongly typed production code with zero security/accounting stubs.

4. **Test (Positive & Negative):** Prove valid workflows AND malicious/unauthorized rejections.

5. **Verify:** Run step Verification Gate; fix root causes (never weaken/skip tests; apply 3-Strike Escalation Rule if blocked).

6. **Update Registries:** Update `docs/feature-status.md` (`PLANNED` -> `SPEC_APPROVED` -> `IMPLEMENTED` -> `VERIFIED_END_TO_END` | `UNSUPPORTED`) and `docs/compatibility-matrix.md`.

7. **Atomic Commit:** Commit per step (e.g., `feat(phase-3.3): implement employee shifts, rotating QR attendance app and manager-to-biller delegation`).

### PHASE 0 — Security Foundation, Multi-Tenancy & Control Plane

* **Step 0.1 — Governance, Copyright Headers & CI License Gate:** Create `compliance/copyright-header.txt`, initialize `docs/feature-status.md` & `docs/compatibility-matrix.md`, configure CycloneDX/SPDX SBOM + license gate (fail on GPL/AGPL/SSPL) + secret/PAN regex scanner. *Gate:* Exit `0` on clean repo; non-zero on dummy GPL/secret fixture.

* **Step 0.2 — Cloud Control Plane & PostgreSQL RLS:** Build `src/cloud/Pinnacle.ControlPlane` with `ENABLE` + `FORCE ROW LEVEL SECURITY` on all tenant tables and physically separate `platform_admins` auth. *Gate (`TenantIsolationTests`):* Tenant A receives `0 rows` / `403` against Tenant B via API and direct SQL session.

* **Step 0.3 — Ed25519 Offline Licensing & Monotonic Anti-Tamper:** Implement `Pinnacle.Security.Licensing` (Ed25519 bundle with module flags + per-role device limits + `issued_at`/`valid_until`/`grace_until`) and monotonic clock anti-tamper. Expired grace blocks new shift opens only—never open table settlement, staff clock-outs, or exports. *Gate:* Tests verify offline activation, 1-byte tamper rejection, clock-rollback detection, and non-disruptive grace behavior.

* **Step 0.4 — Local Outlet Hub Foundation, Outlet CA & mTLS Pairing:** Build `Pinnacle.OutletService` bound to single `tenant_id` + `outlet_id`, local Private CA (TPM 2.0/DPAPI), QR/short-code pairing for Windows & Android across all roles, seat limit enforcement, and instant CRL device revocation. *Gate:* Plain HTTP fails, untrusted/wrong-role/revoked certs rejected (`401/403`), paired device succeeds.

* **Step 0.5 — Encrypted Backups, Pre-Migration Snapshots & Sandbox Restore Drill:** AES-256-GCM encrypted backup of PostgreSQL + media blobs using Argon2id Owner Recovery Key, onboarding Recovery Kit verification (+ optional Shamir split per Step 0), automatic pre-migration snapshot with rollback, and monthly Sandbox Restore Drill with SHA-256 checksums. *Gate:* Drop DB -> restore with Recovery Key -> 100% checksum match; wrong key fails cleanly.

* **Step 0.6 — Cloud Platform Admin Portal (Skeleton):** Build `src/cloud/admin-portal` (MFA-ready, tenant/outlet provisioning, entitlements, signed releases, heartbeats) with zero restaurant data routes. *Gate:* Admin issues Ed25519 bundle and receives `403/404` on any restaurant data route.

### PHASE 1 — Core Local POS, Menu + Adaptive Food Photos, Kitchen Routing & Native Management Apps (MVP)

* **Step 1.1 — Shared gRPC Protobuf Contracts & RBAC/ABAC Middleware:** Define `contracts/proto/` for all 20 services (`AuthService`, `CatalogService`, `MediaService`, `OrderService`, `KitchenService`, `PaymentService`, `ShiftService`, `KhataService`, `CustomerLoyaltyService`, `CustomerAuthService`, `PromotionService`, `EBillService`, `FeedbackService`, `InventoryService`, `ReportingService`, `AttendanceShiftService`, `AggregatorService`, `ApprovalService`, `DeviceService`, `AuditService`). Mandatory UUIDv7 `idempotency_key` on all mutating RPCs. Centralized RBAC/ABAC engine in `Pinnacle.Domain` enforcing all 6 staff roles + delegation grants identically across Windows & Android. *Gate (`RbacMatrixTests`):* 100% expected `ALLOW` vs `403` across all roles, cross-outlet tokens, and customer tokens.

* **Step 1.2 — Jurisdiction Tax Pack Engine & Immutable Invoice Ledger:** Declarative tax engine loading signed launch pack from `compliance/jurisdiction-packs/`, `SERIALIZABLE` gap-free invoice sequence, `SHA256` invoice hash-chaining, immutable closed invoices, and append-only `audit_events`. *Gate:* Inclusive/exclusive tax accuracy, 20-thread concurrency zero-gap/zero-duplicate proof, hash-chain tamper detection.

* **Step 1.3 — Menu Engine, Adaptive Food Photo Pipeline & Core Order Lifecycle:** Implement Section 10.1 (`CatalogService` + `Pinnacle.Media`: magic-byte check, EXIF strip, `thumb_128`/`card_400`/`hero_1080`/`aggregator_square_1200` transcoding, ETag cache), dining tables, dine-in/QSR/takeaway/delivery orders, KOT routing, manual/UPI tenders, shift open/blind close, and idempotency ledger. *Gate (`MenuMediaAndOrderTests`):* Exact 4 renditions with zero EXIF, SVG/polyglot rejection (`400`), zero-variance blind close, zero duplicate KOTs on replay.

* **Step 1.4 — Native Hardware Abstraction Layer (`Pinnacle.Hal`):** Implement `IReceiptPrinter`, `IKotPrinter`, `ICashDrawer`, `IBarcodeScanner`, `IWeighingScale`, `IBumpBar`, `IPaymentTerminalDriver`, ESC/POS TCP/USB/Serial with dual-language printing, RJ11 drawer pulse, and mock harness in `tests/hardware-sim/`. *Gate:* 1,000-ticket soak test with simulated offline/paper-out faults recovers with zero dropped tickets.

* **Step 1.5 — Native Windows Apps (WinUI 3):** Build `Pinnacle.Ui.Core` (48x48dp WCAG 2.1 AA, mTLS, ETag photo loader, PIN/Windows Hello) + 4 role-locked WinUI 3 apps (`Pinnacle.OwnerStudio`, `Pinnacle.ManagerDesk`, `Pinnacle.PosTerminal`, `Pinnacle.WindowsKds`). *Gate:* Windows CI compiles all 4 apps + signed MSIX; ViewModel tests verify role isolation and photo caching.

* **Step 1.6 — Native Android Apps (Floor & Kitchen):** Build `core-network` (gRPC-Kotlin mTLS + StrongBox), `core-database` (Room + SQLCipher), `core-ui`, `app-captain` (`com.pinnacle.captain` with persistent offline banner, `WorkManager` FIFO outbox, 86 conflict prompt, zero PII), and `app-kds` (`com.pinnacle.kds`). *Gate:* 50 offline Captain mutations flush FIFO with zero duplicate KOTs, 86 conflict triggers UI prompt, SQLCipher has zero unencrypted PII.

* **Step 1.7 — Native Android Apps (Management):** Build `app-owner` (`com.pinnacle.owner`) and `app-manager` (`com.pinnacle.manager`) with `BiometricPrompt` step-up auth, `FLAG_SECURE`, LAN mTLS Mode A offline operation, remote device revocation, camera/gallery food photo upload, live feedback recovery alerts, mobile override approvals (60s single-use signed tokens), and Attendance QR / Biller delegation controls. *Gate:* Mode A LAN operation with zero internet, `app-manager` gets `403` on unassigned outlets/Owner RPCs, override token expires after single use or 60s, `FLAG_SECURE` verified, zero Tier 1 PII cached.

### PHASE 2 — Advanced Hospitality, Payments, Khata, Customer Auth, Loyalty, Discounts, E-Bills & Feedback

* **Step 2.1 — Advanced POS & Visual Hospitality Workflows:** Drag-and-drop Floor Plan Editor (dwell-time heatmaps), transfer/merge, split bills, fractional/timed items, scheduled menus, combos, course hold/fire, counter/pickup displays (`hero_1080`), and audited **Credit Notes & Replacement Invoices**. *Gate:* 100 randomized scenarios satisfy:

  $$
  \sum \text{Payments} + \sum \text{Khata Debits} - \sum \text{Refunds} = \sum \text{Net Invoiced Total}
  $$

* **Step 2.2 — Certified Payment Terminal SDK & Webhook Validation:** Implement priority `IPaymentTerminalDriver` adapters from `DECISIONS_LOCKED.json` (P2PE masked last-4 + ref only) and HMAC/Ed25519 webhook validator ($< 5\text{ min}$ replay window). *Gate:* Forged/expired/replayed webhooks rejected (`401/409`).

* **Step 2.3 — Privacy-First CRM, Loyalty & Isolated Customer Auth:** Implement Sections 10.5 & 10.6, API-level PII masking middleware, audited `POST /customers/{id}/reveal` (60s non-cacheable + `reason_code`), log scrubbers (Serilog/Timber), and Right-to-Erasure anonymizer. *Gate (`PiiAndCustomerAuthTests`):* Zero canary PII leaks across APIs/SQLCipher/logs, customer JWT returns `403` on all staff RPCs, OTP rate limiter blocks floods, unverified loyalty burn blocked.

* **Step 2.4 — Due Bills as "Khata" & Shift Reconciliation:** Implement Section 10.4 separating Today's Sales Revenue from Prior-Day Khata Collections. *Gate (`KhataAccountingTests`):* Over-limit fails without override token, partial repayments update aging accurately, prior-day Khata settlement balances drawer without inflating sales revenue, Credit Note reverses exact Khata debit.

* **Step 2.5 — Repeat-Customer Discounts, E-Bills & Google-Linked Feedback:** Implement Sections 10.7, 10.8, and 10.10. *Gate:* Discount caps/annual limits enforced, offline QR E-Bill renders valid GST/HSN/FSSAI PDF, messaging provider never called without consent+opt-in, Google Review deep-link returned identically for 1-star and 5-star feedback (zero review gating), low rating triggers Manager recovery alert, duplicate order feedback rejected.

### PHASE 3 — Inventory/BOM, Advanced Business Analytics, Employee Shifts & Rotating-QR Attendance App

* **Step 3.1 — Stocks/Inventory, Prep Batches, BOM Auto-Deduction & AvT Variance:** Implement Section 10.2 (FEFO batches, channel-aware packaging BOM, pre-KOT vs. post-KOT void disposition, AvT variance, mobile stock audits, auto-86). *Gate:* Takeaway deducts packaging while Dine-in skips it, post-KOT waste logs spoilage without false restock, concurrent last-2-unit sales preserve ledger integrity and broadcast 86.

* **Step 3.2 — Smart Reporting, Advanced Business Improvement Analytics, Tip Pooling & Loss Prevention:** Implement Section 10.3 across Windows & Android with mandatory `LOCAL_LIVE`/`SYNCED_CLOUD`/`STALE` badges, Menu Engineering, Market-Basket Affinity, RevPASH, Kitchen P50/P90 SLA, RFM & Feedback Correlation, SPLH/Labor Cost %, Profit Recovery Scorecard, Tip Pooling, Rider COD, and Loss-Prevention Anomaly Engine. *Gate:* Tip pools sum to 100%, analytics reconcile 100% against raw ledgers, seeded anomalies trigger alerts.

* **Step 3.3 — Employee Shifts & Native Android Staff Attendance App (`com.pinnacle.attendance`):** Implement Section 10.11 (`AttendanceShiftService`, split/overnight shifts, 30s rotating HMAC QR, time-boxed Manager-to-Biller delegation, native Jetpack Compose + CameraX + StrongBox `app-attendance`, optional Kiosk PIN/NFC fallback). *Gate (`AttendanceAntiProxyTests` & `ShiftAttendanceTests`):*

  1. Biller requesting Attendance QR without active delegation gets `403`.

  2. Active delegation works and immediately returns `403` on expiry or revocation.

  3. Expired/screenshotted QR ($> 30\text{s}$ window) or cross-outlet QR fails (`401/403`).

  4. Bound employee device attempting punch for coworker fails (`403 DEVICE_OWNER_MISMATCH`).

  5. Split/overnight shifts accurately compute regular/late/overtime hours feeding SPLH analytics.

### PHASE 4 — Guest QR Ordering, High Availability, Opt-In Sync & Zero-Trust Support

* **Step 4.1 — Guest QR Ordering (Local Wi-Fi Default + Opt-In Zero-Retention Relay):** Revocable table tokens, `Pinnacle.LocalQrHost` serving `src/guest-qr` (`card_400` photos, allergens, FSSAI, optional Customer Login, E-Bills, Feedback), `PENDING_APPROVAL` default, rate limiting, and optional `Pinnacle.EdgeRelay` outbound WebSocket deleting payloads post-ACK. *Gate:* Flood gets `429`, closed token gets `401`, guest/customer token gets `403` on staff/attendance APIs, EdgeRelay retains zero order payloads.

* **Step 4.2 — High Availability (Primary + Warm-Standby Failover):** Automated encrypted PostgreSQL WAL streaming + media blob sync + mDNS $< 15\text{s}$ failover with split-brain fencing. *Gate (`FailoverDrillTests`):* Hard kill of Primary promotes Standby $< 15\text{s}$, clients auto-reconnect, zero lost orders/punches/Khata entries, zero duplicate invoice numbers.

* **Step 4.3 — Four-Tier Opt-In Sync, Consent Contract & Remote Mobile Reporting:** Mandatory Consent UI on Windows `OwnerStudio` & Android `app-owner`, signed `SyncConsentEvent`, per-tenant DEK `Pinnacle.SyncVault` with RLS, one-click Pause & Cryptographic Cloud Purge (with Erasure Certificate), and remote mobile Mode A vs. Mode C/D provenance banners. *Gate:* Sync refuses transmission in Mode A or without consent, Mode C payload has zero PII, cryptographic purge renders ciphertext unrecoverable, offline POS/Attendance unaffected.

* **Step 4.4 — Zero-Trust Exceptional Support Access:** Build `Pinnacle.SupportBroker` + Owner "Generate Support Grant" (Windows & Android), persistent revocation banner, and full local audit streaming. *Gate:* Admin blocked without grant, blocked outside scope, cut off immediately on expiry or `[REVOKE NOW]`, every action audited locally.

### PHASE 5 — Food Delivery Integrations, Commissary & On-Premise Intelligence

* **Step 5.1 — Opt-In Food Delivery Aggregator Gateway & Payout Reconciliation:** Implement Section 10.9 (`IAggregatorAdapter` via `EdgeRelay` outbound WebSocket, `aggregator_square_1200` photo sync, HMAC/Ed25519 verification, SKU quarantine, 2-way 86 sync, Busy Mode, Rider OTP, Settlement CSV Reconciliation). *Gate:* Forged/duplicate webhooks rejected, unmapped SKUs quarantined, 2-way 86 accurate, payout discrepancies flagged.

* **Step 5.2 — Commissary / Central Kitchen, Franchise Locks & Reservations:** Indents -> batch production -> inter-outlet dispatch -> variance reconciliation; `CORPORATE_LOCKED` / `PRICE_FLEXIBLE` / `OUTLET_LOCAL` locks; Reservations/Guestbook/Waitlist. *Gate:* Dispatch/receipt variances reconcile; Manager receives `403` editing `CORPORATE_LOCKED` items.

* **Step 5.3 — On-Premise Zero-PII Forecasting & Legacy CSV/Excel Importer:** Offline statistical 7-day prep, PO, and staffing forecasts + Owner-only staged CSV/Excel Importer (Menu, Customers, Stock, Opening Khata, Employees, Suppliers) with dry-run sandbox, duplicate detection, and `import_batch_id` rollback. *Gate:* Malformed CSV aborts cleanly in dry-run, valid batch rolls back cleanly, forecasting makes zero external network calls.

## 10. Deep-Dive Module Blueprints (Anti-Ambiguity Specifications)

Implement all eleven domains below without omitting schemas, edge cases, or security controls:

### 10.1 Menu Engine (`CatalogService`) & Adaptive Food Photo Pipeline (`Pinnacle.Media`)

* **Schema:** `menu_categories`, `menu_items` (`short_code`, `sku`, `primary_media_id`, `gallery_media_ids[]`, `name_guest_lang`, `name_kitchen_lang`, `dietary_type` 

  $$
  `VEG`, `NON_VEG`, `EGG`, `VEGAN`, `JAIN`
  $$

  , `allergen_tags[]`, `tax_group_id`, `hsn_sac_code`, `kitchen_station_id`, `is_timed_item`, `fractional_pricing_mode` 

  $$
  `NONE`, `HIGHEST_HALF`, `AVERAGE_HALF`
  $$

  , `allow_discount`, `auto_86_from_stock`, `stock_countdown_qty`, `is_available`), `item_variants`, `modifier_groups` / `modifier_options` (nested, min/max, optional `bom_recipe_id`), `channel_price_books` (`DINE_IN`, `QSR`, `TAKEAWAY`, `DELIVERY`, `AGGREGATOR_*`), `menu_schedules`, `combo_definitions`.

* **Adaptive Food Photo Pipeline (`Pinnacle.Media`):** Accept JPEG/PNG/WebP uploads ($\le 10\text{ MB}$, $\le 8000\times 8000\text{ px}$) from Windows/Android Owner & Manager apps. Validate magic bytes (reject SVG/HTML/polyglots), strip 100% of EXIF/IPTC/XMP/GPS metadata, and transcode locally via a permissive-licensed imaging library into four deterministic profiles with focal-point crop and SHA-256 ETag caching:

| Profile Key | Target Dimensions & Format | Max Byte Target | Target Consumer / Use Case | 
| ----- | ----- | ----- | ----- | 
| `thumb_128` | `128x128` (1:1 cover crop), WebP Q78 | $\le 18\text{ KB}$ | Windows POS touch grid tiles & Android Captain item lists | 
| `card_400` | `400x300` (4:3 cover crop), WebP Q82 | $\le 55\text{ KB}$ | Guest QR menu cards & Android Owner/Manager catalog lists | 
| `hero_1080` | `1080x720` (3:2 fit/cover), WebP Q85 | $\le 180\text{ KB}$ | Customer counter display, digital menu boards, Guest QR item modal | 
| `aggregator_square_1200` | `1200x1200` (1:1 smart-crop), JPEG Q88 | $\le 1.5\text{ MB}$ | Swiggy / Zomato / ONDC menu push compliance | 

* **Immutable Snapshots & 86 Broadcast:** Every `order_line` freezes `unit_price`, `tax_rate`, `hsn_sac_code`, and `modifier_snapshot_json`. Toggling 86 broadcasts gRPC `CatalogAvailabilityEvent` immediately.

### 10.2 Stocks & Inventory Engine (`InventoryService`)

* **Schema:** `stock_items` (`base_unit`, `purchase_unit`, `conversion_factor`, `valuation_method` 

  $$
  `FIFO`, `WEIGHTED_AVG`
  $$

  , `min_level`, `par_level`, `is_perishable`), `stock_batches` (FEFO expiry deduction), append-only `stock_movements` (`OPENING`, `PURCHASE_GRN`, `SALE_BOM_DEDUCTION`, `PREP_CONSUME`, `PREP_PRODUCE`, `VOID_RESTORE`, `WASTE_SPOILAGE`, `STAFF_MEAL`, `PHYSICAL_AUDIT_ADJ`, `TRANSFER_OUT`, `TRANSFER_IN`), `prep_recipes`, `menu_boms` (item + variant + modifier + optional `channel_filter`).

* **Rules:** Off-premise packaging BOM deducts strictly on `TAKEAWAY | DELIVERY | AGGREGATOR`. Pre-KOT void restores stock; post-KOT void requires `UNPREPARED_RESTOCK` vs. `COOKED_WASTE`. Low stock ($\text{current\_qty} \le \text{min\_level}$) raises alerts and auto-drafts POs up to `par_level`.

* **AvT Formula:**

  $$
  \text{Actual Usage} = \text{Opening} + \text{Purchases (GRN)} + \text{Transfers In} - \text{Transfers Out} - \text{Closing Audited Stock}
  $$

  $$
  \text{AvT Variance} = \text{Actual Usage} - \text{Theoretical BOM Usage} - \text{Logged Waste \& Staff Meals}
  $$

### 10.3 Smart Reporting & Advanced Business Improvement Analytics (`ReportingService`)

* **Mandatory Provenance:** Every report payload and UI header embeds `data_source` (`LOCAL_LIVE` | `SYNCED_CLOUD` | `PARTIAL_SYNC`) and `outlet_freshness[]` (`outlet_id`, `last_synced_utc`, `is_stale`).

* **Core Operational & Statutory Suite:** Executive Live Pulse; GST/Tax/HSN/Credit Notes/Hash-Chain Integrity; Shift & Khata Separation; Inventory & AvT Food Cost; Khata Aging (`0-15d`, `16-30d`, `31-60d`, `60+d`); Aggregator Profitability & Payout Gaps; Loss-Prevention Audit.

* **Business Growth & Profit Optimization Suite (100% Local-First, Zero PII Leakage):**

  1. **Menu Engineering Matrix** (Stars, Plowhorses, Puzzles, Dogs + margin-lift price simulations + modifier attach rates).

  2. **Market-Basket Affinity** (co-occurrence lift surfacing combo/upsell recommendations).

  3. **Floor Velocity & RevPASH:**

     $$
     \text{RevPASH} = \frac{\text{Dine-In Net Revenue}}{\text{Total Available Seats} \times \text{Operating Hours}}
     $$

  4. **Kitchen SLA Bottleneck Diagnostics** (peak P50/P90 prep times per station & dish).

  5. **RFM Cohort Retention & Feedback Correlation** (30/60/90-day retention, Champions/Loyal/At-Risk/Lapsed tiers, correlating customer ratings to dishes, stations, shifts & captains).

  6. **Labor Productivity & Roster Optimization** (SPLH, Labor Cost %, overtime hotspots, demand-vs-headcount heatmaps integrated with Section 10.11).

  7. **Weekly Profit Recovery Scorecard** (Top-5 ranked leakage opportunities across AvT variance, waste, discounts, overdue Khata, aggregator penalties).

  8. **On-Premise Zero-PII Forecasting Engine** (offline exponential smoothing + seasonality for 7-day prep, PO, and staffing forecasts).

### 10.4 Due Bills as "Khata" / Credit Ledger (`KhataService`)

* **Schema:** `khata_accounts` (`credit_limit`, `current_balance`, `payment_terms_days`, `status` 

  $$
  `ACTIVE`, `FROZEN`, `OVER_LIMIT`
  $$

  ), immutable double-entry `khata_ledger_entries` (`DEBIT_BILL`, `CREDIT_PAYMENT`, `CREDIT_NOTE_REVERSAL`, `MANUAL_ADJUSTMENT`), `khata_invoice_allocations`.

* **Rules:** `SERIALIZABLE` limit check ($\text{current\_balance} + \text{debit\_amount} \le \text{credit\_limit}$); over-limit requires Manager/Owner PIN or `BiometricPrompt` single-use `override_approval_id`. Full/partial repayments allocate FIFO or invoice-linked, issue numbered **Khata Settlement Receipts**, bind cash/UPI inflow to active `shift_id`, and **never double-count prior-day Khata collections as today's Sales Revenue**. Reminders require Owner messaging opt-in AND customer `khata_reminder_consent = true`.

### 10.5 Customer Profiles & Loyalty Points (`CustomerLoyaltyService`)

* **Schema:** `customers` (salted SHA-256 `phone_hash`, encrypted PII, `dob_month_day`, `anniversary_month_day`, `dietary_allergy_notes`, `loyalty_tier_id`, `points_balance`, `wallet_balance`, `visit_count`, `lifetime_spend`, `is_anonymized`), `customer_consents`, `loyalty_programs`/`loyalty_tiers`, immutable `loyalty_ledger` (`EARN_BILL`, `REDEEM_BILL`, `BONUS_BIRTHDAY`, `CLAWBACK_REFUND`, `EXPIRE`, `MERGE_TRANSFER`).

* **Rules:** Mandatory API-level PII masking across all clients and logs; atomic duplicate-phone merge; automatic loyalty clawback on Credit Note refunds; single-outlet default in Mode A (cross-outlet loyalty requires Mode D opt-in).

### 10.6 Isolated Customer Authentication (`CustomerAuthService`)

* **Rules:** Basic QR ordering and feedback signup. Separate identity tables and JWT audience (`aud: "pinnacle-customer"` vs `aud: "pinnacle-staff"`).

* **Flows:** (1) **Offline Local Verification (Default):** Cashier-triggered 6-digit counter pairing code -> optional WebAuthn/Passkey upgrade; (2) **Opt-In SMS/WhatsApp OTP:** Requires Owner messaging opt-in; max 3 OTPs/phone/15m, max 10/IP/15m, salted SHA-256 OTP hash, 5-min TTL, max 3 attempts, zero plaintext logs.

* **Anti-Theft Verification:** Configurable OTP/Passkey/Customer-Display confirmation for POS loyalty or wallet redemption.

### 10.7 Repeat-Customer Discount & Promotion Engine (`PromotionEngine`)

* **Triggers:** `VISIT_FREQUENCY`, `LOYALTY_TIER_AUTO`, `SPEND_MILESTONE`, `WIN_BACK_LAPSED` ($\text{visit\_count} \ge 3$ and $\text{days\_since\_last\_visit} \ge 45$), `MILESTONE_DATE` (Birthday/Anniversary $\pm 3\text{ days}$, max 1/calendar year), `TARGETED_COUPON`.

* **Controls:** Hub-enforced `min_bill_subtotal`, `max_discount_cap_amount`, `valid_channels[]`, `excluded_category_ids[]`, `stackable`, `priority_order`. Attaching the same phone to $> 3$ bills/day raises a **Loss-Prevention Phone-Farming Alert**.

### 10.8 E-Bill / Digital Receipt System (`EBillService`)

* **Canonical Statutory E-Bill:** Outlet legal name, Tax ID/GSTIN, FSSAI license, immutable Invoice Number & Timestamp, HSN/SAC breakup, discounts, tenders, loyalty/Khata balances, `invoice_hash` verification QR, and 1-tap Feedback + Google Review prompt.

* **Channels:** (1) **Instant Local QR E-Bill (Default — 100% Offline, Zero PII, 30-min signed token)**; (2) **Opt-In WhatsApp/SMS/Email E-Bill** (`IMessagingProvider` + `DIGITAL_RECEIPT` consent + encrypted 7–30 day TTL on `EdgeRelay`); (3) **Authenticated Customer Portal Archive**. Every resend/reprint logs `RECEIPT_REISSUE`.

### 10.9 Food Delivery App Integrations (`AggregatorGateway`)

* **Architecture:** Disabled in Mode A. External webhooks hit `Pinnacle.EdgeRelay` (HMAC/Ed25519 verified) and tunnel over an outbound TLS WebSocket opened by `Pinnacle.OutletService` (zero inbound firewall ports). Modular `IAggregatorAdapter` plugins.

* **Capabilities:** SKU mapping + `AGGREGATOR_*` price books + `aggregator_square_1200` photos; Real-Time Two-Way 86 Sync; `external_order_id` idempotency; `NEEDS_SKU_MAPPING` quarantine queue (never drop paid orders); `AUTO_ACCEPT` vs `MANUAL_ACCEPT`; KDS `PREPARING`/`FOOD_READY` callbacks; Busy-Mode overrides; Rider Pickup OTP; Settlement CSV Reconciliation. Store masked aggregator phones only; never export local CRM.

### 10.10 Customer Feedback & Google Business Profile Integration (`FeedbackService`)

* **Schema:** `outlet_feedback_config` (`google_place_id`, `google_review_url = https://search.google.com/local/writereview?placeid={google_place_id}`, `low_rating_alert_threshold` 

  $$
  default `3`
  $$

  , `enabled`), `customer_feedback` (`order_id` unique, `overall_rating` 1–5, `food/service/ambience/value` ratings, `dish_tags_json`, `private_comment`, `captain_user_id`, `shift_id`, `google_link_clicked`, `recovery_status` 

  $$
  `NONE`, `PENDING`, `IN_PROGRESS`, `RESOLVED`
  $$

  , `recovery_notes`).

* **Zero Review-Gating Mandate:** Every customer regardless of rating sees the unobstructed **"Share your experience on Google"** button linking directly to `google_review_url`. Never conditionally hide the link or incentivize positive Google reviews.

* **Real-Time Service Recovery & Anti-Spam:** Ratings $\le 3$ trigger immediate high-priority alerts on `app-manager`, `app-owner`, and `Pinnacle.ManagerDesk` with resolution tracking. One submission per `order_id` via signed order feedback token. Never scrape Google Maps (optional rating history strictly via official Owner-authorized Google Business Profile API OAuth).

### 10.11 Employee Shifts & Rotating-QR Staff Attendance (`AttendanceShiftService` + `com.pinnacle.attendance`)

* **Schema:** `employee_shift_templates` (supports 1–2 split segments & overnight rollover, grace/late/early-out/overtime/break rules), `employee_shift_rosters`, `attendance_qr_delegations` (`granted_by_user_id`, `granted_to_user_id`, `granted_to_terminal_id`, `valid_from_utc`, `valid_until_utc`, `reason`, `revoked_at_utc`, `biometric_auth_ref`), immutable `attendance_punches` (`punch_type` 

  $$
  `CLOCK_IN`, `BREAK_START`, `BREAK_END`, `CLOCK_OUT`
  $$

  , authoritative `hub_timestamp_utc`, `verification_method`, `qr_generator_user_id`, `delegation_grant_id`, `employee_device_id`, `status_flags[]`, `override_reason`).

* **30-Second Rotating Attendance QR Protocol (Offline-Safe):**

  $$
  \text{window} = \left\lfloor \frac{\text{hub\_unix\_time}}{30} \right\rfloor
  $$

  $$
  \text{Payload} = \text{Base64Url}(\text{outlet\_id} \parallel \text{generator\_user\_id} \parallel \text{delegation\_grant\_id} \parallel \text{window} \parallel \text{nonce}) \parallel \text{HMAC-SHA256}_{K_{\text{outlet}}}(\text{Payload})
  $$

* **Manager-to-Biller Delegation:** Cashier/Biller defaults to `403`. Manager/Owner authenticates via `BiometricPrompt`/PIN to create a time-boxed (max 24h), immediately revocable delegation grant for a specific Biller + POS terminal, displaying a visible delegation badge on `Pinnacle.PosTerminal` and logging `ATTENDANCE_QR_DELEGATED`.

* **Native Android `com.pinnacle.attendance` Enforcement:** Single-device StrongBox binding (`403 DEVICE_OWNER_MISMATCH` if punching for a coworker); CameraX scan; Hub verifies HMAC, $\pm 1$ window ($\le 30\text{s}$), `outlet_id`, active delegation grant (if present), valid state transition, and authoritative Hub UTC timestamp. Missed punches require Manager/Owner `override_reason`; monthly CSV/Excel payroll export feeds Section 10.3 SPLH analytics.

## 11. Anti-Hallucination Rules, Recovery Protocol & Strict Definition of Done

1. **Zero Stubbing & Zero Architecture Downgrades:** Never stub security/compliance/accounting logic and never substitute web wrappers if a native SDK/emulator is unavailable locally (configure CI + compile-verified shared code instead).

2. **3-Strike Escalation Rule:** If a build, migration, or test failure persists after 3 targeted fix attempts, stop looping, revert broken experiments, document the exact root cause and options in `docs/AGENT_CHECKPOINT.md`, and escalate to the human operator.

3. **Safe Migrations & Legacy Imports:** Every schema migration MUST take and verify an encrypted pre-migration snapshot with atomic rollback on failure. Legacy CSV/Excel imports must run in a dry-run validation sandbox with one-click `import_batch_id` rollback prior to first live shift.

4. **End-of-Phase Audit Sign-Off & Strict Definition of Done:** Never mark a feature complete because a UI screen exists. At the end of every Phase (0–5), execute the full security, integration, and SBOM/license suite, print a Phase Completion Report (`docs/feature-status.md`, `docs/compatibility-matrix.md`, test counts, limitations), and obtain human sign-off before starting the next Phase. Every release must pass automated CI proofs verifying:

   1. Zero cross-tenant read/write leakage (Cloud RLS + API tests).

   2. Strict RBAC/ABAC denial (`403`) across all unauthorized roles, outlets, and customer-to-staff token boundaries.

   3. Zero unmasked PII leakage in unauthorized API responses, Android SQLCipher caches, logs, crash dumps, exports, or Admin APIs.

   4. Verified opt-in consent gating + cryptographic cloud purge (shredding DEK + Erasure Certificate).

   5. Exact offline idempotency (zero duplicate orders/KOTs on replay).

   6. Exact accounting conservation across splits, taxes, Khata debits/collections, loyalty clawbacks, and Credit Notes.

   7. Automated encrypted backup restoration (100% checksum match) and $< 15\text{s}$ Primary-to-Standby failover drills.

   8. Magic-byte media validation, 100% EXIF stripping, zero Google Review gating, and anti-proxy rotating Attendance QR + Biller delegation enforcement.