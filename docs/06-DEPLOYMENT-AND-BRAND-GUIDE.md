# PINNACLE — Deployment Guide & Multi-Mode Brand Application Manual

---

## PART I — Multi-Mode Brand Architecture & Usage Guide

### 1. Concept: The Ascending Citadel & Culinary Hearth Emblem
The PINNACLE mark is engineered to inspire instant commercial trust across luxury fine-dining counters, roaring QSR rush counters, dark cloud operations rooms, and folded customer receipts:
- **Rising Summit Pillar:** Precision architectural bevel representing rock-solid financial integrity, immutable tax ledgers, and operational reliability.
- **Interlocking Emerald Pavilion Arch:** Faceted emerald canopy (`#10B981` / `#006948`) representing hospitality warmth, seamless table-to-kitchen flow, and live connectivity.
- **Saffron Hearth Diamond:** Four-pointed saffron-amber star (`#F59E0B`) glowing inside the negative aperture — evoking the kitchen hearth, hospitality craft, and real-time pulse.

### 2. The Six Official Brand Modes (Where & How Each Mode Applies)

| Brand Mode | Surface Background | Primary Emblem Palette | Target Deployments | Strict Usage Rule |
| :--- | :--- | :--- | :--- | :--- |
| **1. Obsidian Dark Mode** | `#090E1A` / `#111827` Matte Charcoal | Silver-Ivory Pillar (`#F8FAFC`) + Metallic Emerald Arch (`#10B981`) + Saffron Star (`#F59E0B`) | Desktop Splash (`620x300`), Platform Admin Sidebar, 1080p Pickup Display Header, Dark Marketing Hero | Always pair with off-white `#F8FAFC` typography; maintain 1× star-height clearspace on all sides. |
| **2. Porcelain Daylight Mode** | `#FFFFFF` / `#F8FAFC` Alabaster | Deep Obsidian Pillar (`#090E1A`) + Deep Emerald Arch (`#006948`) + Amber Star (`#F59E0B`) | Public Website Header (`/`), Owner Cloud Portal Cards, A4 GST Invoices, Press Kits | Ideal for bright daytime illumination and paper stationery. Never place low-contrast silver text on white. |
| **3. Emerald Brand Surface Mode** | `#006948` Rich Emerald | Pure White Pillar + White Canopy Arch + Warm Gold Diamond (`#F59E0B`) | Promotional CTAs, Free-Trial Onboarding Banner, Restaurant Branded Acrylic QR Tent Backing | Minimum 1.25× padding around lockup; use strictly white tracking on dark emerald fields. |
| **4. Micro Favicon & Navigation Badge** | Light Chrome (`#FFFFFF`) or Dark Chrome (`#1E293B`) | Optical simplified high-contrast path weight (no hairlines `<1.5px`) | Browser tabs (`16px` / `32px`), Mobile PWA shortcut, Side Rail compact toggle | Tested specifically down to `16x16px` so the P silhouette and aperture spark never blur together. |
| **5. 80mm Thermal 1-Bit Monochrome Mode** | White Thermal Paper | Pure 100% Black `#000000` Monoline / Stippled Etched Geometry (`0` grayscale alpha!) | Epson/Star `80mm` (`384px` / `576px` width) Kitchen Order Tickets (`KOT`) & Guest GST Bills via `GS v 0` | Never feed colored RGB or anti-aliased gray PNGs to thermal firmware — use dedicated 1-bit hatched thresholded asset `thermal-logo.escpos.bin`. |
| **6. Adaptive Hardware & Tactile Modes** | Windows 11 Acrylic Squircle / Android Adaptive Circle & Squircle / Brushed Brass Plaque | Dimensional beveled crest + telemetry security ring (Admin) | `AppIcon.ico`, Android APKs (`app-owner`..`app-kds`), Restaurant Counter QR Standee Plaques | Android uses separate `ic_launcher_foreground.xml` (inside 66% safe zone) and `ic_launcher_background.xml`. |

---

## PART II — Deployment Runbook (Cloud, Gateway, Outlet Desktop & Mobile Fleet)

### 1. Prerequisites & Environment Variables

Ensure PostgreSQL 16 service (`postgresql-x64-16`) is running and set the following environment variables cleanly (never commit secrets to Git):

