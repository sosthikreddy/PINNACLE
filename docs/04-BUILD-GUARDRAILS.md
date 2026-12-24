# PINNACLE — Mandatory Build Guardrails & Automated CI/QA Rules

These guardrails are non-negotiable engineering laws enforced automatically via PowerShell/Node verification scripts (`scripts/verify-guardrails.ps1`) before any build or phase transition is permitted.

---

## G1 — Strict Application, Routing & Bundle Isolation (Zero Page Mixing)

1. **Seven Separate Build Artifacts — Never Merge:**
   Each surface MUST build into its own standalone `dist/` directory with isolated entrypoint, router, CSS scope, and storage key:
   - `apps/public-web/` -> Mounted at `/` (Public Marketing + `/signup`, `/login`, `/verify`). Storage token used only for transition into Portal.
   - `apps/owner-portal/` -> Mounted at `/portal/*` (`localStorage` key: `pinnacle_v2_owner_token`).
   - `apps/admin-console/` -> Mounted on isolated origin `:5500/` (`localStorage` key: `pinnacle_v2_admin_token`).
   - `apps/pos-desktop/` -> Mounted at `/pos/*` (`localStorage` key: `pinnacle_v2_pos_staff_token`).
   - `apps/guest-qr/` -> Mounted at `/guest/*` (Anonymous table scope only).
   - `apps/direct-order/` -> Mounted at `/order/*` (Anonymous web order scope only).
   - `apps/token-board/` -> Mounted at `/token-display/*` (Read-only SSE display).
2. **Forbidden Cross-Contamination Check:**
   Automated grep scan MUST fail the build if:
   - `apps/guest-qr/dist/` or `apps/direct-order/dist/` contains ANY reference to `khata`, `licenseKey`, `admin-console`, `shift-close`, `credit-note`, `/api/admin`, or `/api/owner`.
   - `apps/public-web/dist/` or `apps/owner-portal/dist/` contains ANY `/api/admin` route or `pinnacle-admin` token handler.
   - `apps/admin-console/dist/` contains ANY Restaurant POS UI (`Pay & Fire KOT`, `Floor Plan`, `Guest QR`) or Customer Portal navigation.
3. **No Silent Redirect Loops:** Unauthorized visitors on `/portal/*` see the Owner Sign-In screen cleanly; unauthorized visitors on `:5500/` see the Platform Admin Sign-In screen cleanly. Neither ever redirects cross-origin to the other.

---

## G2 — Zero External Runtime CDN Dependencies & Broken Assets

1. **Offline Resilience Law:** All production `dist/index.html` and JS/CSS bundles MUST contain **ZERO**:
   - `<script src="https://cdn.tailwindcss.com...">`
   - `<link href="https://fonts.googleapis.com...">` or Material Symbols external icon fonts
   - Unreachable external food photography URLs unless hosted locally with guaranteed bundled fallback SVG/illustration
2. **Image & Icon Integrity Check:** Automated Headless Edge check fails if ANY rendered `<img>` reports `complete && naturalWidth === 0`, or if any icon renders literal fallback ligature text (`dashboard`, `restaurant`, `qr_code`).

---

## G3 — Financial, Security & Cryptographic Guardrails

1. **Authoritative Server Pricing & Webhook Verification:**
   - Never accept `status: "PAID"`, `amountMinor`, or discount overrides as truth from browser POST payloads.
   - `POST /api/owner/billing/checkout` strictly records server-calculated amounts (`CREATED`); only HMAC-SHA256 verified webhook calls (`POST /api/webhooks/payments/{provider}`) with `control_admin.payment_webhook_events` replay deduplication may mark orders `PAID`.
2. **PostgreSQL Multi-Tenant RLS Enforcement:**
   - Runtime DB connection runs with `NOBYPASSRLS`. Every tenant table carries `ENABLE` + `FORCE ROW LEVEL SECURITY` and composite tenant FKs.
   - `auth.TenantId` is extracted solely from cryptographically verified JWT claims—never trusted from URL params or request bodies.
3. **Zero Forced Admin TOTP Trap:**
   - Initial Platform Admin login/bootstrap MUST NOT enforce mandatory TOTP code entry unless an operator explicitly enables MFA in Settings (`mfa_enabled = TRUE`), eliminating lockout barriers while keeping MFA fully supported.
4. **Instant Free Trial Default + Admin Gate Control:**
   - 14-day trial activates cleanly on signup (`auto_approve_free_trials = TRUE`) unless Platform Admin flips the global control switch to require manual review (`PENDING_APPROVAL`).
5. **PII Privacy Masking & Plain-English Labels:**
   - Guest phone numbers (`******2233`) and full names are masked in CRM lists.
   - Public pricing, feature grids, and owner entitlement chips MUST translate internal keys (`counter-pos`, `inventory-bom`) into plain English — never expose `snake_case` module identifiers.

---

## G4 — Desktop, Touch & Responsive Ergonomics Guardrails

1. **Single Unified Window Header on Windows (`Pinnacle.DesktopApp`):**
   - Zero stacked outer WPF titlebars/nav bars above the WebView2 POS top strip. The POS application header serves as the sole chrome bar (`1366x768` viewport budget maximization).
2. **Above-the-Fold Checkout Visibility:**
   - At `1366x768`, the POS Counter Primary CTA (`Pay & Fire KOT` / `Pay-First Instant Token`) and order grand total MUST remain completely inside the viewport without requiring page scrolling (`buttonRect.bottom <= 768`).
3. **Responsive Matrix Without Horizontal Overflow:**
   - Every view MUST satisfy `document.documentElement.scrollWidth <= window.innerWidth + 1` at:
     - `390x844` (Mobile Web / Guest QR)
     - `768x1024` (Tablet Captain / Portal)
     - `1366x768` (Laptop & POS Touch Terminal)
     - `1920x1080` (Desktop & Token Pickup TV Display)

---

## G5 — Multi-Mode Brand Quality & Visual Verification Gate

1. **No Generic Placeholder Geometry:** Every visual surface uses the multi-faceted, layered **PINNACLE Summit Crest + Emerald Pavilion Arch + 4-Point Saffron Hearth Spark** identity across all 6 modes (Obsidian Dark, Porcelain Light, Solid Emerald Surface, Micro Favicon, 1-Bit Monochrome Thermal KOT Stamp, Adaptive App Icon).
2. **Pre-Report Verification:** No implementation phase or fix is marked complete without running post-edit `.NET` xUnit tests, `npm run build --workspaces`, and live Headless Edge CDP screenshots inspected via `read_file`.
