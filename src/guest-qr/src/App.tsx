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

import { useState } from "react";

interface MenuItemView {
  itemId: string;
  name: string;
  unitPriceMinor: number;
  dietaryTag: string;
  allergens: string[];
  fssaiLicenseRef: string;
  card400Url: string;
  hero1080Url: string;
}

const SAMPLE_MENU: MenuItemView[] = [
  {
    itemId: "11111111-1111-7111-8111-111111111101",
    name: "Smoked Paneer Tikka",
    unitPriceMinor: 34500,
    dietaryTag: "VEG",
    allergens: ["CONTAINS_DAIRY", "CASHEW_TRACES"],
    fssaiLicenseRef: "FSSAI 11223344556677",
    card400Url: "/media/paneer-tikka/card_400.webp",
    hero1080Url: "/media/paneer-tikka/hero_1080.webp"
  }
];

export function GuestQrApp() {
  const [routeMode, setRouteMode] = useState<"LOCAL_WIFI" | "OPT_IN_EDGE_RELAY">("LOCAL_WIFI");
  const [customerTokenAudience] = useState<"pinnacle-customer">("pinnacle-customer");
  const [cartQty, setCartQty] = useState<number>(1);
  const [cartStatus, setCartStatus] = useState<string>("DRAFT");
  const [rating, setRating] = useState<number>(5);
  const [reviewSubmitted, setReviewSubmitted] = useState<boolean>(false);

  return (
    <main style={{ maxWidth: 520, margin: "0 auto", padding: 16 }}>
      <header style={{ display: "flex", alignItems: "center", justifyContent: "space-between", marginBottom: 16 }}>
        <img src="./pinnacle-wordmark-horizontal.svg" alt="PINNACLE" style={{ height: 42 }} />
        <span style={{ fontSize: 12, padding: "4px 8px", borderRadius: 6, background: "#1E293B", color: "#D4AF37" }}>
          {routeMode === "LOCAL_WIFI" ? "LAN Wi-Fi Direct (0 Internet)" : "Opt-In Zero-Retention Relay"}
        </span>
      </header>

      <section style={{ marginBottom: 16, padding: 12, borderRadius: 10, background: "#1E293B" }}>
        <div style={{ display: "flex", gap: 8, marginBottom: 8 }}>
          <button type="button" onClick={() => setRouteMode("LOCAL_WIFI")}>Local Wi-Fi Default</button>
          <button type="button" onClick={() => setRouteMode("OPT_IN_EDGE_RELAY")}>Cellular Relay (Opt-In)</button>
        </div>
        <small style={{ color: "#94A3B8" }}>Customer Auth Scope: {customerTokenAudience} (isolated from Staff APIs)</small>
      </section>

      {SAMPLE_MENU.map((item) => (
        <article key={item.itemId} style={{ padding: 14, borderRadius: 12, background: "#1E293B", marginBottom: 14 }}>
          <h2 style={{ margin: "0 0 6px 0", color: "#F8FAFC" }}>{item.name}</h2>
          <p style={{ margin: "0 0 6px 0", color: "#22C55E", fontSize: 13 }}>
            {item.dietaryTag} | Allergens: {item.allergens.join(", ")} | {item.fssaiLicenseRef}
          </p>
          <p style={{ margin: "0 0 10px 0", color: "#94A3B8", fontSize: 12 }}>
            Media renditions: {item.card400Url} / {item.hero1080Url}
          </p>
          <div style={{ display: "flex", alignItems: "center", gap: 10 }}>
            <span>Qty: {cartQty}</span>
            <button type="button" onClick={() => setCartQty((q) => q + 1)}>+1</button>
            <button type="button" onClick={() => setCartStatus("PENDING_APPROVAL")}>
              Submit Cart (Pending Captain Approval)
            </button>
          </div>
          {cartStatus === "PENDING_APPROVAL" && (
            <p style={{ color: "#F59E0B", marginTop: 8 }}>Cart Status: PENDING_APPROVAL (Waiting Captain KOT confirmation)</p>
          )}
        </article>
      ))}

      <section style={{ padding: 14, borderRadius: 12, background: "#1E293B" }}>
        <h3 style={{ marginTop: 0 }}>E-Bill &amp; Zero-Gated Google Feedback</h3>
        <div style={{ display: "flex", gap: 6, marginBottom: 10 }}>
          {[1, 2, 3, 4, 5].map((star) => (
            <button key={star} type="button" onClick={() => setRating(star)}>
              {star} Star {rating === star ? "(Selected)" : ""}
            </button>
          ))}
        </div>
        <button type="button" onClick={() => setReviewSubmitted(true)}>Submit Rating</button>
        {reviewSubmitted && (
          <p style={{ color: "#22C55E", marginTop: 8 }}>
            Feedback saved ({rating}/5). Optional Google Review link is always shown regardless of star rating.
          </p>
        )}
      </section>
    </main>
  );
}