| Variable | Description | Example Local Value |
| :--- | :--- | :--- |
| `PINNACLE_PG_ADMIN_CONN` | PostgreSQL superuser/provisioner connection (auto-creates `pinnacle_v2_control` & `pinnacle_v2_outlet`) | `Host=localhost;Port=5432;Username=postgres;Password=<secret>` |
| `PINNACLE_CLOUD_PORT` | Cloud Control Plane HTTP listener port | `5050` |
| `PINNACLE_LOCAL_PORT` | Outlet Local Hub HTTP+SSE+Static port | `5080` |
| `PINNACLE_WEBHOOK_SECRET` | HMAC-SHA256 secret shared with Razorpay / Stripe | *(Generated 32-byte hex)* |
| `PINNACLE_CLOUD_URL` | Upstream Cloud API endpoint reachable by Local Hubs | `http://127.0.0.1:5050` (Prod: `https://api.yourdomain.com`) |

### 2. Local Development & Full-Stack Execution Order

```powershell
# Step 1: Validate all build guardrails (isolation, zero CDN tags, token separation)
powershell -ExecutionPolicy Bypass -File scripts/verify-guardrails.ps1

# Step 2: Build Brand Assets -> .NET 8 Solution -> 7 Isolated Vite SPAs -> Single-File Desktop Installer
powershell -ExecutionPolicy Bypass -File scripts/build-all.ps1

# Step 3: Synchronize SHA-256 checksums for downloadable Windows & Android release artifacts
dotnet run --project src/cloud/Pinnacle.CloudApi/Pinnacle.CloudApi.csproj -- --sync-checksums

# Step 4: Start Cloud API (:5050), Local Outlet Hub (:5080), and Gateway (:5000 Customer, :5500 Admin)
powershell -ExecutionPolicy Bypass -File scripts/start-live.ps1
```

### 3. Production Cloud Deployment (Docker Compose + Nginx Domain Split)

Production infrastructure cleanly separates public, tenant, and operator attack surfaces onto dedicated subdomains (`deploy/docker/docker-compose.yml` + `deploy/docker/nginx/default.conf`):

| Hostname | Target Upstream | TLS / Access Rules |
| :--- | :--- | :--- |
| `https://www.yourdomain.com` | `apps/public-web/dist/` | Public CDN-free marketing, pricing & trial signup (`/api/public/*`, `/api/owner/auth/*`). |
| `https://portal.yourdomain.com` | `apps/owner-portal/dist/` | Authenticated restaurant owner cloud (`JWT aud=pinnacle-owner`, strict CSP headers). |
| `https://admin.yourdomain.com` | `apps/admin-console/dist/` | Isolated Platform Admin operations plane (restrictable via VPN / CIDR IP allowlist + `X-Pinnacle-Zone`). |
| `https://api.yourdomain.com` | `Pinnacle.CloudApi:5050` | Shared API & payment webhook ingestion with strict rate limiting and TLS 1.3 termination. |

```bash
cd deploy/docker
docker compose up -d --build
```

### 4. Store Counter Deployment (Windows Single-File Installer)

1. Restaurant owner completes instant 14-day trial onboarding on `portal.yourdomain.com` -> opens **Software Downloads** and **License Activation Kit**.
2. Owner downloads `PINNACLE-Desktop-Setup.exe` (`< 85 MB` single-file package) on the store counter Windows PC.
3. Run interactively via Wizard UI **or** silently for multi-branch rollouts:
   ```powershell
   PINNACLE-Desktop-Setup.exe --silent --install-dir "C:\Program Files\PINNACLE"
   ```
4. Launch **PINNACLE POS Desktop** -> Sign in with **Owner Email + Password** (or paste License Key `PNC-V2-...`) inside Settings -> Syncs Ed25519 offline license, downloads format presets & tax packs, starts local `Pinnacle.LocalHub (:5080)`, and displays LAN URLs for:
   - **Tabletop Diner QR Ordering:** `http://<counter-lan-ip>:5080/guest/?table=T1`
   - **Direct Web Storefront:** `http://<counter-lan-ip>:5080/order/`
   - **1080p Kitchen Token Display:** `http://<counter-lan-ip>:5080/token-display/` (or built-in 2nd monitor popup!)

### 5. Android Handheld & KDS Fleet Provisioning

1. From Owner Portal **Downloads**, install `app-captain-release.apk`, `app-kds-release.apk`, `app-manager-release.apk`, `app-owner-release.apk`, or `app-attendance-release.apk` onto store Android tablets/phones on the same store Wi-Fi LAN.
2. Pair via mTLS QR code generated inside **POS Terminal -> Hardware & Ops Settings**.
3. Run verification gate (`dotnet test` + `scripts/verify-e2e-headless.mjs`) after every upgrade before tagging a store release.
