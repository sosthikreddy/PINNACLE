# PINNACLE — Master Implementation Plan (Clean Ground-Up Rebuild V3)

**Project:** PINNACLE Multi-Outlet Restaurant POS & Cloud SaaS Platform  
**Status:** Architecture & Brand Blueprint (Pre-Build Gate — Zero Production Code Merged Until Approved)  
**Anchor Policy:** Preserve verified server-side security & domain engines from archive commit `2c094d8` (`feat/stitch-ui-integration`) where beneficial, strictly isolate all 7 user-facing applications, enforce zero-CDN offline resilience, and unify every touchpoint under one inspirational multi-mode Brand System.

---

## 1. Strategic Approach: Why Gate-Driven Phases Replace Ad-Hoc Coding

Both the initial UI retrofit (`4dd022a`) and the hurried V2 restart revealed a structural anti-pattern: jumping straight into screens before locking **surface boundaries**, **API DTO contracts**, **brand craftsmanship**, and **verification gates**. This plan eliminates rework by sequencing execution into **8 gated phases (Phases 0–7)**. No phase begins until the exit gate of the preceding phase passes objectively.

```
[Phase 0: Brand Lock & Workspace Hygiene]
       │ (Multi-mode crest + CSS tokens + clean slate verified)
       ▼
[Phase 1: Backend Core Promotion & Schema Setup]
       │ (Cloud Control Plane + Local Outlet Hub compile 0 warnings + PG16 RLS green)
       ▼
[Phase 2: Google Stitch Surface-by-Surface Design & Local CSS Compilation]
       │ (Isolated Stitch projects exported + local Tailwind/CSS compiled — zero CDN tags)
       ▼
[Phase 3: 7 Physically Isolated Micro-App Scaffolds]
       │ (Guardrail G1 passes: zero cross-app bundle leaks)
       ▼
[Phase 4: End-to-End Integration & Feature Wiring (Surface by Surface)]
       │ (Public -> Owner Cloud -> Admin -> POS Desktop -> Guest QR -> Direct Web -> Token Board)
       ▼
[Phase 5: Native Windows WebView2 Shell + Installer & Native Android Fleet]
       │ (1-bar borderless desktop EXE + Silent/Wizard Installer + Gradle APK checks)
       ▼
[Phase 6: Automated Test & Headless Edge Verification Suite]
       │ (xUnit security/financial tests + CDP visual walkthrough 0 errors + all viewports)
       ▼
[Phase 7: Standalone Production Deployment & Operator Handover]
```

---

## 2. Detailed Phase Breakdown & Deliverables

### Phase 0 — Brand Identity Lock, Workspace Clean Slate & Governance Setup
* **Actions:**
  1. Keep V1 snapshot preserved on branch `feat/stitch-ui-integration` (`2c094d8`) and clean feature rebuild workspace on `feat/pinnacle-v2` (or fresh `feat/pinnacle-v3` from clean root).
  2. Lock the new inspirational PINNACLE brand direction (**Chiseled Summit Spire + Emerald Pavilion Arch + 4-Point Saffron Hearth Spark**) across 6 production modes:
     - Obsidian Dark Mode (Desktop Shell, Token Board, Admin Control Plane, Dark Hero)
     - Porcelain Daylight Mode (Public Marketing Website, Owner Cloud Workspace, A4 Invoices)
     - Solid Emerald Brand Surface Mode (Signup CTAs, QR Header Banners)
     - Micro 16px/32px Favicon Mode (Light & Dark Browser Tabs)
     - 1-Bit Monochrome Stippled Thermal Stamp Mode (`384x128` 80mm KOT/GST Receipt ESC/POS)
     - Adaptive Mobile App Icon Mode (Android `anydpi-v26` foreground/background/monochrome + Windows `AppIcon.ico`)
  3. Stand up `tools/Pinnacle.BrandAssets` using layered bezier/faceted SkiaSharp geometry & SVG generators derived directly from the approved multi-mode studio sheets — never flat 3-shape SVGs.
* **Exit Gate (`G0`):** Brand showcase approved by owner; `AppIcon.ico`, `favicon`, SVG multi-mode sheets, and `thermal-logo.escpos.bin` generated and visually inspected via `read_file`.

