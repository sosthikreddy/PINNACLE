# PINNACLE — Complete Technical Report (Forensic Audit & Target Architecture)

**Date:** December 24, 2026  
**Scope:** Root-cause analysis of prior iterations (`V1` archived at commit `2c094d8` & `4dd022a`; aborted `V2`), verified local host environment capabilities, and the target PINNACLE V3 software architecture.

---

## 1. Forensic Post-Mortem of Prior Iterations

Inspecting the preserved repository archive (`git show 2c094d8` / `4dd022a` on `feat/stitch-ui-integration`) and the scrapped V2 draft reveals exact, reproducible technical causes behind previous dissatisfaction:

### 1.1 Findings from Archived V1 (`2c094d8` -> `4dd022a`)
1. **Severe Frontend Co-Mingling in `src/guest-qr/`:**  
   Instead of isolating the diner QR menu from store staff software, `2c094d8:src/guest-qr/src/` bundled **15+ disparate components into one application**, including `PosAdaptiveRegister.tsx`, `PosBackOfficePanel.tsx`, `PosReportsAndAnalyticsPanel.tsx`, `PosVerticalsPanel.tsx`, `PosDayEndKhataPanel.tsx`, `MenuStudioView.tsx`, `TokenDisplayBoardView.tsx`, and `InstallAppsView.tsx`. Diners, cashiers, kitchen displays, and APK installers lived inside one tangled navigation tree.
2. **Duplicated Chrome & Friction in Desktop App:**  
   Wrapping web views inside native chrome created redundant double header bars on laptops (`1366x768`), reducing vertical space and pushing primary POS checkout actions below the fold.
3. **Onboarding & Admin UX Friction:**  
   Early Platform Admin gating forced complex TOTP enrollment before basic first-time login usability, causing operator lockouts during manual testing. Meanwhile, marketing vs portal state transitions created navigation confusion between public pages (`/`), customer workspaces (`/portal/*`), and admin routes (`:5500`).
4. **Under-Surfaced Backend Power:**  
   The backend inside `2c094d8` actually contained rich engineering (`25` SQL outlet migrations, `20` Protobuf gRPC services, `Pinnacle.Hal` ESC/POS + payment drivers, `Pinnacle.Media`, `Pinnacle.SyncVault`, `Pinnacle.EdgeRelay`, `Pinnacle.SupportBroker`, and `5` Kotlin Compose Android apps), yet large portions were disconnected or obscured behind rushed web wrapper panels.

### 1.2 Findings from Scrapped V2 Draft
1. **Generic Brand Execution:**  
   `brand/logo/pinnacle-mark.svg` relied on an overly simplistic 3-primitive vector graphic lacking dimensional refinement, multi-surface craft, or strong visual memorability.
2. **Broken Offline Rendering in Stitch Previews:**  
   Stitch exports referenced external CDN scripts (`cdn.tailwindcss.com`) and external webfont/icon sheets (`fonts.googleapis.com`, `material-symbols-outlined`). When captured offline, CSS layout utilities collapsed and icon ligatures rendered as raw unstyled English words inside cards.
3. **Premature Code Generation Without Locked Blueprint:**  
   Backend files were regenerated from zero before establishing a written Feasibility Audit, Build Guardrails, and Brand Asset Lock — ignoring valuable verified modules already proven in `2c094d8`.

---

## 2. Verified Environment & Runtime Baseline (Measured on Build Host)

All checks executed directly on this Windows host (`OS Version 10.0.26300`, x64):

| Component / Tool | Verified Version / Status | Architectural Role |
| :--- | :--- | :--- |
| **.NET SDK / Runtime** | `.NET 8.0.428` (MSBuild `17.11.71`, Runtime `8.0.34`) | Cloud Control Plane, Local Outlet Hub, WPF WebView2 Desktop App, Single-File Setup, xUnit Suites |
| **PostgreSQL** | `psql (PostgreSQL) 16.16` — Windows service `postgresql-x64-16` **Running** | Multi-tenant Cloud DB (RLS + `control_admin` isolation) & Local Outlet Offline-First DB |
| **Node.js & npm** | `Node v20.20.2`, `npm 10.8.2` | React/TypeScript/Vite build toolchain & Local Reverse-Proxy Gateway (`scripts/gateway.mjs`) |
| **Java / Android SDK** | `Temurin OpenJDK 17.0.21.1+2` + `%LOCALAPPDATA%\Android\Sdk` present | Multi-module Kotlin Jetpack Compose Android Fleet (`app-owner`, `app-manager`, `app-captain`, `app-kds`, `app-attendance`) |
| **Edge WebView2 Runtime** | `159.0.4402.78` installed | Native Windows POS shell (`PinnacleDesktop.exe`) + Automated Headless CDP UI Verification |
| **Docker Engine** | `Docker version 29.10.1` | Containerized Cloud API, Postgres 16, Edge Relay & Nginx TLS Reverse Proxy (`deploy/docker/`) |
| **Stitch Tooling** | `StitchMCP` (`stitch_StitchMCP` MCP server live); `stitch` CLI requires Node `22.21+` | Use `StitchMCP` directly for Stitch project creation, editing & export (`stitch-plugin` supported path) |

---

## 3. Target System Architecture (PINNACLE V3)

