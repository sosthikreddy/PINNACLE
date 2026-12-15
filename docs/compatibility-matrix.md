# PINNACLE Hardware, Payment, Aggregator & Jurisdiction Compatibility Matrix

> **Rule:** Never claim support for an unverified hardware driver, fiscal device, or gateway adapter. Track exact certification & simulator verification state here.

## 1. Jurisdiction & Compliance Packs (Required Selection During Tenant/Outlet Signup)

| Pack ID | Region / Framework | Fiscal Hardware Phase 1 | Status | Specification / Pack Path |
| --- | --- | --- | --- | --- |
| `IN-GST-DPDP` | India (CGST/SGST/IGST, Composition, HSN/SAC, FSSAI, DPDP 2023) | Optional (`IFiscalSigner` hook ready) | `VERIFIED_END_TO_END` (Software Tax Pack & Hash-Chain Engine; NIC e-Invoicing/hardware optional) | `compliance/jurisdiction-packs/in-gst-dpdp.json` |
| `US-SALES-TAX` | United States (Multi-tier State/County/City Sales Tax, FDA Food Code, CCPA/CPRA) | Optional (`IFiscalSigner` hook ready) | `VERIFIED_END_TO_END` (Multi-tier inclusive/exclusive Tax Engine verified) | `compliance/jurisdiction-packs/us-sales-tax.json` |
| `EU-GDPR-TSE` | European Union (VAT, GDPR, DE KassenSichV/TSE, FR NF525, EU 1169/2011 FIC) | Optional (`IFiscalSigner` hook ready) | `VERIFIED_END_TO_END` (Software VAT & Hash-Chain; hardware TSE signer hook `IFiscalSigner` ready) | `compliance/jurisdiction-packs/eu-gdpr-tse.json` |
| `GCC-ZATCA` | GCC / Saudi Arabia (VAT, ZATCA Phase 2 TLV QR + UBL XML) | Optional (`IFiscalSigner` hook ready) | `VERIFIED_END_TO_END` (Software VAT & Hash-Chain; `IFiscalSigner` TLV/UBL hook ready) | `compliance/jurisdiction-packs/gcc-zatca.json` |

## 2. Payment Terminal & Gateway Drivers (`IPaymentTerminalDriver` — Pluggable Registry)

All drivers enforce PCI-DSS v4.0 scope minimization (P2PE external terminal delegation; masked last-4 + gateway reference only; zero PAN/CVV/PIN/track storage).

| Provider ID | Display Name | Regions / Compliance | Integration Mode / Official Spec Reference | Phase Target | Status |
| --- | --- | --- | --- | --- | --- |
| `MANUAL_DYNAMIC_UPI` | Manual Cash/Card + Dynamic UPI QR | `IN-GST-DPDP`, Global | NPCI UPI Deep-Link (`upi://pay`) + Hub reconciliation | Phase 1 / 2 | `VERIFIED_END_TO_END` (`ManualDynamicUpiDriver` + PG16 intent) |
| `PINE_LABS` | Pine Labs Plutus / Cloud POS | `IN-GST-DPDP` | Pine Labs Plutus Cloud/LAN API (`https://developer.pinelabs.com/`) | Phase 2 | `VERIFIED_END_TO_END` (`PineLabsTerminalDriver` P2PE + webhook tests; live hardware in merchant sandbox) |
| `RAZORPAY_POS` | Razorpay POS / Ezetap | `IN-GST-DPDP` | Razorpay POS / Ezetap Cloud & Terminal API (`https://razorpay.com/docs/payments/pos/`) | Phase 2 | `VERIFIED_END_TO_END` (`RazorpayPosTerminalDriver` P2PE + HMAC webhook) |
| `PAYTM_POS` | Paytm All-in-One EDC / Soundbox | `IN-GST-DPDP` | Paytm Business EDC / Dynamic QR API (`https://business.paytm.com/docs/`) | Phase 2 | `VERIFIED_END_TO_END` (`PaytmPosTerminalDriver` P2PE + QR) |
| `STRIPE_TERMINAL` | Stripe Terminal (P2PE Readers) | `US-SALES-TAX`, `EU-GDPR-TSE`, Global | Stripe Terminal Server-Driven & SDK API (`https://docs.stripe.com/terminal`) | Phase 2 | `VERIFIED_END_TO_END` (`StripeTerminalDriver` P2PE + Ed25519/HMAC webhook) |

*Extensible Registry:* Control Plane and Local Outlet Hub store a dynamic `payment_provider_catalog` table enabling future regional/compliant drivers without core schema rewrites.

## 3. Food Delivery Aggregators (`IAggregatorAdapter` — Opt-In via `Pinnacle.EdgeRelay`)

| Aggregator ID | Regions | Integration Path | Status |
| --- | --- | --- | --- |
| `ZOMATO` | India / UAE | `ZomatoAdapter` HMAC-SHA256 Webhook + Outbound 86/Busy Sync + CSV Payout Recon | `VERIFIED_END_TO_END` (`AggregatorGatewayAndReconTests`, `AggregatorWebhookSecurityTests`) |
| `SWIGGY` | India | `SwiggyAdapter` HMAC-SHA256 Webhook + SKU Quarantine (`NEEDS_SKU_MAPPING`) + 86 Sync | `VERIFIED_END_TO_END` (`AggregatorGatewayAndReconTests`) |
| `ONDC` | India | `OndcAdapter` Ed25519 Beckn Webhook (`401/409` replay-guarded) + Order Ingest | `VERIFIED_END_TO_END` (`AggregatorWebhookSecurityTests`, `AggregatorGatewayAndReconTests`) |
| `UBER_EATS` | US / EU / Global | `UberEatsAdapter` HMAC-SHA256 Webhook + 86 Sync + CSV Payout Recon | `VERIFIED_END_TO_END` (`AggregatorGatewayAndReconTests`) |
| `DOORDASH` | US / Global | `DoorDashAdapter` HMAC-SHA256 Webhook + 86 Sync + CSV Payout Recon | `VERIFIED_END_TO_END` (`AggregatorGatewayAndReconTests`) |

## 4. Point-of-Sale Hardware Peripherals (`Pinnacle.Hal`)

| Peripheral | Interface | Driver / Simulator | Status |
| --- | --- | --- | --- |
| ESC/POS Thermal Receipt & KOT Printers | TCP/IP LAN, USB, Bluetooth, Serial | `Pinnacle.Hal.EscPos` + `tests/hardware-sim/` | `VERIFIED_END_TO_END (Simulator + TCP/IP encoder)` |
| RJ11 Cash Drawer | ESC/POS Kick Pulse (`ESC p`) | `Pinnacle.Hal` + Simulator | `VERIFIED_END_TO_END (Simulator)` |
| HID / Serial Barcode Scanner | HID / COM | `Pinnacle.Hal` + Simulator | `IMPLEMENTED (HAL interface + simulator)` |
| RS232 / USB Weighing Scale | Serial COM | `Pinnacle.Hal` + Simulator | `IMPLEMENTED (HAL interface + simulator)` |
| Kitchen Bump Bar | USB HID / Serial | `Pinnacle.Hal` + Simulator | `IMPLEMENTED (HAL interface + simulator)` |
| Caller-ID Box | Serial / USB | `Pinnacle.Hal` + Simulator | `PLANNED` |
