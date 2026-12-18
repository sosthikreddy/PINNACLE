# PINNACLE Stitch Design Review & Export Manifest

> Generated in Phase 3 after visual inspection of exported Stitch PNG screenshots and HTML prototypes.
> Notice: Exported HTML files under `docs/design/` are static design references (`cdn.tailwindcss.com` + Google Fonts links). Production builds in `src/cloud/client-portal/` and `src/cloud/admin-portal/` use bundled local CSS rules and `lucide-react` icons so they strictly comply with Nginx CSP (`script-src 'self'`, `style-src 'self' 'unsafe-inline'`, `connect-src 'self'`).

---

## 1. Stitch Projects & Separation Verification

| Design Project | Ownership | Stitch Project ID | Stitch Design System ID | Screen Count |
| --- | --- | --- | --- | --- |
| **A. PINNACLE Customer Website & Portal** | `src/cloud/client-portal/` | `projects/12221412524168844689` | `assets/16533728077156253602` | 16 (14 Desktop + 2 Mobile 390px) |
| **B. PINNACLE Platform Operations Admin** | `src/cloud/admin-portal/` | `projects/6212708206732762910` | `assets/2900897419316836369` | 12 (12 Desktop) |

- **Isolation Guarantee**: Project A uses a warm hospitality light canvas (`#f7f9fb` / `#ffffff`) with top navigation for marketing and an isolated owner sidebar shell (`/portal/*`). Project B uses an institutional dark Obsidian Rail (`#0f172a` / `#131b2e`) paired with crisp Operations Slate surfaces (`#f6fafe`) and `INTERNAL CONTROL PLANE` zone labeling. There are zero shared navigation bars, zero automatic redirects, and distinct authentication contexts (`TenantOwner` vs `PlatformAdmin`).

---

## 2. Customer Website, Onboarding & Portal Inventory (`docs/design/customer/`)

| Exported HTML | Screenshot Inspected | Target App Routes | Coverage Notes |
| --- | --- | --- | --- |
| `01-homepage.html` | `01-homepage.png` | `/` | Hero with live LAN/KOT card metaphor, 5-app strip, hospitality verticals, Ed25519/Tax pack cards, 5-step deployment workflow. |
| `02-product-pos-features.html` | — | `/features`, `/features/pos` | Offline LAN POS core, 5 Android apps showcase, Captain/KDS/Attendant flows. |
| `03-inventory-billing-integrations.html` | — | `/features/inventory`, `/features/billing`, `/features/multi-outlet`, `/integrations` | Covers Inventory BOM, Fiscal Billing & GST/VAT/ZATCA reports, Multi-outlet sync, Payment Terminals & Aggregators. |
| `04-pricing-and-plans.html` | `04-pricing-and-plans.png` | `/pricing` | 5 POS editions, Jurisdiction selector, Monthly/Annual toggle, Add-on directory, Feature comparison matrix, Billing FAQ. |
| `05-about-pinnacle.html` | — | `/about` | Brand architecture, `PINNACLE Software Technologies Pvt. Ltd.`, 4-tier data privacy model. |
| `06-contact-support-faq.html` | — | `/contact`, `/faq` | Contact channels, support SLA info, comprehensive FAQ accordion. |
| `07-customer-login.html` | `07-customer-login.png` | `/login` | Split Obsidian/Stone sign-in for Restaurant Owners (`TenantOwner` role only; explicit non-admin notice). |
| `08-customer-signup-verify.html` | — | `/signup`, `/verify`, `/signup-success` | Account + restaurant registration, jurisdiction selection, verification status screen (marks email/OTP delivery status per backend capability). |
| `09-onboarding-wizard.html` | `09-onboarding-wizard.png` | `/portal/onboarding` | 11 restaurant formats, POS edition, 6 role seat counters, add-on modules, 14-day trial vs verified checkout order summary, install guide. |
| `10-portal-dashboard.html` | `10-portal-dashboard.png` | `/portal/dashboard` | Owner KPI strip, active outlets table, Owner Mobile Pulse exceptions, One-tap remote approvals, Recent synced orders. |
| `11-portal-restaurant-outlets.html` | — | `/portal/restaurant`, `/portal/outlets` | Restaurant profile details, outlet list, POS payment provider / aggregator configuration per outlet. |
| `12-portal-subscription-billing-invoices.html` | — | `/portal/subscription`, `/portal/billing`, `/portal/invoices` | Active subscription summary, plan switch / checkout order flow, invoice & billing history ledger. |
| `13-portal-licenses-devices-downloads.html` | — | `/portal/licenses`, `/portal/devices`, `/portal/downloads` | Ed25519 master license key, activation kit JSON export, paired device inventory, signed SHA-256 software downloads. |
| `14-portal-settings-support.html` | — | `/portal/settings`, `/portal/support` | Owner account profile, password rotation, active security session notice, support ticket submission & history. |
| `15-homepage-mobile-390.html` | — | `/` (mobile 390px) | Mobile-first responsive homepage drawer, stacked cards, single-column CTA layout. |
| `16-portal-mobile-390.html` | `16-portal-mobile-390.png` | `/portal/*` (mobile 390px) | Responsive mobile portal with top drawer trigger, copyable activation key banner, 2x2 metric grid, accordion outlets, primary APK/approvals CTAs. |

