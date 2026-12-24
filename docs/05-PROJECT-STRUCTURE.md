# PINNACLE — Complete Project Structure Specification (Clean Rebuild V3)

Every directory below has a single, unambiguous owner and boundary. Developers and automated build scripts strictly respect this tree.

```
PINNACLE/
├── .gitignore                               # Clean exclusions for bin/, obj/, dist/, node_modules/, *.p2b, *.pfx, .env
├── .github/
│   └── workflows/
│       └── ci-governance-and-build.yml      # Automated CI: guardrails + .NET tests + 7 Vite builds + Desktop + Android
├── Pinnacle.sln                             # Master .NET 8 solution (Cloud, LocalHub, Shared, Desktop, Tests)
│
├── brand/                                   # OFFICIAL MULTI-MODE BRAND SYSTEM (Single Source of Truth)
│   ├── brand-tokens.json                    # Master hex palette, typography scale, radius & elevation tokens
│   ├── logo/
│   │   ├── pinnacle-crest-dark.svg          # Sculptural multi-plane SVG for Dark Obsidian headers & splashes
│   │   ├── pinnacle-crest-light.svg         # Crisp high-contrast SVG for Daylight web, Portal & A4 invoices
│   │   ├── pinnacle-crest-emerald.svg       # Reversed ivory/amber emblem on Emerald #006948 surfaces
│   │   ├── pinnacle-favicon.svg             # Crisp simplified optical-grade 16px/32px mark
│   │   ├── pinnacle-thermal-mono.svg        # 1-bit high-contrast stippled/etched black-on-white stamp
│   │   └── pinnacle-wordmark-horizontal.svg # Architectural horizontal Crest + PINNACLE lockup
│   ├── showcase/                            # High-res studio sheets (Dark, Light/Stationery, 6-Mode Matrix, In-Situ)
│   ├── windows/                             # Multi-size AppIcon.ico, Splash 620x300, MSIX tiles
│   ├── android/                             # VectorDrawable ic_launcher_foreground/background/monochrome + mipmaps
│   └── thermal/                             # 384x128 1-bit PNG & GS v 0 binary escrow header (`thermal-logo.escpos.bin`)
│
├── compliance/                              # Signed Jurisdiction Tax Packs & Gateway Registries (from 2c094d8)
│   ├── jurisdiction-packs/                  # IN-GST-DPDP.json, US-SALES-TAX.json, EU-GDPR-TSE.json, GCC-ZATCA.json
│   ├── payment-providers.json               # Razorpay POS, PineLabs, PaytmPOS, Stripe Terminal config registry
│   └── aggregators.json                     # Swiggy, Zomato, ONDC, UberEats, DoorDash normalized schemas
│
├── contracts/
│   ├── proto/                               # 20 gRPC Protobuf service contracts for LAN mTLS native Android/Desktop apps
│   └── schemas/                             # JSON schemas for tax packs & signed Ed25519 entitlement bundles
│
├── docs/                                    # Architecture, Stitch Design References & Verification Reports
│   ├── 01-IMPLEMENTATION-PLAN.md            # Gated 8-phase build plan
│   ├── 02-TECHNICAL-REPORT.md               # Forensic audit + security/data architecture report
│   ├── 03-FEASIBILITY-REPORT.md             # Host toolchain + external dependency + ROI feasibility
│   ├── 04-BUILD-GUARDRAILS.md               # Automated anti-mixup & anti-regression rules (G1–G5)
│   ├── 05-PROJECT-STRUCTURE.md              # This canonical tree map
│   ├── 06-DEPLOYMENT-AND-BRAND-GUIDE.md     # Local, Docker VPS, Outlet Installer & Brand Usage playbook
│   ├── STITCH_UI_TO_API_MAPPING.md          # Complete screen -> endpoint -> DTO -> error-state contract (Phase 2/3)
│   └── design/                              # Google Stitch V3 design exports (public/, owner/, admin/, outlet/)
│
├── src/
│   ├── shared/                              # .NET 8 Shared Core Libraries (MIT / proprietary clean architecture)
│   │   ├── Pinnacle.Contracts/              # Protobuf generated gRPC & DTO contracts
│   │   ├── Pinnacle.Domain/                 # Catalogs, Jurisdiction Tax Math, Forecasting, Hospitality Verticals Math
│   │   └── Pinnacle.Security/               # Ed25519 Licensing, Monotonic Clock Guard, AES-256-GCM Backups, RBAC, PII Mask, Webhooks
│   │
│   ├── cloud/                               # SaaS Cloud Control Plane Backend (.NET 8 + PostgreSQL 16 RLS)
│   │   ├── Pinnacle.CloudApi/
│   │   │   ├── Migrations/                  # Multi-tenant RLS public schema + isolated control_admin schema
│   │   │   ├── Auth/                        # Separate Owner & Admin JWT issuers + opt-in TOTP MFA
│   │   │   ├── Endpoints/                   # PublicCatalog, OwnerPortal, AdminControlPlane, HubSync, WebhookSettlement
│   │   │   └── Program.cs                   # Cloud API Host (:5050) + --sync-checksums CLI
│   │   ├── Pinnacle.SyncVault/              # Zero-knowledge Mode B AES-256-GCM DR + Mode C financial metrics sync
│   │   └── Pinnacle.SupportBroker/          # Time-boxed zero-trust Owner-approved support diagnostics grant engine
│   │
│   ├── local-hub/                           # Offline-First Outlet Engine (.NET 8 + Store PostgreSQL 16)
│   │   ├── Pinnacle.Data/                   # Clean repository services (Orders, PayFirst, KDS, Inventory BOM, Khata, ERP Exports, Verticals)
│   │   ├── Pinnacle.Hal/                    # Hardware Abstraction (ESC/POS Ethernet/USB 9100 printer + UPI/EDC terminal bridge)
│   │   ├── Pinnacle.Media/                  # Local menu food image optimizer (4 renditions, EXIF strip, magic-byte validation)
│   │   └── Pinnacle.LocalHub/               # Outlet HTTP+SSE+Static Host (:5080) strictly mounting /pos, /guest, /order, /token-display
│   │
│   ├── desktop/                             # Native Windows Desktop Terminal & Zero-Friction Installer
│   │   ├── Pinnacle.DesktopApp/             # Single-header borderless WPF WebView2 shell + 2nd-screen Token Window + LocalHub watchdog
│   │   └── Pinnacle.DesktopInstaller/       # Self-contained single-file setup EXE (`PINNACLE-Desktop-Setup.exe`) + silent CLI mode
│   │
│   └── android/                             # Native Kotlin + Jetpack Compose LAN Fleet (Promoted & rebranded from 2c094d8)
│       ├── core-network/                    # mTLS gRPC channel factory + LAN discovery + StrongBox hardware keys
│       ├── core-database/                   # Room + SQLCipher + WorkManager FIFO offline mutation outbox
│       ├── core-ui/                         # V3 Brand Adaptive Icons & Compose Theme + ESC/POS Bluetooth/UPI helpers
│       ├── app-owner/                       # Owner Pulse & Instant Remote Manager Approvals
│       ├── app-manager/                     # Shift Cash Audits, Menu 86 Control & Variance Desk
│       ├── app-captain/                     # Tableside Floor Ordering & Modifier Pad
│       ├── app-kds/                         # Kitchen Display Board & Prep SLA Bump
│       └── app-attendance/                  # Rotating HMAC QR Staff Check-In Terminal
│
├── apps/                                    # STRICTLY ISOLATED FRONTEND WORKSPACES (7 Apps, Zero Cross-Imports)
│   ├── package.json                         # Root npm workspace (React 18, TypeScript 5.6, Vite 5)
│   ├── shared-ui/                           # Visual BrandLogo SVG (all modes), Icon SVGs, Currency Formatters, CSS Tokens ONLY
│   ├── public-web/                          # Bundle 1: `/` Public Marketing Website, Features, Pricing, FAQ, Signup, Login
│   ├── owner-portal/                        # Bundle 2: `/portal/*` Guided Onboarding, Dashboard, Outlets, Billing, Licenses, Downloads
│   ├── admin-console/                       # Bundle 3: `:5500/` Internal SaaS Control Plane (Bootstrap/Login, Tenants 360, Plans, Audit, Health)
│   ├── pos-desktop/                         # Bundle 4: `/pos/*` Counter POS Terminal, Floor Plan, KDS, Menu, Inventory, Reports, 6 Verticals
│   ├── guest-qr/                            # Bundle 5: `/guest/*` Pure 390px Diner QR Menu -> Modifiers -> Kitchen Track -> CGST/SGST Pay
│   ├── direct-order/                        # Bundle 6: `/order/*` Commission-Free Branded Web Storefront -> Checkout -> Live Token
│   └── token-board/                         # Bundle 7: `/token-display/*` Dual-Column 1080p Obsidian Pickup Display (SSE live)
│
├── deploy/                                  # Container & Reverse Proxy Topologies
│   └── docker/
│       ├── docker-compose.yml               # Production cloud stack (Postgres 16 RLS, CloudApi, Nginx TLS Gateway)
│       └── nginx/default.conf               # Strict hostname separation (www, portal, admin, api)
│
├── tools/
│   └── Pinnacle.BrandAssets/                # SkiaSharp generator converting vector facets -> ICO, PNG, MSIX tiles & 1-bit ESC/POS
│
├── scripts/
│   ├── gateway.mjs                          # Unified local routing proxy (:5000 Customer, :5500 Admin, :5080 Store)
│   ├── verify-guardrails.ps1                # Automated CI/Local Gate Scanner (G1–G5)
│   ├── build-all.ps1                        # Builds BrandAssets -> .NET Release -> 7 Vite apps -> Installer -> Release Sync
│   ├── start-live.ps1                       # Idempotent live environment launcher
│   └── verify-e2e-headless.mjs              # Headless Edge CDP full click-through & screenshot audit
│
└── tests/
    ├── Pinnacle.SecurityTests/              # RLS isolation, JWT audience boundary, HMAC webhook replay, Ed25519 tamper
    ├── Pinnacle.FinancialTests/             # Tax math, atomic settlement, blind shift close, credit notes, Khata aging
    ├── Pinnacle.HubIntegrationTests/        # Checkout BOM deduction, Pay-First tokens, Floor transfers, 6 verticals
    └── Pinnacle.UiSmokeTests/               # Desktop launcher config & gateway route boundary assertions
```
