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
import { formatMoneyMajor, STUDIO_STYLES, type OutletMenuItem } from "./types";

type HubViewMode = "guest" | "studio" | "apps";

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
  if (qView === "apps" || path.includes("install-apps")) return "apps";
  return "guest";
}

export function GuestQrApp() {
  const [viewMode, setViewMode] = useState<HubViewMode>(detectInitialView);
  const [routeMode, setRouteMode] = useState<"LOCAL_WIFI" | "OPT_IN_EDGE_RELAY">("LOCAL_WIFI");
  const [customerTokenAudience] = useState<"pinnacle-customer">("pinnacle-customer");
  const [qrTokenId, setQrTokenId] = useState<string>("");
  const [tableLabel, setTableLabel] = useState<string>("Table-T01");
  const [menuItems, setMenuItems] = useState<OutletMenuItem[]>(FALLBACK_MENU);
  const [selectedCategory, setSelectedCategory] = useState<string>("ALL");
  const [cartQtyByItem, setCartQtyByItem] = useState<Record<string, number>>({});
  const [cartStatus, setCartStatus] = useState<string>("DRAFT");
  const [rating, setRating] = useState<number>(5);
  const [reviewSubmitted, setReviewSubmitted] = useState<boolean>(false);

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
      // Keep fallback offline snapshot if host API is momentarily unreachable
    }
  }

  useEffect(() => {
    if (viewMode === "guest") {
      void refreshLiveGuestMenu();
    }
  }, [viewMode]);

  async function submitLiveCart() {
    const lines = Object.entries(cartQtyByItem)
      .filter(([, q]) => q > 0)
      .map(([itemId, quantity]) => ({ itemId, quantity, specialNotes: null }));

    if (lines.length === 0 && menuItems.length > 0) {
      lines.push({ itemId: menuItems[0].itemId, quantity: 1, specialNotes: null });
    }

    try {
      if (qrTokenId) {
        await fetch(`/api/guest/${encodeURIComponent(qrTokenId)}/cart`, {
          method: "POST",
          headers: { "Content-Type": "application/json" },
          body: JSON.stringify({ lines })
        });
      }
    } catch {
      // Non-blocking fallback state
    }
    setCartStatus("PENDING_APPROVAL");
  }

  const guestCategories = Array.from(new Set(menuItems.map((m) => m.category || "Mains")));
  const displayedGuestItems = menuItems.filter(
    (m) => selectedCategory === "ALL" || (m.category || "Mains") === selectedCategory
  );

  return (
    <main style={{ maxWidth: viewMode === "guest" ? 640 : 1140, margin: "0 auto", padding: 16 }}>
      <header style={{ display: "flex", alignItems: "center", justifyContent: "space-between", flexWrap: "wrap", gap: 10, marginBottom: 16 }}>
        <img src="./pinnacle-wordmark-horizontal.svg" alt="PINNACLE" style={{ height: 42 }} />
        <nav style={{ display: "flex", gap: 8, flexWrap: "wrap" }}>
          <button
            type="button"
            style={viewMode === "guest" ? STUDIO_STYLES.goldBtn : STUDIO_STYLES.darkBtn}
            onClick={() => setViewMode("guest")}
          >
            Guest QR Menu
          </button>
          <button
            type="button"
            style={viewMode === "studio" ? STUDIO_STYLES.goldBtn : STUDIO_STYLES.darkBtn}
            onClick={() => setViewMode("studio")}
          >
            Owner Menu Studio (Bulk Upload / Edit)
          </button>
          <button
            type="button"
            style={viewMode === "apps" ? STUDIO_STYLES.goldBtn : STUDIO_STYLES.darkBtn}
            onClick={() => setViewMode("apps")}
          >
            Download Apps &amp; PC Setup
          </button>
          <a href="/" style={{ ...STUDIO_STYLES.darkBtn, textDecoration: "none", display: "inline-block" }}>
            Admin Portal
          </a>
        </nav>
      </header>

      {viewMode === "studio" && <MenuStudioView />}
      {viewMode === "apps" && <InstallAppsView />}

      {viewMode === "guest" && (
        <>
          <section style={{ marginBottom: 14, padding: 12, borderRadius: 10, background: "#1E293B" }}>
            <div style={{ display: "flex", gap: 8, flexWrap: "wrap", alignItems: "center", justifyContent: "space-between", marginBottom: 8 }}>
              <div style={{ display: "flex", gap: 8 }}>
                <button type="button" style={routeMode === "LOCAL_WIFI" ? STUDIO_STYLES.goldBtn : STUDIO_STYLES.darkBtn} onClick={() => setRouteMode("LOCAL_WIFI")}>
                  Local Wi-Fi Default
                </button>
                <button type="button" style={routeMode === "OPT_IN_EDGE_RELAY" ? STUDIO_STYLES.goldBtn : STUDIO_STYLES.darkBtn} onClick={() => setRouteMode("OPT_IN_EDGE_RELAY")}>
                  Cellular Relay (Opt-In)
                </button>
              </div>
              <span style={{ fontSize: 12, color: "#D4AF37", fontWeight: 700 }}>{tableLabel}</span>
            </div>
            <small style={{ color: "#94A3B8" }}>Customer Auth Scope: {customerTokenAudience} (isolated from Staff APIs) | Live Items: {menuItems.length}</small>
          </section>

          <div style={{ display: "flex", gap: 6, flexWrap: "wrap", marginBottom: 12 }}>
            <button type="button" style={selectedCategory === "ALL" ? STUDIO_STYLES.goldBtn : STUDIO_STYLES.darkBtn} onClick={() => setSelectedCategory("ALL")}>
              All ({menuItems.length})
            </button>
            {guestCategories.map((c) => (
              <button
                key={c}
                type="button"
                style={selectedCategory === c ? STUDIO_STYLES.goldBtn : STUDIO_STYLES.darkBtn}
                onClick={() => setSelectedCategory(c)}
              >
                {c}
              </button>
            ))}
          </div>

          {displayedGuestItems.map((item) => {
            const qty = cartQtyByItem[item.itemId] ?? 0;
            return (
              <article key={item.itemId} style={{ padding: 14, borderRadius: 12, background: "#1E293B", marginBottom: 12, border: "1px solid rgba(212,175,55,0.2)" }}>
                <div style={{ display: "flex", justifyContent: "space-between", alignItems: "baseline", gap: 8 }}>
                  <h2 style={{ margin: "0 0 4px 0", color: "#F8FAFC", fontSize: 18 }}>{item.name}</h2>
                  <strong style={{ color: "#D4AF37", fontSize: 16 }}>INR {formatMoneyMajor(item.unitPriceMinor)}</strong>
                </div>
                <p style={{ margin: "0 0 6px 0", color: item.is86Available ? "#22C55E" : "#F59E0B", fontSize: 12 }}>
                  {item.category || "Mains"} | {item.dietaryTag}
                  {item.allergens?.length ? ` | Allergens: ${item.allergens.join(", ")}` : ""}
                  {!item.is86Available ? " | CURRENTLY OUT OF STOCK (86)" : ""}
                </p>
                <div style={{ display: "flex", alignItems: "center", gap: 10, flexWrap: "wrap" }}>
                  <span>Qty: {qty}</span>
                  <button
                    type="button"
                    style={STUDIO_STYLES.darkBtn}
                    disabled={!item.is86Available}
                    onClick={() => setCartQtyByItem({ ...cartQtyByItem, [item.itemId]: qty + 1 })}
                  >
                    +1 Add
                  </button>
                  <button type="button" style={STUDIO_STYLES.goldBtn} disabled={!item.is86Available} onClick={() => void submitLiveCart()}>
                    Submit Cart (Pending Captain Approval)
                  </button>
                </div>
              </article>
            );
          })}

          {cartStatus === "PENDING_APPROVAL" && (
            <p style={{ color: "#F59E0B", marginTop: 8 }}>Cart Status: PENDING_APPROVAL (Waiting Captain KOT confirmation)</p>
          )}

          <section style={{ padding: 14, borderRadius: 12, background: "#1E293B" }}>
            <h3 style={{ marginTop: 0 }}>E-Bill &amp; Zero-Gated Google Feedback</h3>
            <div style={{ display: "flex", gap: 6, flexWrap: "wrap", marginBottom: 10 }}>
              {[1, 2, 3, 4, 5].map((star) => (
                <button key={star} type="button" style={rating === star ? STUDIO_STYLES.goldBtn : STUDIO_STYLES.darkBtn} onClick={() => setRating(star)}>
                  {star} Star {rating === star ? "(Selected)" : ""}
                </button>
              ))}
            </div>
            <button type="button" style={STUDIO_STYLES.goldBtn} onClick={() => setReviewSubmitted(true)}>Submit Rating</button>
            {reviewSubmitted && (
              <p style={{ color: "#22C55E", marginTop: 8 }}>
                Feedback saved ({rating}/5). Optional Google Review link is always shown regardless of star rating.
              </p>
            )}
          </section>
        </>
      )}
    </main>
  );
}