### Phase 1 — Backend Architecture: Controlled Promotion + Clean Surface APIs
* **Actions:**
  1. **Promote & Adapt** battle-tested domain engines and security modules from `2c094d8`:
     - Cryptography & Licensing: `Ed25519` offline bundle signing, monotonic clock guard, AES-256-GCM encrypted backups (`.p2b`), PBKDF2/Argon2id hashing, PII masking, HMAC webhook validator.
     - Tax & Accounting: 4 Jurisdiction Tax Packs (`IN-GST-DPDP`, `US-SALES-TAX`, `EU-VAT`, `GCC-VAT`), serializable GST sequence ledger, TallyPrime XML + Zoho/GSTR-1 CSV exporter.
     - Hospitality Engines: Pay-First atomic checkout, Table transfers & splits, Station KDS & SSE token stream, Recipe BOM auto-deduction, PO/GRN stock control, Khata credit ledger, 6 Specialized Verticals (Bakery cakes/tare/EAN-13 scale barcodes, Bar 750ml dip & open tabs, Food Court multi-vendor payouts, Catering BEO milestones, Cloud Kitchen virtual brands, Mess/Tiffin passes), and 7-day zero-PII prep forecasting.
  2. **Fix Historical Friction Points:**
     - **Cloud Onboarding:** 14-day free trial activates immediately (`ACTIVE`) when `auto_approve_free_trials = TRUE` (Platform Admin retains global toggle to switch to manual review anytime).
     - **Platform Admin Auth:** Zero mandatory TOTP lockout on initial login; Admin setup offers a smooth root-operator bootstrap or sign-in, with MFA (`mfa_enabled`) strictly opt-in per operator in Settings.
     - **Payment Checkout Integrity:** Client never sends trusted `PAID` status; `POST /api/owner/billing/checkout` creates authoritative `CREATED` orders, and only signed HMAC webhook events (`POST /api/webhooks/payments/{provider}`) with replay protection can transition orders to `PAID`.
     - **Catalog Hygiene:** Public APIs return human-readable plain-English feature titles (`Touch Counter Billing`, `Recipe & Stock Control`) — zero internal `snake_case` slugs.
  3. Stand up clean PostgreSQL 16 databases: `pinnacle_v2_control` (with `public` RLS policies + isolated `control_admin` schema) and `pinnacle_v2_outlet`.
* **Exit Gate (`G1-Backend`):** `dotnet build Pinnacle.sln -c Release` yields **0 Warnings, 0 Errors**, and database auto-migration runs cleanly on fresh PostgreSQL 16 instance.

### Phase 2 — Google Stitch UX Design & Local CSS Compilation
* **Actions:**
  1. Generate **4 focused Stitch projects** via `StitchMCP` using our new V3 visual token pack:
     - Project A: Customer Public Website (`Home`, `Features`, `Pricing INR/USD`, `Integrations`, `FAQ/About/Contact`, `Signup`, `Login`).
     - Project B: Owner Cloud Portal (`4-Step Trial Onboarding`, `Executive Dashboard`, `Outlets & Gateways`, `Billing & Printable GST Invoices`, `License Key & Activation Kit`, `Downloads Vault`, `Devices`, `Support Chat & Security`).
     - Project C: Internal Platform Admin (`Login / Optional MFA`, `Fleet Overview`, `Tenants Directory & 360 Control`, `Plans & Payments Ledger`, `Software Releases & Checksums`, `Devices`, `Audit Logs`, `Operators`, `Support Triage`, `System Health & Settings`).
     - Project D: Outlet Experience (`Counter Billing POS 1366x768`, `Floor Map & Station KDS`, `Menu/Inventory/Day-End`, `Reports/Aggregators/CRM`, `6 Verticals/Ops`, `Mobile Guest QR`, `Direct Web Order`, `1080p Token Display`).
  2. Export Stitch HTML + `DESIGN.md` to `docs/design/` strictly as design specifications.
  3. **Critical Fix vs Prior Attempts:** Compile CSS tokens & utilities locally inside each Vite app (`tailwindcss` PostCSS build OR custom CSS token modules) + bundle inline SVGs so **zero `<script src="https://cdn.tailwindcss.com">` or external icon/font URLs** ever touch production HTML or offline screenshots!
* **Exit Gate (`G2-Design`):** All required screens exported cleanly under `docs/design/` and visually reviewed with 0 broken styles or raw icon text.

### Phase 3 — 7 Physically Isolated Micro-App Scaffolds
* **Actions:** Create standalone npm workspace packages under `apps/`:
  1. `apps/public-web/` (`/`)
  2. `apps/owner-portal/` (`/portal/`)
  3. `apps/admin-console/` (`/` on isolated port `:5500`)
  4. `apps/pos-desktop/` (`/pos/`)
  5. `apps/guest-qr/` (`/guest/`)
  6. `apps/direct-order/` (`/order/`)
  7. `apps/token-board/` (`/token-display/`)
