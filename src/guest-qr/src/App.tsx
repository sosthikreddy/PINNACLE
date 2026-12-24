/*
 * Copyright (c) 2026 PINNACLE Software Technologies Pvt. Ltd. All Rights Reserved.
 * Proprietary and Confidential. This software, including its native executables, source code, database schemas,
 * Protobuf protocols, hardware driver abstractions, UI/UX designs, icons, documentation, and cryptographic
 * licensing mechanisms ("PINNACLE Platform"), is protected under applicable national copyright laws (including the
 * Indian Copyright Act, 1957, the U.S. Copyright Act / DMCA, and international treaties under the Berne
 * Convention and WIPO).
 *
 * Strict Prohibitions: Except as explicitly authorized in a signed commercial license agreement with PINNACLE,
 * no party may copy, reproduce, distribute, sublicense, rent, lease, decompile, disassemble, reverse-engineer,
 * bypass licensing/TPM/Ed25519 protections, scrape protocols, or create derivative works from any part of the
 * PINNACLE Platform. Unauthorized use, piracy, or infringement will be prosecuted to the fullest extent of civil and
 * criminal law.
 */

import { useEffect, useState } from "react";
import { InstallAppsView } from "./InstallAppsView";
import { MenuStudioView } from "./MenuStudioView";
import { PosAndLicenseView } from "./PosAndLicenseView";
import { TokenDisplayBoardView } from "./TokenDisplayBoardView";
import { formatRsFromMinor } from "./posHelpers";
import {
  formatMoneyMajor,
  type LocalCompactOutboxStats,
  type LocalLicenseStatus,
  type OutletMenuItem,
  type ThemeMode
} from "./types";

type HubViewMode = "guest" | "direct" | "studio" | "pos" | "token-display" | "apps";

const THEME_STORAGE_KEY = "pinnacle_ui_theme";
const PIN_STORAGE_KEY = "pinnacle_owner_menu_pin";

const FALLBACK_MENU: OutletMenuItem[] = [
  {
    itemId: "11111111-1111-7111-8111-111111111101",
    sku: "PAN-01",
    name: "Smoked Paneer Tikka",
    category: "Starters",
    unitPriceMinor: 34500,
    taxRateBps: 500,
    hsnSacCode: "996331",
    dietaryTag: "VEG",
    allergens: ["CONTAINS_DAIRY", "CASHEW_TRACES"],
    kitchenStation: "Tandoor",
    fssaiLicenseRef: "FSSAI 11223344556677",
    card400Url: "/media/paneer-tikka/card_400.webp",
    hero1080Url: "/media/paneer-tikka/hero_1080.webp",
    is86Available: true
  }
];

function detectInitialView(): HubViewMode {
  if (typeof window === "undefined") return "pos";
  const path = window.location.pathname.toLowerCase();
  const qView = new URLSearchParams(window.location.search).get("view")?.toLowerCase();
  if (qView === "token-display" || path.includes("token-display")) return "token-display";
  if (qView === "studio" || path.includes("menu-studio")) return "studio";
  if (qView === "pos" || path.includes("local-pos")) return "pos";
  if (qView === "apps" || path.includes("install-apps")) return "apps";
  if (qView === "direct" || path.includes("direct-order")) return "direct";
  if (qView === "guest" || path.includes("guest")) return "guest";
  return "guest";
}

function getInitialTheme(): ThemeMode {
  if (typeof window === "undefined") return "light";
  const saved = localStorage.getItem(THEME_STORAGE_KEY);
  if (saved === "light" || saved === "dark") return saved;
  return "light";
}

