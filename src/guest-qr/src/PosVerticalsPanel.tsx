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

import { useEffect, useState, type FormEvent } from "react";
import { formatRsFromMinor } from "./posHelpers";
import { buildPosAuthHeaders, type OutletMenuItem, type StockSnapshotItem } from "./types";

interface Props {
  ownerPin: string;
  operatorToken?: string;
  menuItems: OutletMenuItem[];
  onSwitchToInventory?: () => void;
}

type VerticalKey = "bakery" | "bar" | "cloud-kitchen" | "food-court" | "catering" | "gift-mess";

interface BakeryPreorder {
  preorderId: string;
  advanceReceiptNumber: string;
  pickupDatetimeUtc: string;
  customSpecsJson: string;
  estimatedTotalMinor: number;
  advancePaidMinor: number;
  status: string;
}

interface BarTab {
  tabId: string;
  tabLabel: string;
  guestName?: string | null;
  status: string;
  items: Array<{ orderLineId: string; itemName: string; quantity: number; unitPriceMinor: number; isSettled: boolean }>;
}

interface LiquorBottle {
  bottleId: string;
  stockItemId: string;
  lotCode: string;
  capacityMl: number;
  remainingMl: number;
  state: string;
}

interface VirtualBrand {
  brandId: string;
  brandCode: string;
  brandName: string;
  receiptHeaderLine1: string;
  gstinOverride?: string | null;
  isActive?: boolean;
}

interface VendorStall {
  stallId: string;
  stallCode: string;
  stallName: string;
  kotStationId: string;
  commissionBps: number;
}

interface CateringEvent {
  eventId: string;
  eventName: string;
  eventDateUtc: string;
  headcount: number;
  quotedTotalMinor: number;
  advanceCollectedMinor: number;
  status: string;
}