* **Exit Gate (`G3-Isolation`):** Automated Guardrail Scanner confirms zero cross-imports, separate `localStorage` keys per JWT audience, and all 7 `vite build` bundles succeed with zero CDN tags.

### Phase 4 — Incremental Surface-by-Surface Implementation & Wiring
* Build order prevents sprawling partial features:
  1. **Sprint 4.1:** `public-web` + `owner-portal` wired end-to-end to `CloudApi`. Verify Signup -> Onboarding -> Dashboard -> Checkout/Webhook -> Invoice -> Activation Kit -> Downloads.
  2. **Sprint 4.2:** `admin-console` wired end-to-end to `CloudApi`. Verify Bootstrap/Login -> Fleet Metrics -> Approve/Suspend/Revoke/Extend -> Plan Price Sync to Public Web -> Audit Log -> Settings.
  3. **Sprint 4.3:** `pos-desktop` (`Billing` + `Modifiers` + `Credit Notes` + `Floor Plan` + `KDS`) wired to `LocalHub`. Verify Checkout + BOM Stock Deduction + Bump Ready -> SSE Broadcast.
  4. **Sprint 4.4:** `pos-desktop` (`Menu 86` + `PO/GRN` + `Blind Shift Close` + `Khata` + `Tally/GSTR-1 Exports` + `Smart Reports` + `Aggregators Rider OTP` + `CRM` + `6 Verticals` + `Cloud Link/Sync` + `Printers/.p2b Backup`).
  5. **Sprint 4.5:** `guest-qr` (390px mobile), `direct-order` (web storefront), and `token-board` (1080p SSE monitor) verified end-to-end against `LocalHub`.
* **Exit Gate (`G4-API`):** All endpoints documented in `STITCH_UI_TO_API_MAPPING.md` tested live with real database persistence (`0` stub arrays).

### Phase 5 — Native Windows Desktop Shell, Installer & Android Fleet Check
* **Actions:**
  1. Implement `src/desktop/Pinnacle.DesktopApp/` (WPF + WebView2 `159.x`) hosting `/pos/` edge-to-edge (`0` stacked toolbars — single POS header only!), secondary monitor `TokenDisplayWindow` hosting `/token-display/`, embedded `LocalHub` lifecycle supervisor, and new `AppIcon.ico`.
  2. Implement `src/desktop/Pinnacle.DesktopInstaller/` building single-file `PINNACLE-Desktop-Setup.exe` + `PINNACLE-Desktop-Portable.zip` staged into Cloud Downloads Vault (`--sync-checksums`).
  3. Audit/assemble Android apps (`app-owner`, `app-manager`, `app-captain`, `app-kds`, `app-attendance` updated with new V3 brand `VectorDrawable` resources from `2c094d8` Android structure) via Gradle + JDK 17 if included in APK release matrix.
* **Exit Gate (`G5-Native`):** Silent & UI install drills succeed cleanly; `PinnacleDesktop.exe` launches cleanly with single header and working POS.

### Phase 6 — Automated End-to-End Test & Headless Visual Verification Gate
* **Actions:**
  1. Run `.NET` xUnit test suites (`Pinnacle.SecurityTests`, `Pinnacle.FinancialTests`, `Pinnacle.HubIntegrationTests`).
  2. Launch isolated Local Gateway (`:5000`, `:5500`, `:5080`) + `CloudApi` (`:5050`) + `LocalHub` (`:5080`).
  3. Run automated Headless Edge CDP verification across all 7 SPAs at desktop (`1366x768`, `1920x1080`), tablet (`768x1024`), and mobile (`390x844`):
     - Zero uncaught JS exceptions
     - Zero unexpected HTTP `>= 400` responses
     - Zero `naturalWidth === 0` broken images
     - Zero horizontal overflow (`scrollWidth <= innerWidth`)
     - Settlement/Pay button strictly visible inside `1366x768` viewport
  4. Inspect live screenshots directly via `read_file`.
* **Exit Gate (`G6-QA`):** 100% pass rate after final edit.

### Phase 7 — Production Deployment & Operations Handover
* Deploy Docker Compose + Nginx TLS gateway OR standalone Windows service bundle, run health/checksum verification, generate clean handover report & deployment credentials checklist.