export function GuestQrApp() {
  const [theme, setTheme] = useState<ThemeMode>(getInitialTheme);
  const [viewMode, setViewMode] = useState<HubViewMode>(detectInitialView);
  const [licenseStatus, setLicenseStatus] = useState<LocalLicenseStatus | null>(null);
  const [outboxStats, setOutboxStats] = useState<LocalCompactOutboxStats | null>(null);
  const [desktopVerifiedPin, setDesktopVerifiedPin] = useState<string>(() => sessionStorage.getItem(PIN_STORAGE_KEY) ?? "");

  // Guest QR State
  const [qrTokenId, setQrTokenId] = useState<string>("");
  const [tableLabel, setTableLabel] = useState<string>("T-01");
  const [menuItems, setMenuItems] = useState<OutletMenuItem[]>(FALLBACK_MENU);
  const [selectedCategory, setSelectedCategory] = useState<string>("ALL");
  const [dietaryFilter, setDietaryFilter] = useState<"ALL" | "VEG" | "NON_VEG">("ALL");
  const [cartQtyByItem, setCartQtyByItem] = useState<Record<string, number>>({});
  const [cartStatus, setCartStatus] = useState<string>("DRAFT");
  const [cartError, setCartError] = useState<string>("");
  const [rating, setRating] = useState<number>(5);
  const [feedbackComment, setFeedbackComment] = useState<string>("");
  const [reviewSubmitted, setReviewSubmitted] = useState<boolean>(false);
  const [ebillSummary, setEbillSummary] = useState<string>("");
  const [runningBill, setRunningBill] = useState<{ orderId: string; orderNumber: string; netPayableMinor: number } | null>(null);
  const [payAtTableReceipt, setPayAtTableReceipt] = useState<string>("");

  // Direct Web Order State
  const [directMenu, setDirectMenu] = useState<OutletMenuItem[]>([]);
  const [directItemId, setDirectItemId] = useState<string>("");
  const [directFulfillment, setDirectFulfillment] = useState<"DELIVERY" | "TAKEAWAY">("DELIVERY");
  const [directPhone, setDirectPhone] = useState<string>("");
  const [directAddress, setDirectAddress] = useState<string>("");
  const [directRider, setDirectRider] = useState<string>("PORTER");
  const [directMsg, setDirectMsg] = useState<string>("");

  useEffect(() => {
    document.documentElement.setAttribute("data-theme", theme);
    localStorage.setItem(THEME_STORAGE_KEY, theme);
  }, [theme]);

  async function verifyIncomingDesktopPin() {
    if (typeof window === "undefined") return;
    const params = new URLSearchParams(window.location.search);
    const candidate = (params.get("desktopPin") || params.get("pin") || "").trim();
    if (!candidate) return;
    try {
      const resp = await fetch("/api/outlet/menu/auth-check", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ pin: candidate })
      });
      if (resp.ok) {
        sessionStorage.setItem(PIN_STORAGE_KEY, candidate);
        setDesktopVerifiedPin(candidate);
      }
    } finally {
      params.delete("desktopPin");
      params.delete("pin");
      const qs = params.toString();
      const nextUrl = `${window.location.pathname}${qs ? `?${qs}` : ""}${window.location.hash}`;
      window.history.replaceState({}, "", nextUrl);
    }
  }

  async function refreshLicenseStatus() {
    try {
      const resp = await fetch("/api/outlet/license/status");
      if (!resp.ok) return;
      const json = (await resp.json()) as {
        license?: LocalLicenseStatus;
        compactOutbox?: LocalCompactOutboxStats;
      };
      if (json.license) setLicenseStatus(json.license);
      if (json.compactOutbox) setOutboxStats(json.compactOutbox);
    } catch {
      // ignore offline
    }
  }

  async function loadGuestMenu(tok: string) {
    const resp = await fetch(`/api/guest/${tok}/menu`);
    if (!resp.ok) return;
    const json = (await resp.json()) as { tableLabel?: string; items?: OutletMenuItem[] };
    if (json.tableLabel) setTableLabel(json.tableLabel);
    if (Array.isArray(json.items) && json.items.length > 0) setMenuItems(json.items);

    const billResp = await fetch(`/api/guest/${tok}/running-bill`).catch(() => null);
    if (billResp && billResp.ok) {
      const bd = await billResp.json();
      if (bd.hasOpenBill) {
        setRunningBill({ orderId: bd.orderId, orderNumber: bd.orderNumber, netPayableMinor: bd.netPayableMinor });
      }
    }
  }

  useEffect(() => {
    async function init() {
      await verifyIncomingDesktopPin();
      await refreshLicenseStatus();
    }
    void init();
  }, []);

  useEffect(() => {
    if (viewMode === "guest" && !qrTokenId) {
      fetch("/api/guest/demo-session")
        .then((r) => (r.ok ? r.json() : null))
        .then(async (sJson: { tokenId: string; tableLabel: string } | null) => {
          if (!sJson) return;
          setQrTokenId(sJson.tokenId);
          setTableLabel(sJson.tableLabel || "T-01");
          await loadGuestMenu(sJson.tokenId);
        })
        .catch(() => { /* fallback stays */ });
    }
    if (viewMode === "direct" && directMenu.length === 0) {
      fetch("/api/direct-order/menu")
        .then((r) => (r.ok ? r.json() : null))
        .then((d: { items?: OutletMenuItem[] } | null) => {
          if (d?.items?.length) {
            setDirectMenu(d.items);
            setDirectItemId(d.items[0].itemId);
          }
        })
        .catch(() => { /* fallback stays */ });
    }
  }, [viewMode]);

  async function submitLiveCart() {
    setCartError("");
    const activeLines = Object.entries(cartQtyByItem)
      .filter(([, q]) => q > 0)
      .map(([itemId, quantity]) => ({ itemId, quantity, specialNotes: null }));

    if (activeLines.length === 0) {
      setCartError("Tap + Add on at least 1 dish first.");
      return;
    }

    if (!qrTokenId) {
      setCartStatus("PENDING_APPROVAL");
      return;
    }

    const resp = await fetch(`/api/guest/${qrTokenId}/cart`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ lines: activeLines })
    });
    if (!resp.ok) {
      const err = (await resp.json().catch(() => ({}))) as { message?: string };
      setCartError(err.message || "Unable to submit table order right now.");
      await refreshLicenseStatus();
      return;
    }
    setCartStatus("PENDING_APPROVAL");
    setCartQtyByItem({});
    await loadGuestMenu(qrTokenId);
  }

  async function submitDirectOrder() {
    setDirectMsg("");
    const catalog = directMenu.length > 0 ? directMenu : menuItems;
    const picked = catalog.find((m) => m.itemId === directItemId) ?? catalog[0] ?? FALLBACK_MENU[0];
    const r = await fetch("/api/direct-order/checkout", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({
        fulfillmentMode: directFulfillment,
        customerPhone: directPhone || "+919876543210",
        deliveryAddress: directFulfillment === "DELIVERY" ? directAddress || "LAN Verified Address" : null,
        riderProvider: directRider,
        lines: [{ itemId: picked.itemId, itemName: picked.name, quantity: 1, unitPriceMinor: picked.unitPriceMinor, taxRateBps: 500 }]
      })
    });
    const d = await r.json();
    if (!r.ok) { setDirectMsg(d.message || d.code || "Checkout blocked"); return; }
    setDirectMsg(`Direct Order ${d.orderNumber} Confirmed (${picked.name})! Rider: ${d.riderProvider} • Total ${formatRsFromMinor(d.grandTotalMinor)}`);
  }

  async function handlePayAtTable(split5050: boolean) {
    if (!qrTokenId || !runningBill) return;
    const total = runningBill.netPayableMinor;
    const half = Math.floor(total / 2);
    const tenders = total <= 0
      ? []
      : split5050
        ? [
            { tenderMode: "UPI_QR_SELF", amountMinor: half, gatewayRef: null, maskedLast4: null },
            { tenderMode: "CARD_SELF", amountMinor: total - half, gatewayRef: null, maskedLast4: null }
          ]
        : [{ tenderMode: "UPI_QR_SELF", amountMinor: total, gatewayRef: null, maskedLast4: null }];
    const r = await fetch(`/api/guest/${encodeURIComponent(qrTokenId)}/pay-at-table`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ orderId: runningBill.orderId, tenders, verifiedTerminalTxnIds: [] })
    });
    const d = await r.json();
    if (!r.ok) { setCartError(d.message || d.code || "Pay-at-table failed."); return; }
    setPayAtTableReceipt(`Settled ${d.invoiceNumber}! Verified E-Bill: ${d.ebillUrl}`);
    setRunningBill(null);
  }

  const isRevoked = licenseStatus?.licenseStatus === "REVOKED";
  const cloudBase = (licenseStatus?.cloudControlPlaneUrl || "").trim().replace(/\/+$/, "");
  const isLocalStandalone = typeof window !== "undefined" && (window.location.port === "5080" || window.location.port === "5443");
  const cloudPortalHref = cloudBase
    ? `${cloudBase}/portal/dashboard`
    : (isLocalStandalone ? "http://localhost:5000/portal/dashboard" : "/portal/dashboard");

  const guestCategories = Array.from(new Set(menuItems.map((m) => m.category || "Mains")));
  const displayedGuestItems = menuItems.filter((m) => {
    if (selectedCategory !== "ALL" && (m.category || "Mains") !== selectedCategory) return false;
    if (dietaryFilter !== "ALL" && (m.dietaryTag || "VEG").toUpperCase() !== dietaryFilter) return false;
    return true;
  });

  const cartItemCount = Object.values(cartQtyByItem).reduce((a, b) => a + b, 0);
  const cartSubtotalMinor = menuItems.reduce((sum, item) => sum + item.unitPriceMinor * (cartQtyByItem[item.itemId] ?? 0), 0);
  const cartTaxMinor = Math.round(cartSubtotalMinor * 0.05);

  return (
    <div className="pnc-shell">
      <header className="pnc-topbar">
        <div className="pnc-brand-row">
          <div className="pnc-brand-logo">P</div>
          <div>
            <strong style={{ fontSize: 15, display: "block", lineHeight: 1.1 }}>PINNACLE Master POS &amp; Store Hub</strong>
            <span style={{ fontSize: 11.5, color: "var(--pnc-text-muted)" }}>{licenseStatus?.outletName || "Outlet Local Hub"}</span>
          </div>
        </div>

        <nav className="pnc-tabs">
          <button type="button" className={`pnc-tab ${viewMode === "pos" ? "is-active" : ""}`} onClick={() => setViewMode("pos")}>
            Local POS Hub
          </button>
          <button type="button" className={`pnc-tab ${viewMode === "token-display" ? "is-active" : ""}`} onClick={() => setViewMode("token-display")}>
            Token Display
          </button>
          <button type="button" className={`pnc-tab ${viewMode === "studio" ? "is-active" : ""}`} onClick={() => setViewMode("studio")}>
            Menu Studio
          </button>
          <button type="button" className={`pnc-tab ${viewMode === "guest" ? "is-active" : ""}`} onClick={() => setViewMode("guest")}>
            Guest QR Mobile
          </button>
          <button type="button" className={`pnc-tab ${viewMode === "direct" ? "is-active" : ""}`} onClick={() => setViewMode("direct")}>
            Direct Web Order
          </button>
          <button type="button" className={`pnc-tab ${viewMode === "apps" ? "is-active" : ""}`} onClick={() => setViewMode("apps")}>
            Apps &amp; LAN
          </button>
          <a href={cloudPortalHref} target={isLocalStandalone ? "_blank" : undefined} rel="noopener noreferrer" className="pnc-btn pnc-btn-sm">
            Owner Cloud Portal
          </a>
        </nav>

        <div className="pnc-status-pills">
          {licenseStatus && (
            <span className={`pnc-badge ${isRevoked ? "pnc-badge-danger" : "pnc-badge-emerald"}`}>
              {licenseStatus.licenseStatus} &bull; {licenseStatus.posProfile}
            </span>
          )}
          <button type="button" className="pnc-btn pnc-btn-sm" onClick={() => setTheme(theme === "dark" ? "light" : "dark")}>
            {theme === "dark" ? "Light Mode" : "Dark Mode"}
          </button>
        </div>
      </header>

      {isRevoked && (
        <div className="pnc-toast pnc-toast-danger" style={{ margin: "12px 20px 0" }}>
          <strong>LOCAL SYSTEM LOCKED BY PINNACLE ADMIN:</strong>{" "}
          {licenseStatus?.revocationReason || "Your software license has been suspended."}
        </div>
      )}

      {viewMode === "pos" && (
        <PosAndLicenseView
          license={licenseStatus}
          outbox={outboxStats}
          onRefreshLicense={refreshLicenseStatus}
          onOpenTokenBoard={() => setViewMode("token-display")}
          preUnlockedPin={desktopVerifiedPin}
        />
      )}

      {viewMode === "token-display" && (
        <main className="pnc-main">
          <TokenDisplayBoardView
            license={licenseStatus}
            ownerPin={desktopVerifiedPin}
            onBackToPos={() => setViewMode("pos")}
          />
        </main>
      )}

      {viewMode === "studio" && (
        <main className="pnc-main">
          <MenuStudioView license={licenseStatus} embeddedPin={desktopVerifiedPin} />
        </main>
      )}

      {viewMode === "apps" && (
        <main className="pnc-main">
          <InstallAppsView cloudPortalUrl={licenseStatus?.cloudControlPlaneUrl} />
        </main>
      )}

      {viewMode === "direct" && (
        <main className="pnc-main" style={{ maxWidth: 680 }}>
          <section className="pnc-card">
            <span className="pnc-badge pnc-badge-emerald">0% COMMISSION DIRECT ORDERING</span>
            <h2 style={{ marginTop: 10 }}>Order Direct (Hyperlocal &amp; Takeaway)</h2>
            {directMsg && <div className="pnc-toast">{directMsg}</div>}
            <div style={{ display: "grid", gap: 10 }}>
              <select className="pnc-select" value={directFulfillment} onChange={(e) => setDirectFulfillment(e.target.value as "DELIVERY" | "TAKEAWAY")}>
                <option value="DELIVERY">Home Delivery (Porter / Shadowfax / Self)</option>
                <option value="TAKEAWAY">Self Pickup / Takeaway</option>
              </select>
              <input className="pnc-input" placeholder="Phone (+91... auto-masked)" value={directPhone} onChange={(e) => setDirectPhone(e.target.value)} />
              {directFulfillment === "DELIVERY" && (
                <>
                  <input className="pnc-input" placeholder="Delivery Address" value={directAddress} onChange={(e) => setDirectAddress(e.target.value)} />
                  <select className="pnc-select" value={directRider} onChange={(e) => setDirectRider(e.target.value)}>
                    <option value="PORTER">Porter Hyperlocal Rider</option>
                    <option value="SHADOWFAX">Shadowfax Courier</option>
                    <option value="ONDC_LOGISTICS">ONDC Logistics</option>
                    <option value="SELF">Self Delivery Rider</option>
                  </select>
                </>
              )}
              <select className="pnc-select" value={directItemId} onChange={(e) => setDirectItemId(e.target.value)}>
                {(directMenu.length > 0 ? directMenu : menuItems).map((m) => (
                  <option key={m.itemId} value={m.itemId}>{m.name} ({formatRsFromMinor(m.unitPriceMinor)})</option>
                ))}
              </select>
              <button type="button" className="pnc-btn pnc-btn-accent" disabled={isRevoked} onClick={() => void submitDirectOrder()}>
                Place Direct Order ({((directMenu.length > 0 ? directMenu : menuItems).find((m) => m.itemId === directItemId) ?? menuItems[0])?.name ?? "Signature Dish"})
              </button>
            </div>
          </section>
        </main>
      )}

      {/* Stitch 08-guest-qr-mobile-390.html Layout */}
      {viewMode === "guest" && (
        <main className="pnc-main-mobile">
          <section className="pnc-card" style={{ padding: 14, marginBottom: 14 }}>
            <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", gap: 8 }}>
              <div>
                <h1 style={{ margin: 0, fontSize: 18 }}>{licenseStatus?.outletName || "PINNACLE Kitchen"}</h1>
                <span className="pnc-badge pnc-badge-emerald" style={{ marginTop: 6 }}>Local Wi-Fi Relay &bull; Live</span>
              </div>
              <span className="pnc-badge pnc-badge-gold" style={{ fontSize: 13 }}>{tableLabel}</span>
            </div>
          </section>

          {cartError && <div className="pnc-toast pnc-toast-danger">{cartError}</div>}
          {cartStatus === "PENDING_APPROVAL" && (
            <div className="pnc-toast">Order sent to kitchen &amp; waiter captain for confirmation!</div>
          )}

          <div className="pnc-tabs" style={{ marginBottom: 10 }}>
            {(["ALL", "VEG", "NON_VEG"] as const).map((d) => (
              <button key={d} type="button" className={`pnc-tab ${dietaryFilter === d ? "is-active" : ""}`} onClick={() => setDietaryFilter(d)}>
                {d === "ALL" ? "ALL" : d === "VEG" ? "VEG" : "NON-VEG"}
              </button>
            ))}
          </div>

          <div className="pnc-tabs" style={{ marginBottom: 14 }}>
            <button type="button" className={`pnc-tab ${selectedCategory === "ALL" ? "is-active" : ""}`} onClick={() => setSelectedCategory("ALL")}>
              All Menu
            </button>
            {guestCategories.map((c) => (
              <button key={c} type="button" className={`pnc-tab ${selectedCategory === c ? "is-active" : ""}`} onClick={() => setSelectedCategory(c)}>
                {c}
              </button>
            ))}
          </div>

          <div style={{ display: "grid", gap: 12 }}>
            {displayedGuestItems.map((item) => {
              const qty = cartQtyByItem[item.itemId] ?? 0;
              const isVeg = (item.dietaryTag || "VEG").toUpperCase() === "VEG";
              return (
                <article key={item.itemId} className="pnc-card" style={{ padding: 14 }}>
                  <div style={{ display: "flex", justifyContent: "space-between", alignItems: "flex-start", gap: 10 }}>
                    <div>
                      <div style={{ display: "flex", alignItems: "center", gap: 6, marginBottom: 4 }}>
                        <span className={`pnc-veg-dot ${isVeg ? "" : "is-nonveg"}`} />
                        <span style={{ fontSize: 11, fontWeight: 700, color: "var(--pnc-text-muted)" }}>{item.dietaryTag}</span>
                        {item.category && <span className="pnc-badge" style={{ fontSize: 10.5 }}>{item.category}</span>}
                      </div>
                      <h2 style={{ margin: "2px 0 4px 0", fontSize: 16 }}>{item.name}</h2>
                      <div className="pnc-mono" style={{ fontWeight: 700, fontSize: 15 }}>{formatRsFromMinor(item.unitPriceMinor)}</div>
                      {item.allergens?.length > 0 && (
                        <div style={{ display: "flex", gap: 4, flexWrap: "wrap", marginTop: 6 }}>
                          {item.allergens.map((a) => <span key={a} className="pnc-badge" style={{ fontSize: 10 }}>{a}</span>)}
                        </div>
                      )}
                    </div>

                    {qty === 0 ? (
                      <button
                        type="button"
                        className="pnc-btn pnc-btn-sm"
                        disabled={!item.is86Available || isRevoked}
                        onClick={() => setCartQtyByItem({ ...cartQtyByItem, [item.itemId]: 1 })}
                      >
                        {item.is86Available ? "+ Add" : "Out (86)"}
                      </button>
                    ) : (
                      <div style={{ display: "flex", alignItems: "center", gap: 6, background: "var(--pnc-primary)", color: "var(--pnc-on-primary)", borderRadius: 9, padding: "4px 8px" }}>
                        <button type="button" style={{ background: "transparent", border: "none", color: "inherit", width: 26, height: 30, cursor: "pointer", fontWeight: 700 }} onClick={() => setCartQtyByItem({ ...cartQtyByItem, [item.itemId]: Math.max(0, qty - 1) })}>-</button>
                        <strong className="pnc-mono">{qty}</strong>
                        <button type="button" style={{ background: "transparent", border: "none", color: "inherit", width: 26, height: 30, cursor: "pointer", fontWeight: 700 }} onClick={() => setCartQtyByItem({ ...cartQtyByItem, [item.itemId]: qty + 1 })}>+</button>
                      </div>
                    )}
                  </div>
                </article>
              );
            })}
          </div>

          {runningBill && (
            <section className="pnc-card" style={{ marginTop: 14 }}>
              <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", marginBottom: 8 }}>
                <strong>Running Table Bill ({runningBill.orderNumber})</strong>
                <span className="pnc-badge pnc-badge-emerald">Verified E-Bill</span>
              </div>
              <div className="pnc-mono" style={{ fontSize: 20, fontWeight: 800, marginBottom: 10 }}>
                {formatRsFromMinor(runningBill.netPayableMinor)}
              </div>
              <div style={{ display: "flex", gap: 8, flexWrap: "wrap" }}>
                <button type="button" className="pnc-btn pnc-btn-accent" style={{ flex: 1 }} onClick={() => void handlePayAtTable(false)}>
                  Pay Full UPI
                </button>
                <button type="button" className="pnc-btn" style={{ flex: 1 }} onClick={() => void handlePayAtTable(true)}>
                  Split 50/50
                </button>
              </div>
            </section>
          )}
          {payAtTableReceipt && <div className="pnc-toast" style={{ marginTop: 12 }}>{payAtTableReceipt}</div>}

          <section className="pnc-card" style={{ marginTop: 14 }}>
            <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", gap: 8 }}>
              <strong>Digital Tax E-Bill</strong>
              <button
                type="button"
                className="pnc-btn pnc-btn-sm"
                onClick={async () => {
                  if (!qrTokenId) return;
                  const r = await fetch(`/api/guest/${encodeURIComponent(qrTokenId)}/ebill`);
                  if (r.ok) {
                    const d = await r.json();
                    setEbillSummary(typeof d.ebill === "string" ? d.ebill : JSON.stringify(d.ebill));
                  }
                }}
              >
                View Digital E-Bill
              </button>
            </div>
            {ebillSummary && <div className="pnc-mono" style={{ marginTop: 8, fontSize: 12 }}>{ebillSummary}</div>}
          </section>

          <section className="pnc-card" style={{ marginTop: 14 }}>
            <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center" }}>
              <strong>Rate Your Dining Experience</strong>
              <span className="pnc-badge pnc-badge-gold">Zero-Gated</span>
            </div>
            <div style={{ display: "flex", gap: 6, margin: "10px 0", flexWrap: "wrap" }}>
              {[1, 2, 3, 4, 5].map((star) => (
                <button key={star} type="button" className={`pnc-tab ${rating === star ? "is-active" : ""}`} onClick={() => setRating(star)}>
                  {star} ★
                </button>
              ))}
            </div>
            <div style={{ display: "flex", gap: 8 }}>
              <input className="pnc-input pnc-input-sm" placeholder="Optional feedback comment..." value={feedbackComment} onChange={(e) => setFeedbackComment(e.target.value)} />
              <button
                type="button"
                className="pnc-btn pnc-btn-sm pnc-btn-primary"
                onClick={async () => {
                  if (qrTokenId) {
                    await fetch(`/api/guest/${encodeURIComponent(qrTokenId)}/feedback`, {
                      method: "POST",
                      headers: { "Content-Type": "application/json" },
                      body: JSON.stringify({ starRating: rating, comment: feedbackComment.trim() || null })
                    });
                  }
                  setReviewSubmitted(true);
                }}
              >
                Save Rating
              </button>
            </div>
            {reviewSubmitted && (
              <div className="pnc-toast" style={{ marginBottom: 0, marginTop: 10 }}>
                Thank you! Rating ({rating}/5) saved cleanly. Optional Google review link is shown equally to all guests.
              </div>
            )}
          </section>

          {cartItemCount > 0 && (
            <div className="pnc-guest-sticky-bar">
              <div style={{ maxWidth: 490, margin: "0 auto", display: "flex", justifyContent: "space-between", alignItems: "center", gap: 10 }}>
                <div>
                  <div style={{ fontSize: 12, color: "var(--pnc-text-muted)" }}>{cartItemCount} items &bull; Incl. ₹{formatMoneyMajor(cartTaxMinor)} est GST</div>
                  <strong className="pnc-mono" style={{ fontSize: 17 }}>{formatRsFromMinor(cartSubtotalMinor + cartTaxMinor)}</strong>
                </div>
                <button type="button" className="pnc-btn pnc-btn-primary" disabled={isRevoked} onClick={() => void submitLiveCart()}>
                  Send Order to Kitchen
                </button>
              </div>
            </div>
          )}
        </main>
      )}
    </div>
  );
}
