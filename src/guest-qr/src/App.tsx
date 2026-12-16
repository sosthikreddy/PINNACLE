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
import {
  formatMoneyMajor,
  type LocalCompactOutboxStats,
  type LocalLicenseStatus,
  type OutletMenuItem,
  type ThemeMode
} from "./types";

type HubViewMode = "guest" | "studio" | "pos" | "apps";

const THEME_STORAGE_KEY = "pinnacle_ui_theme";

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
  if (typeof window === "undefined") return "guest";
  const path = window.location.pathname.toLowerCase();
  const qView = new URLSearchParams(window.location.search).get("view")?.toLowerCase();
  if (qView === "studio" || path.includes("menu-studio")) return "studio";
  if (qView === "pos" || path.includes("local-pos")) return "pos";
  if (qView === "apps" || path.includes("install-apps")) return "apps";
  return "guest";
}

function getInitialTheme(): ThemeMode {
  if (typeof window === "undefined") return "light";
  const saved = localStorage.getItem(THEME_STORAGE_KEY);
  if (saved === "light" || saved === "dark") return saved;
  return window.matchMedia?.("(prefers-color-scheme: dark)").matches ? "dark" : "light";
}

export function GuestQrApp() {
  const [theme, setTheme] = useState<ThemeMode>(getInitialTheme);
  const [viewMode, setViewMode] = useState<HubViewMode>(detectInitialView);
  const [licenseStatus, setLicenseStatus] = useState<LocalLicenseStatus | null>(null);
  const [outboxStats, setOutboxStats] = useState<LocalCompactOutboxStats | null>(null);

  const [routeMode, setRouteMode] = useState<"LOCAL_WIFI" | "OPT_IN_EDGE_RELAY">("LOCAL_WIFI");
  const [customerTokenAudience] = useState<"pinnacle-customer">("pinnacle-customer");
  const [qrTokenId, setQrTokenId] = useState<string>("");
  const [tableLabel, setTableLabel] = useState<string>("Table-T01");
  const [menuItems, setMenuItems] = useState<OutletMenuItem[]>(FALLBACK_MENU);
  const [selectedCategory, setSelectedCategory] = useState<string>("ALL");
  const [cartQtyByItem, setCartQtyByItem] = useState<Record<string, number>>({});
  const [cartStatus, setCartStatus] = useState<string>("DRAFT");
  const [cartError, setCartError] = useState<string>("");
  const [rating, setRating] = useState<number>(5);
  const [reviewSubmitted, setReviewSubmitted] = useState<boolean>(false);

  useEffect(() => {
    document.documentElement.setAttribute("data-theme", theme);
    localStorage.setItem(THEME_STORAGE_KEY, theme);
  }, [theme]);

  async function refreshLicenseStatus() {
    try {
      const resp = await fetch("/api/outlet/license/status");
      if (resp.ok) {
        const json = (await resp.json()) as { license: LocalLicenseStatus; compactOutbox: LocalCompactOutboxStats };
        setLicenseStatus(json.license);
        setOutboxStats(json.compactOutbox);
      }
    } catch {
      // Offline non-blocking
    }
  }

  async function refreshLiveGuestMenu() {
    try {
      const paramToken = new URLSearchParams(window.location.search).get("token");
      let activeToken = paramToken;
      if (!activeToken) {
        const sResp = await fetch("/api/guest/demo-session");
        if (sResp.ok) {
          const sJson = (await sResp.json()) as { tokenId?: string };
          activeToken = sJson.tokenId ?? "";
        }
      }
      if (!activeToken) return;
      setQrTokenId(activeToken);

      const mResp = await fetch(`/api/guest/${encodeURIComponent(activeToken)}/menu`);
      if (mResp.ok) {
        const mJson = (await mResp.json()) as { table?: string; items?: OutletMenuItem[] };
        if (mJson.table) setTableLabel(mJson.table);
        if (Array.isArray(mJson.items)) setMenuItems(mJson.items);
      }
    } catch {
      // Keep fallback
    }
  }

  useEffect(() => {
    void refreshLicenseStatus();
    if (viewMode === "guest") {
      void refreshLiveGuestMenu();
    }
  }, [viewMode]);

  async function submitLiveCart() {
    setCartError("");
    const lines = Object.entries(cartQtyByItem)
      .filter(([, q]) => q > 0)
      .map(([itemId, quantity]) => ({ itemId, quantity, specialNotes: null }));

    if (lines.length === 0 && menuItems.length > 0) {
      lines.push({ itemId: menuItems[0].itemId, quantity: 1, specialNotes: null });
    }

    try {
      if (qrTokenId) {
        const resp = await fetch(`/api/guest/${encodeURIComponent(qrTokenId)}/cart`, {
          method: "POST",
          headers: { "Content-Type": "application/json" },
          body: JSON.stringify({ lines })
        });
        if (!resp.ok) {
          const err = await resp.json();
          setCartError(err.message || err.code || "Ordering currently paused.");
          return;
        }
      }
      setCartStatus("PENDING_APPROVAL");
    } catch {
      setCartError("Could not reach outlet hub.");
    }
  }

  const isRevoked = licenseStatus?.licenseStatus === "REVOKED";
  const guestCategories = Array.from(new Set(menuItems.map((m) => m.category || "Mains")));
  const displayedGuestItems = menuItems.filter(
    (m) => selectedCategory === "ALL" || (m.category || "Mains") === selectedCategory
  );

  return (
    <div className="pnc-shell">
      <header className="pnc-topbar">
        <div style={{ display: "flex", alignItems: "center", gap: 14, flexWrap: "wrap" }}>
          <img
            src="./pinnacle-wordmark-horizontal.svg"
            alt="PINNACLE"
            style={{
              height: 36,
              filter: theme === "light" ? "brightness(0.25) contrast(1.4)" : "none"
            }}
          />
          <nav className="pnc-pill-nav">
            <button type="button" className={`pnc-pill ${viewMode === "studio" ? "pnc-pill-active" : ""}`} onClick={() => setViewMode("studio")}>
              Bulk Menu Studio
            </button>
            <button type="button" className={`pnc-pill ${viewMode === "pos" ? "pnc-pill-active" : ""}`} onClick={() => setViewMode("pos")}>
              Local POS &amp; Sync
            </button>
            <button type="button" className={`pnc-pill ${viewMode === "guest" ? "pnc-pill-active" : ""}`} onClick={() => setViewMode("guest")}>
              Guest QR Menu
            </button>
            <button type="button" className={`pnc-pill ${viewMode === "apps" ? "pnc-pill-active" : ""}`} onClick={() => setViewMode("apps")}>
              Apps &amp; Downloads
            </button>
            <a href="/owner-dashboard/" className="pnc-pill">Cloud Owner Portal</a>
            <a href="/" className="pnc-pill">SaaS Admin</a>
          </nav>
        </div>

        <div style={{ display: "flex", alignItems: "center", gap: 10 }}>
          {licenseStatus && (
            <span className={`pnc-badge ${isRevoked ? "pnc-badge-revoked" : "pnc-badge-active"}`}>
              <span className="pnc-dot-pulse" />
              {licenseStatus.licenseStatus} &bull; {licenseStatus.posProfile}
            </span>
          )}
          <button type="button" className="pnc-btn" onClick={() => setTheme(theme === "dark" ? "light" : "dark")}>
            {theme === "dark" ? "Light Mode" : "Dark Mode"}
          </button>
        </div>
      </header>

      <main className="pnc-container" style={{ maxWidth: viewMode === "guest" ? 680 : 1200 }}>
        {isRevoked && (
          <div className="pnc-toast pnc-toast-danger">
            <strong>LOCAL SYSTEM LOCKED BY PINNACLE ADMIN:</strong>{" "}
            {licenseStatus?.revocationReason || "Your software license has been suspended."}
          </div>
        )}

        {viewMode === "studio" && <MenuStudioView license={licenseStatus} />}
        {viewMode === "pos" && <PosAndLicenseView license={licenseStatus} outbox={outboxStats} onRefreshLicense={refreshLicenseStatus} />}
        {viewMode === "apps" && <InstallAppsView />}

        {viewMode === "guest" && (
          <div className="pnc-animate-in">
            <section className="pnc-card">
              <div style={{ display: "flex", gap: 8, flexWrap: "wrap", alignItems: "center", justifyContent: "space-between", marginBottom: 8 }}>
                <div style={{ display: "flex", gap: 8 }}>
                  <button type="button" className={`pnc-btn ${routeMode === "LOCAL_WIFI" ? "pnc-btn-accent" : ""}`} onClick={() => setRouteMode("LOCAL_WIFI")}>
                    Local Wi-Fi Default
                  </button>
                  <button type="button" className={`pnc-btn ${routeMode === "OPT_IN_EDGE_RELAY" ? "pnc-btn-accent" : ""}`} onClick={() => setRouteMode("OPT_IN_EDGE_RELAY")}>
                    Cellular Relay (Opt-In)
                  </button>
                </div>
                <span className="pnc-badge pnc-badge-accent">{tableLabel}</span>
              </div>
              <small style={{ color: "var(--pnc-text-muted)" }}>
                Customer Scope: {customerTokenAudience} &bull; Live Items: {menuItems.length}
              </small>
            </section>

            {cartError && <div className="pnc-toast pnc-toast-danger">{cartError}</div>}

            <div style={{ display: "flex", gap: 8, flexWrap: "wrap", marginBottom: 14 }}>
              <button type="button" className={`pnc-btn ${selectedCategory === "ALL" ? "pnc-btn-accent" : ""}`} onClick={() => setSelectedCategory("ALL")}>
                All ({menuItems.length})
              </button>
              {guestCategories.map((c) => (
                <button key={c} type="button" className={`pnc-btn ${selectedCategory === c ? "pnc-btn-accent" : ""}`} onClick={() => setSelectedCategory(c)}>
                  {c}
                </button>
              ))}
            </div>

            {displayedGuestItems.map((item) => {
              const qty = cartQtyByItem[item.itemId] ?? 0;
              return (
                <article key={item.itemId} className="pnc-card pnc-card-interactive" style={{ marginBottom: 14 }}>
                  <div style={{ display: "flex", justifyContent: "space-between", alignItems: "baseline", gap: 8 }}>
                    <h2 style={{ margin: "0 0 4px 0", fontSize: 18 }}>{item.name}</h2>
                    <strong style={{ color: "var(--pnc-accent)", fontSize: 16 }}>INR {formatMoneyMajor(item.unitPriceMinor)}</strong>
                  </div>
                  <p style={{ margin: "0 0 10px 0", color: item.is86Available ? "var(--pnc-emerald)" : "var(--pnc-danger)", fontSize: 12.5, fontWeight: 600 }}>
                    {item.category || "Mains"} &bull; {item.dietaryTag}
                    {item.allergens?.length ? ` • Allergens: ${item.allergens.join(", ")}` : ""}
                    {!item.is86Available ? " • CURRENTLY OUT OF STOCK (86)" : ""}
                  </p>
                  <div style={{ display: "flex", alignItems: "center", gap: 10, flexWrap: "wrap" }}>
                    <span>Qty: <strong>{qty}</strong></span>
                    <button type="button" className="pnc-btn" disabled={!item.is86Available || isRevoked} onClick={() => setCartQtyByItem({ ...cartQtyByItem, [item.itemId]: qty + 1 })}>
                      +1 Add
                    </button>
                    <button type="button" className="pnc-btn pnc-btn-accent" disabled={!item.is86Available || isRevoked} onClick={() => void submitLiveCart()}>
                      Submit Cart (Pending Captain Approval)
                    </button>
                  </div>
                </article>
              );
            })}

            {cartStatus === "PENDING_APPROVAL" && (
              <div className="pnc-toast">Cart Status: PENDING_APPROVAL (Waiting Captain KOT confirmation)</div>
            )}

            <section className="pnc-card">
              <h3 style={{ marginTop: 0 }}>E-Bill &amp; Zero-Gated Google Feedback</h3>
              <div style={{ display: "flex", gap: 6, flexWrap: "wrap", marginBottom: 12 }}>
                {[1, 2, 3, 4, 5].map((star) => (
                  <button key={star} type="button" className={`pnc-btn ${rating === star ? "pnc-btn-accent" : ""}`} onClick={() => setRating(star)}>
                    {star} Star
                  </button>
                ))}
              </div>
              <button type="button" className="pnc-btn pnc-btn-accent" onClick={() => setReviewSubmitted(true)}>Submit Rating</button>
              {reviewSubmitted && (
                <div className="pnc-toast" style={{ marginTop: 10, marginBottom: 0 }}>
                  Feedback saved ({rating}/5). Optional Google Review link is always shown regardless of star rating.
                </div>
              )}
            </section>
          </div>
        )}
      </main>
    </div>
  );
}