---

## 3. Platform Admin Console Inventory (`docs/design/admin/`)

| Exported HTML | Screenshot Inspected | Target Admin Routes | Coverage Notes |
| --- | --- | --- | --- |
| `01-admin-login-mfa.html` | `01-admin-login-mfa.png` | `/login`, `/mfa` | Split Operator Sign In with RFC-6238 6-digit TOTP MFA, fail-closed IP allowlist warning banner, and collapsible Initial Deployment Bootstrap card. |
| `02-admin-overview-dashboard.html` | `02-admin-overview-dashboard.png` | `/dashboard` | Fleet KPIs, 14-day anonymized heartbeat bar telemetry, app version rollout distribution, pending license action queue with quick approve/reject. |
| `03-admin-tenants.html` | `03-admin-tenants.png` | `/tenants` | Searchable & filterable Tenant Registry showing zero restaurant PII, legal name, tenant ID, outlet count, license badge, and inspect link. |
| `04-admin-tenant-detail.html` | `04-admin-tenant-detail.png` | `/tenants/:id` | Tenant actions (Revoke/Restore, Owner account reset/provision, Add branch outlet, Download Activation Kit), 11-preset store profile editor with required audit reason, 26-module entitlement toggle matrix. |
| `05-admin-subscriptions-licenses.html` | `05-admin-subscriptions-licenses.png` | `/subscriptions`, `/licenses` | Tabbed license queue (`PENDING_APPROVAL`, `APPROVED_AWAITING_ACTIVATION`, `ACTIVE`, `SUSPENDED`, `REJECTED`), inline reject reason form, Ed25519 key & bound device view. |
| `06-admin-plans-trials.html` | — | `/plans` | POS edition & add-on catalogue, trial duration defaults, trial extensions overview. |
| `07-admin-payments.html` | — | `/payments` | Payment order & verified webhook ledger, failed/pending gateway verification visibility. |
| `08-admin-releases-devices.html` | `08-admin-releases-devices.png` | `/releases`, `/devices` | 6 software download artifacts (`art_*`) metadata editor, Signed Ed25519 OTA manifest publisher & history, Fleet paired devices & heartbeats table. |
| `09-admin-audit-logs.html` | — | `/audit-logs` | Immutable `admin_audit_logs` table with action filters, operator attribution, IP address, and metadata diff inspection. |
| `10-admin-users-roles.html` | — | `/admin-users`, `/roles` | Platform operator accounts table (`SUPER_ADMIN` / RBAC role structure) + explicit backend extension notes where multi-operator CRUD is locked or additive. |
| `11-admin-settings.html` | — | `/settings` | Auto vs Manual approval policy switches, Paid/Trial auto-approval gates, default trial days, session idle timeout, CIDR/IP allowlist management. |
| `12-admin-support-health.html` | — | `/support`, `/health` | Zero-PII support ticket queue (`support_ticket_headers`) and system health (`Control Plane`, `PostgreSQL 16 RLS`, `Ed25519 Authority`, `Downloads`). |

---

## 4. Visual QA Findings Corrected During Frontend Implementation

1. **Card Header Icon Collision (`10-portal-dashboard.png`)**: In the raw Stitch screenshot for KPI card 3 (`GROSS REVENUE SYNCED`), the trailing icon overlapped the final character of the label. In `client-portal`, KPI headers will use `display: flex; justify-content: space-between; align-items: flex-start; gap: 8px;` with `min-width: 0`.
2. **Inline Copy Button Overlap (`05-admin-subscriptions-licenses.png`)**: The `Copy` button overlapped the monospace license key and adjacent device column in the raw HTML. In `admin-portal`, keys will render in a dedicated flex box (`overflow: hidden; text-overflow: ellipsis`) with an adjacent `flex-shrink: 0` Copy button.
3. **Illustrative Mock Jurisdictions vs Live Catalog (`04-pricing-and-plans.png`, `03-admin-tenants.png`, `05-admin-subscriptions-licenses.png`)**: Stitch mockups used sample codes like `US-NY`, `UK`, `SG`, `JP-TYO` for visual spacing. Both production React applications will populate jurisdictions exclusively from `GET /api/v1/catalog/jurisdictions` (`IN-GST-DPDP`, `US-SALES-TAX`, `EU-GDPR-TSE`, `GCC-ZATCA`) and live API payloads.
4. **CSP & Asset Integrity**: Production builds will embed `/pinnacle-wordmark-horizontal.svg` and `/pinnacle-favicon.svg`, drop external Tailwind CDN and Google Fonts CDN `<link>` elements (including fixing existing external font links in `src/cloud/admin-portal/index.html`), and fix `src/cloud/admin-portal/vite.config.ts` dev/preview proxy targets from `5000` to `5500`.