```
┌────────────────────────────────────────────────────────────────────────────────────────┐
│                              PUBLIC & OPERATOR INTERNET ZONE                           │
│                                                                                        │
│  ┌──────────────────────┐   ┌───────────────────────┐   ┌───────────────────────────┐  │
│  │ Public Marketing Web │   │ Customer Owner Cloud  │   │ Platform Admin Console    │  │
│  │ apps/public-web (/)  │   │ apps/owner-portal     │   │ apps/admin-console        │  │
│  │ Port: 5000 (Public)  │   │ Port: 5000 (/portal/) │   │ Port: 5500 (Isolated)     │  │
│  └──────────┬───────────┘   └───────────┬───────────┘   └─────────────┬─────────────┘  │
│             └───────────────┬───────────┘                             │                │
│                             ▼                                         ▼                │
│                    ┌───────────────────────────────────────────────────────────┐       │
│                    │          Pinnacle.CloudApi (:5050 / ASP.NET Core 8)       │       │
│                    │  • JWT Audiences: pinnacle-owner | pinnacle-admin          │       │
│                    │  • PostgreSQL 16 (pinnacle_cloud): public RLS + control_admin │    │
│                    │  • Authoritative Billing Orders + HMAC Replay Webhooks    │       │
│                    │  • Ed25519 Offline License Authority + Release Vault      │       │
│                    └──────────────────────────────┬────────────────────────────┘       │
└───────────────────────────────────────────────────┼────────────────────────────────────┘
                                                    │ HTTPS Sync / Activation / Approvals
                                                    │ (Optional / Survives 7+ Days Offline)
┌───────────────────────────────────────────────────▼────────────────────────────────────┐
│                         STORE / OUTLET LAN ZONE (Local-First)                          │
│                                                                                        │
│                    ┌───────────────────────────────────────────────────────────┐       │
│                    │          Pinnacle.LocalHub (:5080 / ASP.NET Core 8)       │       │
│                    │  • PostgreSQL 16 (pinnacle_outlet): Offline-First Store DB │      │
│                    │  • SSE Stream /api/pos/tokens/stream                      │       │
│                    │  • Modules: Billing, Floor, KDS, BOM Inventory, Shift,    │       │
│                    │    Khata, Tally/Zoho ERP, Reports, Aggregators, Verticals │       │
│                    └─┬───────────────┬──────────────────┬────────────────────┘       │
│                      │               │                  │                              │
│      ┌───────────────▼──┐    ┌───────▼────────┐  ┌──────▼──────────┐  ┌─────────────┐ │
│      │ Counter POS SPA  │    │ Diner QR App   │  │ Direct Order    │  │ 1080p Board │ │
│      │ /pos/* + Win App │    │ /guest/*       │  │ /order/*        │  │ /token-disp │ │
│      │ (Staff PIN JWT)  │    │ (390px Diner)  │  │ (Web Storefront)│  │ (SSE Display│ │
│      └──────────────────┘    └────────────────┘  └─────────────────┘  └─────────────┘ │
│            │                                                                           │
│            └── Embedded inside PinnacleDesktop.exe (WebView2 159 + Single Header Bar) │
│                                                                                        │
│      ┌───────────────────────────────────────────────────────────────────────────┐     │
│      │ Optional LAN Native Clients: Android Captain / KDS / Manager / Owner / Staff│     │
│      └───────────────────────────────────────────────────────────────────────────┘     │
└────────────────────────────────────────────────────────────────────────────────────────┘
```

---

## 4. Security, Cryptographic & Data Isolation Model

1. **Four Strict JWT Audiences (Never Interchangeable):**
   - `pinnacle-owner` -> Scoped to `tenant_id` (Owner Cloud Portal)
   - `pinnacle-admin` -> Internal Ops Only (Platform Admin Console on isolated origin `:5500`)
   - `pinnacle-pos-staff` -> Store Terminal & Staff Role Permissions (`Manager`, `Cashier`, `Captain`, `Chef`)
   - `pinnacle-guest` -> Public Table/Session Scope only (zero staff/financial mutations)
2. **PostgreSQL Multi-Tenant Enforcement:**
   - Cloud application role runs without `BYPASSRLS` (`NOBYPASSRLS`) with `ENABLE` + `FORCE ROW LEVEL SECURITY` on tenant tables and session GUCs (`SET LOCAL app.current_tenant_id = ...`).
   - Platform operator tables reside strictly in `control_admin.*` schema.
3. **Cryptographic Chain:**
   - **Ed25519 Signed Licenses:** Every tenant entitlement carries an Ed25519 signature over `(licenseId, tenantId, outletId, brand, format, jurisdiction, plan, status, enabledFeatures, issuedAt, expiresAt, graceDays)`. Local Hub verifies offline and applies monotonic clock-rollback checks.
   - **Payment Webhooks:** Browser submits plan choice only (`POST /api/owner/billing/checkout`); server computes authoritative amount (`INR`/`USD`), records `CREATED`, and activates subscription solely after HMAC-SHA256 verified webhook signature + idempotency `(provider, event_id)` check.
   - **Encrypted Local Snapshots (`.p2b`):** AES-256-GCM authenticated encryption + optional Shamir key recovery.
   - **PII Protection:** Guest phone numbers and names stored securely in CRM are masked (`******2233`, `A***** D*******`) in day-to-day operational screens.