export function PosVerticalsPanel({ ownerPin, operatorToken, menuItems, onSwitchToInventory }: Props) {
  const [vertical, setVertical] = useState<VerticalKey>("bakery");
  const [msg, setMsg] = useState("");
  const [err, setErr] = useState("");

  // Bakery + Scale
  const [preorders, setPreorders] = useState<BakeryPreorder[]>([]);
  const [cakePickup, setCakePickup] = useState(() => new Date(Date.now() + 86_400_000).toISOString().slice(0, 16));
  const [cakeSpecs, setCakeSpecs] = useState("Belgian Truffle 2kg • Eggless");
  const [cakeEstRupees, setCakeEstRupees] = useState("2400");
  const [cakeAdvRupees, setCakeAdvRupees] = useState("1200");
  const [tareGrams, setTareGrams] = useState(250);
  const [grossGrams, setGrossGrams] = useState("1450");
  const [pricePerKgRupees, setPricePerKgRupees] = useState("850");
  const [scaleResult, setScaleResult] = useState<{ netWeightGrams: number; computedPriceMinor: number } | null>(null);
  const [barcodeInput, setBarcodeInput] = useState("210045012005");
  const [barcodeResult, setBarcodeResult] = useState<{ itemCodeOrPlu: string; weightGrams?: number; embeddedPriceMinor?: number } | null>(null);

  // Bar + Liquor ml
  const [barTabs, setBarTabs] = useState<BarTab[]>([]);
  const [bottles, setBottles] = useState<LiquorBottle[]>([]);
  const [stockItems, setStockItems] = useState<StockSnapshotItem[]>([]);
  const [newTabLabel, setNewTabLabel] = useState("BAR-COUNTER-01");
  const [newTabGuest, setNewTabGuest] = useState("");
  const [dipBottleId, setDipBottleId] = useState("");
  const [dipPhysicalMl, setDipPhysicalMl] = useState("650");

  // Cloud Kitchen
  const [brands, setBrands] = useState<VirtualBrand[]>([]);
  const [newBrandCode, setNewBrandCode] = useState("BIRYANI_HOUSE");
  const [newBrandName, setNewBrandName] = useState("Nizam Biryani House");
  const [newBrandHeader, setNewBrandHeader] = useState("Nizam Biryani House - Cloud Kitchen");

  // Food Court
  const [stalls, setStalls] = useState<VendorStall[]>([]);
  const [payouts, setPayouts] = useState<Array<{ stallName: string; totalGrossSalesMinor: number; totalPlatformCommissionMinor: number; totalNetVendorPayableMinor: number }>>([]);
  const [newStallCode, setNewStallCode] = useState("STALL-01");
  const [newStallName, setNewStallName] = useState("South Express Counter");
  const [newStallCommBps, setNewStallCommBps] = useState("1250");

  // Catering
  const [cateringEvents, setCateringEvents] = useState<CateringEvent[]>([]);
  const [newEventName, setNewEventName] = useState("");
  const [newEventDate, setNewEventDate] = useState(() => new Date(Date.now() + 3 * 86_400_000).toISOString().slice(0, 10));
  const [newEventPax, setNewEventPax] = useState("150");
  const [newEventQuote, setNewEventQuote] = useState("95000");

  // Gift Cards & Mess
  const [giftCards, setGiftCards] = useState<Array<{ cardCode: string; remainingBalanceMinor: number; status: string }>>([]);
  const [giftCardLiabilityMinor, setGiftCardLiabilityMinor] = useState(0);
  const [mealPacks, setMealPacks] = useState<Array<{ packCode: string; packName: string; remainingMeals: number; totalMeals: number }>>([]);
  const [gcCode, setGcCode] = useState("GIFT-2026-01");
  const [gcVal, setGcVal] = useState("1000");
  const [gcRedeemAmt, setGcRedeemAmt] = useState("250");
  const [mpCode, setMpCode] = useState("MESS-20");
  const [mpRedeemCode, setMpRedeemCode] = useState("");
  const [messLookup, setMessLookup] = useState("");
  const [selectedBrandId, setSelectedBrandId] = useState("");
  const [selectedStallId, setSelectedStallId] = useState("");
  const [openTabWarnings, setOpenTabWarnings] = useState<Array<{ tabLabel: string; outstandingMinor: number }>>([]);
  const [cateringDemandText, setCateringDemandText] = useState("");

  const headers = buildPosAuthHeaders(ownerPin, operatorToken);

  async function refreshAll() {
    setErr("");
    try {
      const [poR, tabR, botR, stkR, brR, stR, payR, catR, gcR, mpR] = await Promise.all([
        fetch("/api/local-pos/bakery/preorders", { headers }),
        fetch("/api/local-pos/bar/tabs", { headers }),
        fetch("/api/local-pos/bar/liquor/bottles", { headers }),
        fetch("/api/local-pos/inventory/stock-items", { headers }),
        fetch("/api/local-pos/cloud-kitchen/brands", { headers }),
        fetch("/api/local-pos/food-court/stalls", { headers }),
        fetch("/api/local-pos/food-court/payouts", { headers }),
        fetch("/api/local-pos/catering/events", { headers }),
        fetch("/api/local-pos/gift-cards", { headers }),
        fetch("/api/local-pos/meal-packs", { headers })
      ]);
      if (poR.ok) setPreorders(await poR.json());
      if (tabR.ok) setBarTabs(await tabR.json());
      if (botR.ok) {
        const bl = (await botR.json()) as LiquorBottle[];
        setBottles(bl);
        if (bl.length > 0 && !dipBottleId) setDipBottleId(bl[0].bottleId);
      }
      if (stkR.ok) setStockItems(await stkR.json());
      if (brR.ok) {
        const blist = (await brR.json()) as VirtualBrand[];
        setBrands(blist);
        if (blist.length > 0 && !selectedBrandId) setSelectedBrandId(blist[0].brandId);
      }
      if (stR.ok) {
        const slist = (await stR.json()) as VendorStall[];
        setStalls(slist);
        if (slist.length > 0 && !selectedStallId) setSelectedStallId(slist[0].stallId);
      }
      if (payR.ok) setPayouts(await payR.json());
      if (catR.ok) setCateringEvents(await catR.json());
      if (gcR.ok) {
        const gcJ = await gcR.json();
        setGiftCards(Array.isArray(gcJ) ? gcJ : (gcJ.cards ?? []));
        setGiftCardLiabilityMinor(gcJ.reconciliation?.unredeemedLiabilityRemainingMinor ?? 0);
      }
      if (mpR.ok) setMealPacks(await mpR.json());
    } catch {
      setErr("Vertical services could not be reached.");
    }
  }

  useEffect(() => {
    void refreshAll();
  }, [ownerPin, operatorToken]);

  async function handleBookPreorder(e: FormEvent) {
    e.preventDefault();
    setErr(""); setMsg("");
    const r = await fetch("/api/local-pos/bakery/preorders", {
      method: "POST",
      headers,
      body: JSON.stringify({
        pickupDatetimeUtc: new Date(cakePickup).toISOString(),
        customSpecsJson: JSON.stringify({ specs: cakeSpecs.trim() }),
        estimatedTotalMinor: Math.round(Number(cakeEstRupees || "0") * 100),
        advancePaidMinor: Math.round(Number(cakeAdvRupees || "0") * 100),
        advanceTenderMode: "CASH"
      })
    });
    const d = await r.json().catch(() => ({}));
    if (!r.ok) { setErr(d.message || d.code || "Could not book custom cake pre-order."); return; }
    setMsg(`Booked Custom Order ${d.advanceReceiptNumber} (${formatRsFromMinor(d.advancePaidMinor)} advance).`);
    await refreshAll();
  }

  async function handleTransitionPreorder(id: string, nextStatus: string) {
    setErr(""); setMsg("");
    const r = await fetch(`/api/local-pos/bakery/preorders/${id}/status`, {
      method: "POST",
      headers,
      body: JSON.stringify({ nextStatus, reason: "Bakery status update" })
    });
    if (!r.ok) { const d = await r.json().catch(() => ({})); setErr(d.message || d.code || "Transition denied."); return; }
    setMsg(`Moved order to ${nextStatus}.`);
    await refreshAll();
  }

  async function handleComputeTarePrice(overrideTare?: number) {
    const t = overrideTare ?? tareGrams;
    setTareGrams(t);
    const r = await fetch("/api/local-pos/scale/tare-price", {
      method: "POST",
      headers,
      body: JSON.stringify({
        tareWeightGrams: t,
        pricePerKgMinor: Math.round(Number(pricePerKgRupees || "850") * 100),
        grossWeightGrams: Number(grossGrams || "1000")
      })
    });
    if (r.ok) setScaleResult(await r.json());
  }

  async function handleParseBarcode() {
    setErr(""); setMsg("");
    await fetch("/api/local-pos/scale/barcode-rules", {
      method: "POST",
      headers,
      body: JSON.stringify({ prefixDigits: "21", embeddedType: "WEIGHT_GRAMS", skuDigits: 5, valueDigits: 5 })
    });
    const r = await fetch("/api/local-pos/scale/parse-barcode", {
      method: "POST",
      headers,
      body: JSON.stringify({ barcode: barcodeInput.trim() })
    });
    const d = await r.json().catch(() => ({}));
    if (!r.ok) { setErr(d.message || "Barcode parse failed."); return; }
    setBarcodeResult(d);
    setMsg(`Parsed EAN-13 Scale Barcode: SKU ${d.itemCodeOrPlu}`);
  }

  async function handleOpenBarTab(e: FormEvent) {
    e.preventDefault();
    setErr(""); setMsg("");
    const sample = menuItems[0];
    if (!sample) { setErr("Add at least 1 menu item first to start a Bar Tab."); return; }
    const r = await fetch("/api/local-pos/bar/tabs", {
      method: "POST",
      headers,
      body: JSON.stringify({
        tabLabel: newTabLabel.trim(),
        guestName: newTabGuest.trim() || null,
        lines: [{ menuItemId: sample.itemId, itemName: sample.name, quantity: 1, unitPriceMinor: sample.unitPriceMinor, taxRateBps: sample.taxRateBps || 500, taxProfile: "ALCOHOL_VAT" }]
      })
    });
    const d = await r.json().catch(() => ({}));
    if (!r.ok) { setErr(d.message || d.code || "Could not open bar tab."); return; }
    setMsg(`Opened Bar Tab ${d.tabLabel} cleanly.`);
    setNewTabGuest("");
    await refreshAll();
  }

  async function handleSettleBarTabFirstLine(tab: BarTab) {
    const unsettled = tab.items.filter((i) => !i.isSettled);
    if (unsettled.length === 0) return;
    const total = unsettled.reduce((s, i) => s + i.unitPriceMinor * i.quantity, 0);
    const r = await fetch(`/api/local-pos/bar/tabs/${tab.tabId}/partial-split`, {
      method: "POST",
      headers,
      body: JSON.stringify({
        orderLineIdsToSettle: unsettled.map((u) => u.orderLineId),
        tenders: [
          { tenderMode: "UPI", amountMinor: Math.floor(total / 2), gatewayRef: "BAR-UPI", maskedLast4: null },
          { tenderMode: "CASH", amountMinor: total - Math.floor(total / 2), gatewayRef: "BAR-CASH", maskedLast4: null }
        ]
      })
    });
    if (!r.ok) { const d = await r.json().catch(() => ({})); setErr(d.message || d.code || "Tab settle failed."); return; }
    setMsg(`Settled 50/50 Split for Bar Tab ${tab.tabLabel}!`);
    await refreshAll();
  }

  async function handleDipVariance(e: FormEvent) {
    e.preventDefault();
    if (!dipBottleId) return;
    const r = await fetch("/api/local-pos/bar/liquor/dip-variance", {
      method: "POST",
      headers,
      body: JSON.stringify({ bottleId: dipBottleId, physicalRemainingMl: Number(dipPhysicalMl || "650"), reason: "Shift bar dip reading" })
    });
    const d = await r.json().catch(() => ({}));
    if (!r.ok) { setErr(d.message || d.code || "Dip adjustment failed."); return; }
    setMsg(`Recorded Liquor Dip Variance: ${d.varianceMl ?? 0} ml delta.`);
    await refreshAll();
  }

  async function handleAddBrand(e: FormEvent) {
    e.preventDefault();
    const r = await fetch("/api/local-pos/cloud-kitchen/brands", {
      method: "POST",
      headers,
      body: JSON.stringify({
        brandCode: newBrandCode.trim(),
        brandName: newBrandName.trim(),
        receiptHeaderLine1: newBrandHeader.trim()
      })
    });
    if (!r.ok) { setErr(await r.text()); return; }
    setMsg(`Created Virtual Cloud Brand "${newBrandName}".`);
    await refreshAll();
  }

  async function handleAddStall(e: FormEvent) {
    e.preventDefault();
    const r = await fetch("/api/local-pos/food-court/stalls", {
      method: "POST",
      headers,
      body: JSON.stringify({
        stallCode: newStallCode.trim(),
        stallName: newStallName.trim(),
        kotStationId: "Main Kitchen",
        commissionBps: Number(newStallCommBps || "1250")
      })
    });
    if (!r.ok) { setErr(await r.text()); return; }
    setMsg(`Saved Food Court Vendor Stall "${newStallName}".`);
    await refreshAll();
  }

  async function handleCreateEvent(e: FormEvent) {
    e.preventDefault();
    const r = await fetch("/api/local-pos/catering/events", {
      method: "POST",
      headers,
      body: JSON.stringify({
        eventName: newEventName.trim(),
        eventDateUtc: new Date(newEventDate).toISOString(),
        headcount: Number(newEventPax || "100"),
        quotedTotalMinor: Math.round(Number(newEventQuote || "50000") * 100),
        dishes: []
      })
    });
    if (!r.ok) { setErr(await r.text()); return; }
    setMsg(`Created Catering Event "${newEventName}" cleanly.`);
    setNewEventName("");
    await refreshAll();
  }

  async function handleRecordMilestone(eventId: string, amountMinor: number) {
    const r = await fetch(`/api/local-pos/catering/events/${eventId}/milestones`, {
      method: "POST",
      headers,
      body: JSON.stringify({ milestoneLabel: "Advance Payment", amountMinor, tenderMode: "UPI" })
    });
    if (r.ok) { setMsg("Catering milestone advance collected!"); await refreshAll(); }
  }

  const statuses: Array<{ key: string; label: string }> = [
    { key: "BOOKED", label: "BOOKED" },
    { key: "IN_PREP", label: "IN PREP / BAKING" },
    { key: "READY", label: "READY" },
    { key: "FULFILLED", label: "FULFILLED" }
  ];

  return (
    <div style={{ display: "grid", gap: 16 }}>
      {err && <div className="pnc-toast pnc-toast-danger">{err}</div>}
      {msg && <div className="pnc-toast">{msg}</div>}

      <section className="pnc-card">
        <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", flexWrap: "wrap", gap: 10, marginBottom: 14 }}>
          <div>
            <h2 style={{ margin: 0, fontSize: 20 }}>Hospitality Verticals &amp; Multi-Format Modules</h2>
            <small style={{ color: "var(--pnc-text-muted)" }}>
              Bakery Pre-Orders &amp; Scale &bull; Bar Tabs &amp; Liquor ml &bull; Cloud Kitchen &bull; Food Court &bull; Catering BEO &bull; Mess Packs
            </small>
          </div>
          <span className="pnc-badge pnc-badge-emerald">6 Verticals Live</span>
        </div>

        <div className="pnc-tabs">
          <button type="button" className={`pnc-tab ${vertical === "bakery" ? "is-active" : ""}`} onClick={() => setVertical("bakery")}>Bakery &amp; Weight Scale</button>
          <button type="button" className={`pnc-tab ${vertical === "bar" ? "is-active" : ""}`} onClick={() => setVertical("bar")}>Bar Tabs &amp; Liquor ml</button>
          <button type="button" className={`pnc-tab ${vertical === "cloud-kitchen" ? "is-active" : ""}`} onClick={() => setVertical("cloud-kitchen")}>Cloud Kitchen Brands</button>
          <button type="button" className={`pnc-tab ${vertical === "food-court" ? "is-active" : ""}`} onClick={() => setVertical("food-court")}>Food Court Stalls</button>
          <button type="button" className={`pnc-tab ${vertical === "catering" ? "is-active" : ""}`} onClick={() => setVertical("catering")}>Catering Events &amp; BEO</button>
          <button type="button" className={`pnc-tab ${vertical === "gift-mess" ? "is-active" : ""}`} onClick={() => setVertical("gift-mess")}>Gift Cards &amp; Mess Packs</button>
          {onSwitchToInventory && (
            <button type="button" className="pnc-tab" onClick={onSwitchToInventory}>AvT Inventory &amp; POs &rarr;</button>
          )}
        </div>
      </section>

      {vertical === "bakery" && (
        <div className="pnc-counter-split">
          <section className="pnc-card">
            <h3 style={{ marginTop: 0 }}>Bakery Pre-Orders &amp; Custom Cake Booking</h3>
            <form onSubmit={handleBookPreorder} style={{ display: "grid", gridTemplateColumns: "repeat(auto-fit, minmax(150px, 1fr))", gap: 8, marginBottom: 16 }}>
              <input className="pnc-input pnc-input-sm" type="datetime-local" value={cakePickup} onChange={(e) => setCakePickup(e.target.value)} required />
              <input className="pnc-input pnc-input-sm" value={cakeSpecs} onChange={(e) => setCakeSpecs(e.target.value)} placeholder="Cake Flavor & Weight" required />
              <input className="pnc-input pnc-input-sm" type="number" value={cakeEstRupees} onChange={(e) => setCakeEstRupees(e.target.value)} placeholder="Estimate ₹" required />
              <input className="pnc-input pnc-input-sm" type="number" value={cakeAdvRupees} onChange={(e) => setCakeAdvRupees(e.target.value)} placeholder="Advance ₹" required />
              <button type="submit" className="pnc-btn pnc-btn-sm pnc-btn-primary">+ Book Custom Order</button>
            </form>

            <div className="pnc-grid-4">
              {statuses.map((st) => {
                const colItems = preorders.filter((p) => p.status === st.key);
                return (
                  <div key={st.key} style={{ background: "var(--pnc-surface-low)", borderRadius: 12, padding: 10, border: "1px solid var(--pnc-border)" }}>
                    <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", marginBottom: 8 }}>
                      <strong style={{ fontSize: 12 }}>{st.label}</strong>
                      <span className="pnc-badge">{colItems.length}</span>
                    </div>
                    {colItems.length === 0 ? (
                      <small style={{ color: "var(--pnc-text-muted)" }}>None</small>
                    ) : (
                      <div style={{ display: "grid", gap: 8 }}>
                        {colItems.map((po) => {
                          let label = po.customSpecsJson;
                          try { label = JSON.parse(po.customSpecsJson).specs ?? label; } catch { /* raw */ }
                          return (
                            <div key={po.preorderId} style={{ background: "var(--pnc-surface)", padding: 10, borderRadius: 8, border: "1px solid var(--pnc-border)", fontSize: 12 }}>
                              <div className="pnc-mono"><strong>{po.advanceReceiptNumber}</strong></div>
                              <div style={{ margin: "4px 0" }}>{label}</div>
                              <div className="pnc-mono" style={{ color: "var(--pnc-emerald)" }}>{formatRsFromMinor(po.advancePaidMinor)} Paid</div>
                              {st.key === "BOOKED" && (
                                <button type="button" className="pnc-btn pnc-btn-sm" style={{ marginTop: 6, width: "100%" }} onClick={() => void handleTransitionPreorder(po.preorderId, "IN_PREP")}>
                                  Start Baking &rarr;
                                </button>
                              )}
                              {st.key === "IN_PREP" && (
                                <button type="button" className="pnc-btn pnc-btn-sm pnc-btn-emerald" style={{ marginTop: 6, width: "100%" }} onClick={() => void handleTransitionPreorder(po.preorderId, "READY")}>
                                  Mark Ready &rarr;
                                </button>
                              )}
                              {st.key === "READY" && (
                                <button
                                  type="button"
                                  className="pnc-btn pnc-btn-sm pnc-btn-primary"
                                  style={{ marginTop: 6, width: "100%" }}
                                  onClick={async () => {
                                    const bal = Math.max(0, po.estimatedTotalMinor - po.advancePaidMinor);
                                    const sample = menuItems[0];
                                    const r = await fetch(`/api/local-pos/bakery/preorders/${po.preorderId}/fulfill`, {
                                      method: "POST",
                                      headers,
                                      body: JSON.stringify({
                                        finalLines: [{ itemId: sample?.itemId ?? po.preorderId, itemName: label || "Custom Cake Balance", quantityOrWeight: 1, unitPriceMinor: po.estimatedTotalMinor, taxRateBps: 500, hsnSacCode: "1905", kitchenStation: "Bakery", isTaxInclusive: false }],
                                        balanceTenders: bal > 0 ? [{ tenderMode: "CASH", amountMinor: bal, gatewayRef: "CAKE-BAL", maskedLast4: null }] : []
                                      })
                                    });
                                    if (r.ok) { setMsg(`Fulfilled Preorder ${po.advanceReceiptNumber}!`); await refreshAll(); }
                                    else { const d = await r.json().catch(() => ({})); setErr(d.message || d.code || "Fulfill failed."); }
                                  }}
                                >
                                  Fulfill &amp; Settle &rarr;
                                </button>
                              )}
                            </div>
                          );
                        })}
                      </div>
                    )}
                  </div>
                );
              })}
            </div>
          </section>

          <section className="pnc-card">
            <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", marginBottom: 10 }}>
              <h3 style={{ margin: 0 }}>Scale Tare &amp; EAN-13 Barcode</h3>
              <span className="pnc-badge pnc-badge-emerald">USB-HID Live</span>
            </div>

            <div className="pnc-card-dark" style={{ marginBottom: 12 }}>
              <div style={{ display: "flex", justifyContent: "space-between", fontSize: 12, color: "#94a3b8" }}>
                <span>NET WEIGHT</span>
                <span className="pnc-mono" style={{ color: "#34d399", fontSize: 18, fontWeight: 700 }}>
                  {((scaleResult?.netWeightGrams ?? Math.max(0, Number(grossGrams || "0") - tareGrams)) / 1000).toFixed(3)} kg
                </span>
              </div>
              <div style={{ fontSize: 12, marginTop: 8, color: "#cbd5e1", display: "grid", gap: 3 }}>
                <div>Gross: {(Number(grossGrams || "0") / 1000).toFixed(3)} kg &bull; Tare: {(tareGrams / 1000).toFixed(3)} kg</div>
                <div>Rate/kg: ₹{pricePerKgRupees}</div>
                <div className="pnc-mono" style={{ fontSize: 18, color: "#facc15", marginTop: 4 }}>
                  Computed Total: {scaleResult ? formatRsFromMinor(scaleResult.computedPriceMinor) : `₹${((Math.max(0, Number(grossGrams || "0") - tareGrams) / 1000) * Number(pricePerKgRupees || "0")).toFixed(2)}`}
                </div>
              </div>
            </div>

            <div style={{ display: "grid", gridTemplateColumns: "1fr 1fr", gap: 6, marginBottom: 10 }}>
              <input className="pnc-input pnc-input-sm" type="number" value={grossGrams} onChange={(e) => setGrossGrams(e.target.value)} placeholder="Gross g" />
              <input className="pnc-input pnc-input-sm" type="number" value={pricePerKgRupees} onChange={(e) => setPricePerKgRupees(e.target.value)} placeholder="Rate/kg ₹" />
            </div>
            <div style={{ display: "grid", gridTemplateColumns: "1fr 1fr", gap: 6, marginBottom: 12 }}>
              {[50, 120, 250, 0].map((t) => (
                <button key={t} type="button" className={`pnc-btn pnc-btn-sm ${tareGrams === t ? "pnc-btn-primary" : ""}`} onClick={() => void handleComputeTarePrice(t)}>
                  {t === 0 ? "Zero Tare" : `${(t / 1000).toFixed(3)} kg Tare`}
                </button>
              ))}
            </div>

            <div className="pnc-label">Embedded Barcode Prefix Parser (EAN-13)</div>
            <div style={{ display: "flex", gap: 6 }}>
              <input className="pnc-input pnc-input-sm pnc-mono" value={barcodeInput} onChange={(e) => setBarcodeInput(e.target.value)} />
              <button type="button" className="pnc-btn pnc-btn-sm pnc-btn-accent" onClick={() => void handleParseBarcode()}>Parse</button>
            </div>
            {barcodeResult && (
              <div style={{ marginTop: 8, padding: 8, borderRadius: 8, background: "var(--pnc-surface-low)", fontSize: 12 }} className="pnc-mono">
                SKU: {barcodeResult.itemCodeOrPlu} &bull; Weight: {barcodeResult.weightGrams ?? 0}g
              </div>
            )}
          </section>
        </div>
      )}

      {vertical === "bar" && (
        <div className="pnc-grid-2">
          <section className="pnc-card">
            <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", flexWrap: "wrap", gap: 8, marginBottom: 8 }}>
              <h3 style={{ margin: 0 }}>Open Bar Tabs &amp; 50/50 Split Settle</h3>
              <button
                type="button"
                className="pnc-btn pnc-btn-sm"
                onClick={async () => {
                  const r = await fetch("/api/local-pos/bar/tabs/open-warning", { headers });
                  if (r.ok) {
                    const list = await r.json();
                    setOpenTabWarnings(Array.isArray(list) ? list : []);
                    setMsg(`Shift Handover Check: ${Array.isArray(list) ? list.length : 0} open bar tab(s) awaiting settlement.`);
                  }
                }}
              >
                Shift Open-Tab Check
              </button>
            </div>
            {openTabWarnings.length > 0 && (
              <div className="pnc-toast" style={{ marginBottom: 10 }}>
                Shift Warning: {openTabWarnings.map((w) => w.tabLabel).join(", ")} still open.
              </div>
            )}
            <form onSubmit={handleOpenBarTab} style={{ display: "flex", gap: 8, flexWrap: "wrap", marginBottom: 12 }}>
              <input className="pnc-input pnc-input-sm" style={{ flex: 1 }} value={newTabLabel} onChange={(e) => setNewTabLabel(e.target.value)} placeholder="Tab Label (e.g. BAR-01)" required />
              <input className="pnc-input pnc-input-sm" style={{ flex: 1 }} value={newTabGuest} onChange={(e) => setNewTabGuest(e.target.value)} placeholder="Guest Name (optional)" />
              <button type="submit" className="pnc-btn pnc-btn-sm pnc-btn-primary">+ Open / Append Tab</button>
            </form>
            {barTabs.length === 0 ? (
              <p style={{ margin: 0, color: "var(--pnc-text-muted)" }}>No open bar tabs right now.</p>
            ) : (
              <div style={{ display: "grid", gap: 8 }}>
                {barTabs.map((t) => (
                  <div key={t.tabId} className="pnc-kpi" style={{ display: "flex", justifyContent: "space-between", alignItems: "center", gap: 8 }}>
                    <div>
                      <strong>{t.tabLabel}</strong> {t.guestName ? `• ${t.guestName}` : ""}
                      <div style={{ fontSize: 12, color: "var(--pnc-text-muted)" }}>{t.items.length} drink lines &bull; {t.status}</div>
                    </div>
                    <button type="button" className="pnc-btn pnc-btn-sm pnc-btn-emerald" onClick={() => void handleSettleBarTabFirstLine(t)}>
                      Settle 50/50 Split
                    </button>
                  </div>
                ))}
              </div>
            )}
          </section>

          <section className="pnc-card">
            <h3 style={{ marginTop: 0 }}>Liquor Bottle Inventory &amp; Shift Dip Variance (ml)</h3>
            <form onSubmit={handleDipVariance} style={{ display: "flex", gap: 8, flexWrap: "wrap", marginBottom: 12 }}>
              <select className="pnc-select pnc-select-sm" style={{ flex: 1 }} value={dipBottleId} onChange={(e) => setDipBottleId(e.target.value)}>
                {bottles.map((b) => <option key={b.bottleId} value={b.bottleId}>{b.lotCode} ({b.remainingMl}/{b.capacityMl} ml)</option>)}
              </select>
              <input className="pnc-input pnc-input-sm" style={{ width: 120 }} type="number" value={dipPhysicalMl} onChange={(e) => setDipPhysicalMl(e.target.value)} placeholder="Dip ml" required />
              <button type="submit" className="pnc-btn pnc-btn-sm pnc-btn-accent" disabled={!dipBottleId}>Audit Dip ml</button>
            </form>
            {stockItems.length > 0 && bottles.length === 0 && (
              <button
                type="button"
                className="pnc-btn pnc-btn-sm"
                onClick={async () => {
                  await fetch("/api/local-pos/bar/liquor/bottles", {
                    method: "POST",
                    headers,
                    body: JSON.stringify({ stockItemId: stockItems[0].stockItemId, lotCode: "BTL-750-NEW", bottleCapacityMl: 750 })
                  });
                  await refreshAll();
                }}
              >
                + Log Open 750ml Bottle Intake
              </button>
            )}
            <div className="pnc-table-wrap">
              <table className="pnc-table">
                <thead><tr><th>Lot Code</th><th>Remaining</th><th>State</th></tr></thead>
                <tbody>
                  {bottles.map((b) => (
                    <tr key={b.bottleId}>
                      <td className="pnc-mono">{b.lotCode}</td>
                      <td className="pnc-mono">{b.remainingMl} / {b.capacityMl} ml</td>
                      <td><span className="pnc-badge pnc-badge-gold">{b.state}</span></td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </section>
        </div>
      )}

      {vertical === "cloud-kitchen" && (
        <section className="pnc-card">
          <h3 style={{ marginTop: 0 }}>Cloud Kitchen Virtual Brand Switcher</h3>
          <form onSubmit={handleAddBrand} style={{ display: "flex", gap: 8, flexWrap: "wrap", marginBottom: 14 }}>
            <input className="pnc-input pnc-input-sm" style={{ maxWidth: 160 }} value={newBrandCode} onChange={(e) => setNewBrandCode(e.target.value)} placeholder="Brand Code" required />
            <input className="pnc-input pnc-input-sm" style={{ flex: 1 }} value={newBrandName} onChange={(e) => setNewBrandName(e.target.value)} placeholder="Virtual Brand Name" required />
            <input className="pnc-input pnc-input-sm" style={{ flex: 1 }} value={newBrandHeader} onChange={(e) => setNewBrandHeader(e.target.value)} placeholder="Receipt Header Line 1" required />
            <button type="submit" className="pnc-btn pnc-btn-sm pnc-btn-primary">+ Save Virtual Brand</button>
          </form>
          {brands.length > 0 && menuItems.length > 0 && (
            <div style={{ display: "flex", gap: 8, flexWrap: "wrap", marginBottom: 14, alignItems: "center" }}>
              <select className="pnc-select pnc-select-sm" style={{ maxWidth: 220 }} value={selectedBrandId} onChange={(e) => setSelectedBrandId(e.target.value)}>
                {brands.map((b) => <option key={b.brandId} value={b.brandId}>{b.brandName}</option>)}
              </select>
              <button
                type="button"
                className="pnc-btn pnc-btn-sm"
                onClick={async () => {
                  const m = menuItems[0];
                  const r = await fetch(`/api/local-pos/cloud-kitchen/brands/${selectedBrandId}/items`, {
                    method: "POST",
                    headers,
                    body: JSON.stringify({ masterItemId: m.itemId, brandDisplayName: m.name, brandPriceMinor: m.unitPriceMinor, kitchenStationOverride: m.kitchenStation })
                  });
                  if (r.ok) setMsg(`Mapped "${m.name}" to virtual brand cleanly!`);
                  else setErr(await r.text());
                }}
              >
                Map Top Dish to Brand
              </button>
              <button
                type="button"
                className="pnc-btn pnc-btn-sm pnc-btn-emerald"
                onClick={async () => {
                  const m = menuItems[0];
                  const r = await fetch("/api/local-pos/cloud-kitchen/checkout", {
                    method: "POST",
                    headers,
                    body: JSON.stringify({
                      brandId: selectedBrandId,
                      channel: "SWIGGY",
                      lines: [{ itemId: m.itemId, itemName: m.name, quantity: 1, unitPriceMinor: m.unitPriceMinor, taxRateBps: 500 }],
                      tenders: [{ tenderMode: "UPI", amountMinor: Math.round(m.unitPriceMinor * 1.05), gatewayRef: "VK-UPI", maskedLast4: null }]
                    })
                  });
                  const d = await r.json().catch(() => ({}));
                  if (r.ok) setMsg(`Virtual Brand Order ${d.invoiceNumber ?? "ISSUED"} settled with branded receipt!`);
                  else setErr(d.message || d.code || "Brand checkout failed.");
                }}
              >
                Fire Brand Order ({menuItems[0].name})
              </button>
            </div>
          )}
          <div className="pnc-grid-3">
            {brands.map((b) => (
              <div key={b.brandId} className="pnc-kpi">
                <strong>{b.brandName}</strong>
                <div style={{ fontSize: 12, color: "var(--pnc-text-muted)" }}>{b.brandCode} &bull; {b.receiptHeaderLine1}</div>
                <span className="pnc-badge pnc-badge-emerald" style={{ marginTop: 6 }}>{b.isActive ? "ACTIVE" : "PAUSED"}</span>
              </div>
            ))}
          </div>
        </section>
      )}

      {vertical === "food-court" && (
        <section className="pnc-card">
          <h3 style={{ marginTop: 0 }}>Food Court Vendor Stalls &amp; Commission Settlement</h3>
          <form onSubmit={handleAddStall} style={{ display: "flex", gap: 8, flexWrap: "wrap", marginBottom: 14 }}>
            <input className="pnc-input pnc-input-sm" style={{ maxWidth: 140 }} value={newStallCode} onChange={(e) => setNewStallCode(e.target.value)} placeholder="Stall Code" required />
            <input className="pnc-input pnc-input-sm" style={{ flex: 1 }} value={newStallName} onChange={(e) => setNewStallName(e.target.value)} placeholder="Vendor Stall Name" required />
            <input className="pnc-input pnc-input-sm" style={{ maxWidth: 140 }} type="number" value={newStallCommBps} onChange={(e) => setNewStallCommBps(e.target.value)} placeholder="Comm bps (1250)" required />
            <button type="submit" className="pnc-btn pnc-btn-sm pnc-btn-primary">+ Upsert Stall</button>
          </form>
          {stalls.length > 0 && menuItems.length > 0 && (
            <div style={{ display: "flex", gap: 8, flexWrap: "wrap", marginBottom: 14, alignItems: "center" }}>
              <select className="pnc-select pnc-select-sm" style={{ maxWidth: 220 }} value={selectedStallId} onChange={(e) => setSelectedStallId(e.target.value)}>
                {stalls.map((s) => <option key={s.stallId} value={s.stallId}>{s.stallName}</option>)}
              </select>
              <button
                type="button"
                className="pnc-btn pnc-btn-sm"
                onClick={async () => {
                  const m = menuItems[0];
                  const r = await fetch("/api/local-pos/food-court/assign-item", { method: "POST", headers, body: JSON.stringify({ itemId: m.itemId, stallId: selectedStallId }) });
                  if (r.ok) setMsg(`Assigned "${m.name}" to stall cleanly!`);
                }}
              >
                Assign Top Dish to Stall
              </button>
              <button
                type="button"
                className="pnc-btn pnc-btn-sm pnc-btn-emerald"
                onClick={async () => {
                  const m = menuItems[0];
                  const r = await fetch("/api/local-pos/food-court/checkout", {
                    method: "POST",
                    headers,
                    body: JSON.stringify({
                      issueToken: true,
                      lines: [{ stallId: selectedStallId, itemId: m.itemId, itemName: m.name, quantity: 1, unitPriceMinor: m.unitPriceMinor, taxRateBps: 500 }],
                      tenders: [{ tenderMode: "CASH", amountMinor: Math.round(m.unitPriceMinor * 1.05), gatewayRef: "FC-CASH", maskedLast4: null }]
                    })
                  });
                  const d = await r.json().catch(() => ({}));
                  if (r.ok) { setMsg(`Food Court Ticket #${d.tokenNumber ?? "?"} & Vendor Commission Split recorded!`); await refreshAll(); }
                  else setErr(d.message || d.code || "Food court checkout failed.");
                }}
              >
                Checkout Stall Token ({menuItems[0].name})
              </button>
            </div>
          )}
          <div className="pnc-grid-3">
            {stalls.map((s) => (
              <div key={s.stallId} className="pnc-kpi">
                <strong>{s.stallName}</strong>
                <div style={{ fontSize: 12, color: "var(--pnc-text-muted)" }}>{s.stallCode} &bull; Commission {(s.commissionBps / 100).toFixed(2)}%</div>
              </div>
            ))}
            {payouts.map((p, idx) => (
              <div key={idx} className="pnc-kpi">
                <strong>{p.stallName}</strong>
                <div className="pnc-mono" style={{ fontSize: 12.5 }}>Gross {formatRsFromMinor(p.totalGrossSalesMinor)} &bull; Net {formatRsFromMinor(p.totalNetVendorPayableMinor)}</div>
              </div>
            ))}
          </div>
        </section>
      )}

      {vertical === "catering" && (
        <section className="pnc-card">
          <h3 style={{ marginTop: 0 }}>Catering &amp; Banquet Events (BEO + Advance Milestones)</h3>
          <form onSubmit={handleCreateEvent} style={{ display: "grid", gridTemplateColumns: "1fr 140px 100px 120px auto", gap: 8, marginBottom: 14 }}>
            <input className="pnc-input pnc-input-sm" value={newEventName} onChange={(e) => setNewEventName(e.target.value)} placeholder="Event / Banquet Name" required />
            <input className="pnc-input pnc-input-sm" type="date" value={newEventDate} onChange={(e) => setNewEventDate(e.target.value)} required />
            <input className="pnc-input pnc-input-sm" type="number" value={newEventPax} onChange={(e) => setNewEventPax(e.target.value)} placeholder="Pax" required />
            <input className="pnc-input pnc-input-sm" type="number" value={newEventQuote} onChange={(e) => setNewEventQuote(e.target.value)} placeholder="Quote ₹" required />
            <button type="submit" className="pnc-btn pnc-btn-sm pnc-btn-primary">+ Create Event</button>
          </form>
          <div className="pnc-table-wrap">
            <table className="pnc-table">
              <thead><tr><th>Event</th><th>Date</th><th>Headcount</th><th>Quoted / Advance</th><th>Status</th><th>Action</th></tr></thead>
              <tbody>
                {cateringEvents.map((ev) => (
                  <tr key={ev.eventId}>
                    <td><strong>{ev.eventName}</strong></td>
                    <td>{new Date(ev.eventDateUtc).toLocaleDateString()}</td>
                    <td className="pnc-mono">{ev.headcount} pax</td>
                    <td className="pnc-mono">{formatRsFromMinor(ev.quotedTotalMinor)} / {formatRsFromMinor(ev.advanceCollectedMinor)}</td>
                    <td><span className="pnc-badge pnc-badge-gold">{ev.status}</span></td>
                    <td>
                      <div style={{ display: "flex", gap: 6, flexWrap: "wrap" }}>
                        <button type="button" className="pnc-btn pnc-btn-sm pnc-btn-emerald" onClick={() => void handleRecordMilestone(ev.eventId, 1_000_000)}>
                          +₹10k Adv
                        </button>
                        <button
                          type="button"
                          className="pnc-btn pnc-btn-sm"
                          onClick={async () => {
                            const r = await fetch(`/api/local-pos/catering/events/${ev.eventId}/demand-preview`, { headers });
                            if (r.ok) {
                              const dm = await r.json();
                              setCateringDemandText(`BEO Ingredient Forecast (${ev.eventName}): ${Array.isArray(dm) ? dm.length : 0} BOM stock item line(s).`);
                            }
                          }}
                        >
                          BOM Preview
                        </button>
                        {ev.status !== "COMPLETED" && (
                          <button
                            type="button"
                            className="pnc-btn pnc-btn-sm pnc-btn-primary"
                            onClick={async () => {
                              const bal = Math.max(0, ev.quotedTotalMinor - ev.advanceCollectedMinor);
                              const r = await fetch(`/api/local-pos/catering/events/${ev.eventId}/complete`, {
                                method: "POST",
                                headers,
                                body: JSON.stringify({
                                  balanceTenders: bal > 0 ? [{ tenderMode: "UPI", amountMinor: bal, gatewayRef: "BEO-FINAL", maskedLast4: null }] : [],
                                  taxRateBps: 500
                                })
                              });
                              if (r.ok) { setMsg(`Completed Catering Event ${ev.eventName} & Issued Final GST Invoice!`); await refreshAll(); }
                              else { const d = await r.json().catch(() => ({})); setErr(d.message || d.code || "Event complete failed."); }
                            }}
                          >
                            Complete Event
                          </button>
                        )}
                      </div>
                    </td>
                  </tr>
                ))}
                {cateringEvents.length === 0 && (
                  <tr><td colSpan={6} style={{ color: "var(--pnc-text-muted)" }}>No catering events scheduled yet. Create one above.</td></tr>
                )}
              </tbody>
            </table>
          </div>
          {cateringDemandText && <div className="pnc-toast" style={{ marginTop: 10 }}>{cateringDemandText}</div>}
        </section>
      )}

      {vertical === "gift-mess" && (
        <section className="pnc-card">
          <h3 style={{ marginTop: 0 }}>Gift Cards, 20-Meal Packs &amp; Daily Mess Check-In</h3>
          <div className="pnc-grid-2">
            <div>
              <div style={{ display: "flex", gap: 8, marginBottom: 10, flexWrap: "wrap" }}>
                <input className="pnc-input pnc-input-sm" value={gcCode} onChange={(e) => setGcCode(e.target.value)} placeholder="Gift Card Code" />
                <input className="pnc-input pnc-input-sm" style={{ width: 100 }} type="number" value={gcVal} onChange={(e) => setGcVal(e.target.value)} placeholder="₹" />
                <button
                  type="button"
                  className="pnc-btn pnc-btn-sm pnc-btn-primary"
                  onClick={async () => {
                    const r = await fetch("/api/local-pos/gift-cards", { method: "POST", headers, body: JSON.stringify({ cardCode: gcCode, initialValueMinor: Math.round(Number(gcVal || "500") * 100) }) });
                    if (r.ok) { setMsg(`Issued Gift Card ${gcCode}`); await refreshAll(); }
                    else setErr(await r.text());
                  }}
                >
                  Issue Gift Card
                </button>
              </div>
              <div style={{ display: "flex", gap: 8, marginBottom: 10, flexWrap: "wrap" }}>
                <input className="pnc-input pnc-input-sm" style={{ width: 110 }} type="number" value={gcRedeemAmt} onChange={(e) => setGcRedeemAmt(e.target.value)} placeholder="Redeem ₹" />
                <button
                  type="button"
                  className="pnc-btn pnc-btn-sm pnc-btn-emerald"
                  onClick={async () => {
                    const r = await fetch("/api/local-pos/gift-cards/redeem", { method: "POST", headers, body: JSON.stringify({ cardCode: gcCode, amountMinor: Math.round(Number(gcRedeemAmt || "100") * 100), invoiceId: null }) });
                    const d = await r.json().catch(() => ({}));
                    if (r.ok) { setMsg(`Redeemed ₹${gcRedeemAmt} from ${gcCode}! Remaining: ${formatRsFromMinor(d.remainingBalanceMinor ?? 0)}`); await refreshAll(); }
                    else setErr(d.message || d.code || "Gift card redeem failed.");
                  }}
                >
                  Redeem Card Balance
                </button>
              </div>
              <small style={{ color: "var(--pnc-text-muted)" }}>
                Active Gift Cards: {giftCards.length} &bull; Deferred Liability: {formatRsFromMinor(giftCardLiabilityMinor)}
              </small>
            </div>

            <div>
              <div style={{ display: "flex", gap: 8, marginBottom: 10, flexWrap: "wrap" }}>
                <input className="pnc-input pnc-input-sm" value={mpCode} onChange={(e) => setMpCode(e.target.value)} placeholder="Pack Prefix" />
                <button
                  type="button"
                  className="pnc-btn pnc-btn-sm pnc-btn-accent"
                  onClick={async () => {
                    const code = `${mpCode}-${Math.floor(Math.random() * 90 + 10)}`;
                    const r = await fetch("/api/local-pos/meal-packs", {
                      method: "POST",
                      headers,
                      body: JSON.stringify({ packCode: code, packName: "20-Meal Tiffin Pack", totalMeals: 20, purchasePriceMinor: 300000 })
                    });
                    if (r.ok) { setMpRedeemCode(code); setMessLookup(code); setMsg(`Issued 20-Meal Pack ${code}!`); await refreshAll(); }
                  }}
                >
                  Issue 20-Meal Pack
                </button>
              </div>
              <div style={{ display: "flex", gap: 8, marginBottom: 10, flexWrap: "wrap" }}>
                <input className="pnc-input pnc-input-sm" value={messLookup || mpRedeemCode} onChange={(e) => { setMessLookup(e.target.value); setMpRedeemCode(e.target.value); }} placeholder="Pack Code or Phone" />
                <button
                  type="button"
                  className="pnc-btn pnc-btn-sm pnc-btn-emerald"
                  onClick={async () => {
                    const val = (messLookup || mpRedeemCode).trim();
                    const r = await fetch("/api/local-pos/mess/check-in", {
                      method: "POST",
                      headers,
                      body: JSON.stringify({ qrPackCode: val.includes("+") ? null : val, customerPhone: val.includes("+") ? val : null })
                    });
                    const d = await r.json().catch(() => ({}));
                    if (r.ok) { setMsg(`Mess Check-In Approved! Remaining meals: ${d.remainingMealsAfter ?? "?"}`); await refreshAll(); }
                    else setErr(d.message || d.code || "Mess check-in failed.");
                  }}
                >
                  Check-In Meal
                </button>
                <button
                  type="button"
                  className="pnc-btn pnc-btn-sm"
                  onClick={async () => {
                    const val = (mpRedeemCode || messLookup).trim();
                    const r = await fetch("/api/local-pos/meal-packs/redeem", {
                      method: "POST",
                      headers,
                      body: JSON.stringify({ packCode: val, mealsToConsume: 1, invoiceId: null })
                    });
                    const d = await r.json().catch(() => ({}));
                    if (r.ok) { setMsg(`Redeemed 1 meal from ${val}! Left: ${d.remainingMeals ?? "?"}`); await refreshAll(); }
                    else setErr(d.message || d.code || "Redeem meal failed.");
                  }}
                >
                  Redeem 1 Meal
                </button>
              </div>
              <small style={{ color: "var(--pnc-text-muted)", display: "block", marginTop: 6 }}>Active Meal Packs: {mealPacks.length}</small>
            </div>
          </div>
        </section>
      )}
    </div>
  );
}
