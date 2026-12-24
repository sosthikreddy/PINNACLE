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

import { useEffect, useMemo, useState, type FormEvent } from "react";
import { formatRsFromMinor } from "./posHelpers";
import {
  buildPosAuthHeaders,
  formatMoneyMajor,
  type KotTicketSummary,
  type KhataCustomerAgingRow,
  type LocalLicenseStatus,
  type OutletMenuItem,
  type StoreProfileConfigSpec,
  type TerminalIntentCreatedResult
} from "./types";

interface Props {
  ownerPin: string;
  operatorToken?: string;
  license: LocalLicenseStatus | null;
  storeConfig: StoreProfileConfigSpec;
  menuItems: OutletMenuItem[];
  kotTickets: KotTicketSummary[];
  kotResetHour: number;
  activeIntent: TerminalIntentCreatedResult | null;
  initialTableCode?: string | null;
  onSaveKotResetHour: (hr: number) => Promise<void>;
  onTableOrderCheckout: (params: {
    tableLabel: string;
    channel: string;
    paymentProvider: string;
    discountBps: number;
    b2bGstin: string;
    b2bLegalName: string;
    tenderMode?: string;
    khataAccountId?: string | null;
    cart: Record<string, number>;
  }) => Promise<unknown>;
  onRefreshPaymentStatus: () => Promise<void>;
  onOfflineUtrSubmit: (utr: string, reason: string) => Promise<void>;
  onOpenTokenBoard: () => void;
  onRefreshAfterSale: () => Promise<void>;
  onFeedback: (statusMsg: string, errorMsg: string) => void;
}

interface RecentReceiptRow {
  invoiceId: string;
  invoiceNumber: string;
  orderNumber: string;
  channel: string;
  subtotalMinor: number;
  discountMinor: number;
  taxTotalMinor: number;
  grandTotalMinor: number;
  b2bGstin?: string | null;
  b2bLegalName?: string | null;
  issuedAtUtc: string;
  tenderSummary: string;
}

function computeLineTaxAndTotalMinor(item: OutletMenuItem, qty: number, discountBps: number): { subtotal: number; tax: number; gross: number } {
  const raw = Math.round(item.unitPriceMinor * qty);
  const disc = discountBps === 0 ? 0 : Math.round((raw * discountBps) / 10000);
  const net = raw - disc;
  const rateBps = item.taxRateBps || 500;
  const half = Math.floor(rateBps / 2);
  const rem = rateBps - half;
  return { subtotal: net, tax: Math.round((net * half) / 10000) + Math.round((net * rem) / 10000), gross: net + Math.round((net * half) / 10000) + Math.round((net * rem) / 10000) };
}

export function PosAdaptiveRegister({
  ownerPin,
  operatorToken,
  license,
  storeConfig,
  menuItems,
  kotTickets,
  kotResetHour,
  activeIntent,
  initialTableCode,
  onSaveKotResetHour,
  onTableOrderCheckout,
  onRefreshPaymentStatus,
  onOfflineUtrSubmit,
  onRefreshAfterSale,
  onFeedback
}: Props) {
  const [searchQuery, setSearchQuery] = useState("");
  const [categoryFilter, setCategoryFilter] = useState("ALL");
  const [dietaryFilter, setDietaryFilter] = useState<"ALL" | "VEG" | "NON_VEG">("ALL");
  const [cart, setCart] = useState<Record<string, number>>({});

  const [orderSource, setOrderSource] = useState<"DINE_IN" | "COUNTER" | "TAKEAWAY" | "SWIGGY_ZOMATO">("DINE_IN");
  const [tableLabel, setTableLabel] = useState(initialTableCode || "Table T-01");
  const [floorTables, setFloorTables] = useState<Array<{ tableCode: string; floorZone: string }>>([]);
  const [khataAccounts, setKhataAccounts] = useState<KhataCustomerAgingRow[]>([]);
  const [selectedKhataId, setSelectedKhataId] = useState("");

  const [discountBps, setDiscountBps] = useState(0);
  const [showB2b, setShowB2b] = useState(false);
  const [b2bGstin, setB2bGstin] = useState("");
  const [b2bLegalName, setB2bLegalName] = useState("");
  const [tenderMode, setTenderMode] = useState<"CASH" | "MANUAL_DYNAMIC_UPI" | "CARD" | "SPLIT_50_50" | "KHATA">("CASH");
  const [offlineUtr, setOfflineUtr] = useState("");
  const [busy, setBusy] = useState(false);

  // Quick Add Dish Modal
  const [showAddDish, setShowAddDish] = useState(false);
  const [dishSku, setDishSku] = useState("");
  const [dishName, setDishName] = useState("");
  const [dishCategory, setDishCategory] = useState("Starters");
  const [dishPriceRupees, setDishPriceRupees] = useState("295");
  const [dishDietary, setDishDietary] = useState("VEG");
  const [dishStation, setDishStation] = useState("Main Kitchen");

  // Printable Receipt / Recent Bills Modal
  const [showReceiptsModal, setShowReceiptsModal] = useState(false);
  const [recentInvoices, setRecentInvoices] = useState<RecentReceiptRow[]>([]);
  const [activeReceipt, setActiveReceipt] = useState<RecentReceiptRow | null>(null);
  const [refundReason, setRefundReason] = useState("");
  const [refundBusy, setRefundBusy] = useState(false);

  const isRevoked = license?.licenseStatus === "REVOKED";
  const headers = buildPosAuthHeaders(ownerPin, operatorToken);

  useEffect(() => {
    if (initialTableCode) {
      setOrderSource("DINE_IN");
      setTableLabel(initialTableCode);
    }
  }, [initialTableCode]);

  useEffect(() => {
    async function loadHelpers() {
      try {
        const [flR, khR] = await Promise.all([
          fetch("/api/local-pos/floor/tables", { headers }),
          fetch("/api/local-pos/khata/aging", { headers })
        ]);
        if (flR.ok) {
          const d = await flR.json();
          setFloorTables(d.tables ?? []);
        }
        if (khR.ok) {
          const kj = await khR.json();
          const accs = (kj.accounts ?? []) as KhataCustomerAgingRow[];
          setKhataAccounts(accs);
          if (accs.length > 0 && !selectedKhataId) setSelectedKhataId(accs[0].khataAccountId);
        }
      } catch {
        // Non-blocking fallback
      }
    }
    if (ownerPin || operatorToken) void loadHelpers();
  }, [ownerPin, operatorToken]);

  const categories = useMemo(
    () => ["ALL", ...Array.from(new Set(menuItems.map((m) => m.category || "Mains")))],
    [menuItems]
  );

  const visibleItems = useMemo(() => {
    const q = searchQuery.trim().toLowerCase();
    return menuItems.filter((m) => {
      if (categoryFilter !== "ALL" && (m.category || "Mains") !== categoryFilter) return false;
      if (dietaryFilter !== "ALL" && (m.dietaryTag || "VEG").toUpperCase() !== dietaryFilter) return false;
      if (q && !m.name.toLowerCase().includes(q) && !m.sku.toLowerCase().includes(q)) return false;
      return true;
    });
  }, [menuItems, categoryFilter, dietaryFilter, searchQuery]);

  const cartSummary = useMemo(() => {
    let subtotal = 0;
    let tax = 0;
    const rows: Array<{ item: OutletMenuItem; qty: number; lineTotal: number }> = [];
    for (const item of menuItems) {
      const q = cart[item.itemId] ?? 0;
      if (q <= 0) continue;
      const calc = computeLineTaxAndTotalMinor(item, q, discountBps);
      subtotal += calc.subtotal;
      tax += calc.tax;
      rows.push({ item, qty: q, lineTotal: calc.gross });
    }
    return { rows, subtotal, cgst: Math.floor(tax / 2), sgst: tax - Math.floor(tax / 2), tax, grand: subtotal + tax };
  }, [cart, menuItems, discountBps]);

  function adjustQty(itemId: string, delta: number) {
    setCart((prev) => {
      const next = (prev[itemId] ?? 0) + delta;
      if (next <= 0) {
        const c = { ...prev };
        delete c[itemId];
        return c;
      }
      return { ...prev, [itemId]: next };
    });
  }

  async function handleSeedStarter() {
    setBusy(true);
    onFeedback("", "");
    try {
      const r = await fetch("/api/outlet/menu/seed-starter", { method: "POST", headers });
      const d = await r.json().catch(() => ({}));
      if (!r.ok) throw new Error(d.message || d.code || "Starter seeding failed.");
      await onRefreshAfterSale();
      onFeedback(`Starter Restaurant Menu (${d.totalMenuItems} items), Floor Tables & Shift Ready!`, "");
    } catch (ex) {
      onFeedback("", ex instanceof Error ? ex.message : String(ex));
    } finally {
      setBusy(false);
    }
  }

  async function handleQuickAddDish(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    onFeedback("", "");
    try {
      const r = await fetch("/api/outlet/menu/items", {
        method: "POST",
        headers,
        body: JSON.stringify({
          sku: dishSku.trim(),
          name: dishName.trim(),
          category: dishCategory.trim() || "Mains",
          unitPriceMinor: Math.round(Number(dishPriceRupees || "0") * 100),
          taxRateBps: 500,
          hsnSacCode: "996331",
          dietaryTag: dishDietary,
          kitchenStation: dishStation,
          is86Available: true
        })
      });
      const d = await r.json().catch(() => ({}));
      if (!r.ok) throw new Error(d.message || d.code || "Could not add dish.");
      setDishSku("");
      setDishName("");
      setShowAddDish(false);
      await onRefreshAfterSale();
      onFeedback(`Added "${d.item?.name}" to counter register!`, "");
    } catch (ex) {
      onFeedback("", ex instanceof Error ? ex.message : String(ex));
    } finally {
      setBusy(false);
    }
  }

  async function openRecentBills() {
    setShowReceiptsModal(true);
    try {
      const r = await fetch("/api/local-pos/orders/recent", { headers });
      if (r.ok) {
        const list = (await r.json()) as RecentReceiptRow[];
        setRecentInvoices(list);
        if (list.length > 0 && !activeReceipt) setActiveReceipt(list[0]);
      }
    } catch {
      // ignore
    }
  }

  async function handleIssueCreditNote(inv: RecentReceiptRow) {
    const rsn = refundReason.trim() || "Customer order return / adjustment";
    setRefundBusy(true);
    try {
      const r = await fetch("/api/local-pos/orders/credit-note", {
        method: "POST",
        headers,
        body: JSON.stringify({
          originalInvoiceId: inv.invoiceId,
          refundAmountMinor: inv.grandTotalMinor,
          refundTenderMode: "CASH",
          reason: rsn
        })
      });
      const d = await r.json().catch(() => ({}));
      if (!r.ok) {
        onFeedback("", d.message || d.code || "Could not issue Credit Note.");
        return;
      }
      onFeedback(`Issued Audited Credit Note ${d.creditNoteNumber} (${formatRsFromMinor(d.refundAmountMinor ?? inv.grandTotalMinor)})!`, "");
      setRefundReason("");
      await onRefreshAfterSale();
    } finally {
      setRefundBusy(false);
    }
  }

  async function handlePayFirstInstantCheckout() {
    if (cartSummary.rows.length === 0) return;
    setBusy(true);
    onFeedback("", "");
    try {
      const tMode = tenderMode === "MANUAL_DYNAMIC_UPI" ? "UPI" : tenderMode;
      const lines = cartSummary.rows.map(({ item, qty }) => ({
        itemId: item.itemId,
        itemName: item.name,
        quantityOrWeight: qty,
        unitPriceMinor: item.unitPriceMinor,
        taxRateBps: item.taxRateBps || 500,
        hsnSacCode: item.hsnSacCode || "996331",
        kitchenStation: item.kitchenStation || "Main Kitchen",
        isTaxInclusive: false
      }));
      const tenders = tenderMode === "SPLIT_50_50"
        ? [
            { tenderMode: "CASH", amountMinor: Math.floor(cartSummary.grand / 2), gatewayRef: "QSR-SPLIT-C", maskedLast4: null },
            { tenderMode: "UPI", amountMinor: cartSummary.grand - Math.floor(cartSummary.grand / 2), gatewayRef: "QSR-SPLIT-U", maskedLast4: null }
          ]
        : [{ tenderMode: tMode, amountMinor: cartSummary.grand, gatewayRef: `QSR-${tMode}`, maskedLast4: null }];
      const r = await fetch("/api/local-pos/orders/pay-first-checkout", {
        method: "POST",
        headers,
        body: JSON.stringify({
          channel: orderSource === "DINE_IN" ? "COUNTER_QSR" : (orderSource === "SWIGGY_ZOMATO" ? "AGGREGATOR" : orderSource),
          orderDiscountBps: discountBps,
          tableOrLabel: orderSource === "COUNTER" ? "Counter QSR" : (orderSource === "DINE_IN" ? tableLabel : orderSource),
          lines,
          tenders
        })
      });
      const d = await r.json().catch(() => ({}));
      if (!r.ok) throw new Error(d.message || d.code || "Pay-first checkout failed.");
      setCart({});
      onFeedback(`Instant QSR Token #${d.tokenDisplayNumber ?? d.tokenNumber ?? d.token?.tokenDisplayNumber ?? "?"} & Invoice ${d.invoice?.invoiceNumber ?? ""} Issued!`, "");
      await onRefreshAfterSale();
    } catch (ex) {
      onFeedback("", ex instanceof Error ? ex.message : String(ex));
    } finally {
      setBusy(false);
    }
  }

  async function handleSettleCheckout() {
    if (cartSummary.rows.length === 0) {
      onFeedback("", "Select at least 1 dish from the menu grid to settle.");
      return;
    }
    if (tenderMode === "KHATA" && !selectedKhataId) {
      onFeedback("", "Select or create a Khata credit account first in Day-End & Khata.");
      return;
    }

    setBusy(true);
    try {
      const result = await onTableOrderCheckout({
        tableLabel: orderSource === "DINE_IN" ? tableLabel : orderSource,
        channel: orderSource === "SWIGGY_ZOMATO" ? "AGGREGATOR" : orderSource,
        paymentProvider: tenderMode === "SPLIT_50_50" ? "CASH" : tenderMode,
        tenderMode,
        khataAccountId: tenderMode === "KHATA" ? selectedKhataId : null,
        discountBps,
        b2bGstin: showB2b ? b2bGstin : "",
        b2bLegalName: showB2b ? b2bLegalName : "",
        cart
      }) as { invoice?: { invoiceId?: string; invoiceNumber?: string; grandTotalMinor?: number; subtotalMinor?: number; taxTotalMinor?: number }; orderNumber?: string } | undefined;

      setCart({});
      if (result?.invoice?.invoiceNumber) {
        setActiveReceipt({
          invoiceId: result.invoice.invoiceId ?? "",
          invoiceNumber: result.invoice.invoiceNumber,
          orderNumber: result.orderNumber ?? "",
          channel: orderSource,
          subtotalMinor: result.invoice.subtotalMinor ?? cartSummary.subtotal,
          discountMinor: 0,
          taxTotalMinor: result.invoice.taxTotalMinor ?? cartSummary.tax,
          grandTotalMinor: result.invoice.grandTotalMinor ?? cartSummary.grand,
          b2bGstin: showB2b ? b2bGstin : null,
          b2bLegalName: showB2b ? b2bLegalName : null,
          issuedAtUtc: new Date().toISOString(),
          tenderSummary: tenderMode
        });
        setShowReceiptsModal(true);
      }
    } finally {
      setBusy(false);
    }
  }

  return (
    <div style={{ display: "grid", gap: 16 }}>
      {/* Action Header Bar */}
      <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", flexWrap: "wrap", gap: 10 }}>
        <div style={{ display: "flex", gap: 8, flex: 1, minWidth: 260 }}>
          <input
            className="pnc-input"
            placeholder="Search dish, SKU, or kitchen station..."
            value={searchQuery}
            onChange={(e) => setSearchQuery(e.target.value)}
          />
        </div>
        <div style={{ display: "flex", gap: 8, flexWrap: "wrap" }}>
          <button type="button" className="pnc-btn" onClick={() => void handleSeedStarter()} disabled={busy || isRevoked}>
            Seed Starter Dishes &amp; Pack
          </button>
          <button type="button" className="pnc-btn pnc-btn-primary" onClick={() => setShowAddDish(true)} disabled={isRevoked}>
            + Add Dish
          </button>
          <button type="button" className="pnc-btn pnc-btn-accent" onClick={() => void openRecentBills()}>
            Recent Bills / Print
          </button>
        </div>
      </div>

      {/* Category + Dietary Pills */}
      <div style={{ display: "flex", justifyContent: "space-between", flexWrap: "wrap", gap: 10 }}>
        <div className="pnc-tabs">
          {categories.map((cat) => (
            <button key={cat} type="button" className={`pnc-tab ${categoryFilter === cat ? "is-active" : ""}`} onClick={() => setCategoryFilter(cat)}>
              {cat}
            </button>
          ))}
        </div>
        <div className="pnc-tabs">
          {(["ALL", "VEG", "NON_VEG"] as const).map((d) => (
            <button key={d} type="button" className={`pnc-tab ${dietaryFilter === d ? "is-active" : ""}`} onClick={() => setDietaryFilter(d)}>
              {d === "ALL" ? "ALL" : d === "VEG" ? "VEG" : "NON-VEG"}
            </button>
          ))}
        </div>
      </div>

      {/* 8 / 4 Split Workspace */}
      <div className="pnc-counter-split">
        <div style={{ display: "grid", gap: 16 }}>
          <div className="pnc-menu-grid">
            {visibleItems.map((item) => {
              const qty = cart[item.itemId] ?? 0;
              const isVeg = (item.dietaryTag || "VEG").toUpperCase() === "VEG";
              return (
                <article key={item.itemId} className={`pnc-sku-card ${qty > 0 ? "is-selected" : ""}`}>
                  <div>
                    <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", gap: 6, marginBottom: 8 }}>
                      <div style={{ display: "flex", alignItems: "center", gap: 6 }}>
                        <span className={`pnc-veg-dot ${isVeg ? "" : "is-nonveg"}`} />
                        <span className="pnc-badge" style={{ fontSize: 10.5 }}>{item.kitchenStation || "Main Kitchen"}</span>
                      </div>
                      <span className="pnc-mono" style={{ fontSize: 11, color: "var(--pnc-text-muted)" }}>{item.sku}</span>
                    </div>
                    <div style={{ fontWeight: 700, fontSize: 15, lineHeight: 1.3 }}>{item.name}</div>
                  </div>

                  <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", gap: 8, marginTop: 6 }}>
                    <div>
                      <div className="pnc-mono" style={{ fontWeight: 700, fontSize: 15 }}>{formatRsFromMinor(item.unitPriceMinor)}</div>
                      <div style={{ fontSize: 11, color: item.is86Available ? "var(--pnc-emerald)" : "var(--pnc-danger)", fontWeight: 600 }}>
                        {item.is86Available ? `${(item.taxRateBps / 100).toFixed(0)}% GST` : "OUT (86)"}
                      </div>
                    </div>

                    {qty === 0 ? (
                      <button type="button" className="pnc-btn pnc-btn-sm" disabled={!item.is86Available || isRevoked} onClick={() => adjustQty(item.itemId, 1)}>
                        + Add
                      </button>
                    ) : (
                      <div style={{ display: "flex", alignItems: "center", gap: 4, background: "var(--pnc-primary)", color: "var(--pnc-on-primary)", borderRadius: 9, padding: "2px 6px" }}>
                        <button type="button" style={{ background: "transparent", border: "none", color: "inherit", width: 28, height: 34, cursor: "pointer", fontWeight: 700 }} onClick={() => adjustQty(item.itemId, -1)}>-</button>
                        <strong className="pnc-mono" style={{ minWidth: 18, textAlign: "center" }}>{qty}</strong>
                        <button type="button" style={{ background: "transparent", border: "none", color: "inherit", width: 28, height: 34, cursor: "pointer", fontWeight: 700 }} onClick={() => adjustQty(item.itemId, 1)}>+</button>
                      </div>
                    )}
                  </div>
                </article>
              );
            })}
            {visibleItems.length === 0 && (
              <div className="pnc-card" style={{ gridColumn: "1/-1", textAlign: "center" }}>
                <p style={{ margin: "0 0 10px 0", color: "var(--pnc-text-muted)" }}>No dishes match this filter.</p>
                <button type="button" className="pnc-btn pnc-btn-sm pnc-btn-primary" onClick={() => void handleSeedStarter()}>Load Starter Restaurant Menu</button>
              </div>
            )}
          </div>

          {/* Live KOT Queue + Rollover Footer */}
          <section className="pnc-card">
            <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", flexWrap: "wrap", gap: 10 }}>
              <div>
                <strong>Active Kitchen Tickets ({kotTickets.length})</strong>
                <div style={{ fontSize: 12, color: "var(--pnc-text-muted)" }}>
                  KOT Rollover Hour: {String(kotResetHour).padStart(2, "0")}:00 AM IST &bull; Store Profile: {storeConfig.businessProfile}
                </div>
              </div>
              <div style={{ display: "flex", gap: 6, alignItems: "center" }}>
                <select className="pnc-select pnc-select-sm" style={{ width: 120 }} value={kotResetHour} onChange={(e) => void onSaveKotResetHour(Number(e.target.value))}>
                  {[0, 3, 4, 5, 6].map((h) => <option key={h} value={h}>{String(h).padStart(2, "0")}:00 Reset</option>)}
                </select>
              </div>
            </div>
            {kotTickets.length > 0 && (
              <div style={{ display: "flex", gap: 8, flexWrap: "wrap", marginTop: 10 }}>
                {kotTickets.slice(0, 8).map((k) => (
                  <span key={k.kotId} className="pnc-badge pnc-badge-gold">
                    {k.kotDisplayNumber || `KOT-${k.kotNumber}`} &bull; {k.stationId} ({k.status})
                  </span>
                ))}
              </div>
            )}
          </section>
        </div>

        {/* Right Sticky Order Ticket */}
        <aside className="pnc-ticket-rail">
          <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", marginBottom: 10 }}>
            <div>
              <h3 style={{ margin: 0, fontSize: 18 }}>Current Order Ticket</h3>
              <small style={{ color: "var(--pnc-text-muted)" }}>{orderSource === "DINE_IN" ? tableLabel : orderSource} &bull; {cartSummary.rows.length} items</small>
            </div>
            {cartSummary.rows.length > 0 && (
              <button type="button" className="pnc-btn pnc-btn-sm" onClick={() => setCart({})}>Clear</button>
            )}
          </div>

          <div className="pnc-tabs" style={{ marginBottom: 10 }}>
            {([
              ["DINE_IN", "Table"],
              ["COUNTER", "Counter"],
              ["TAKEAWAY", "Takeaway"],
              ["SWIGGY_ZOMATO", "Aggregator"]
            ] as const).map(([key, lbl]) => (
              <button key={key} type="button" className={`pnc-tab ${orderSource === key ? "is-active" : ""}`} style={{ flex: 1, minHeight: 34, padding: "5px 8px", fontSize: 12 }} onClick={() => setOrderSource(key)}>
                {lbl}
              </button>
            ))}
          </div>

          {orderSource === "DINE_IN" && (
            <select className="pnc-select pnc-select-sm" style={{ marginBottom: 10 }} value={tableLabel} onChange={(e) => setTableLabel(e.target.value)}>
              {(floorTables.length > 0
                ? floorTables.map((t) => `Table ${t.tableCode}`)
                : ["Table T-01", "Table T-02", "Table T-03", "Table T-04", "Patio-01"]
              ).map((lbl) => (
                <option key={lbl} value={lbl}>{lbl}</option>
              ))}
            </select>
          )}

          {/* Ticket Line Items */}
          <div style={{ minHeight: 110, maxHeight: 260, overflowY: "auto", borderTop: "1px solid var(--pnc-border)", borderBottom: "1px solid var(--pnc-border)", padding: "8px 0", marginBottom: 10 }}>
            {cartSummary.rows.length === 0 ? (
              <p style={{ margin: "24px 0", textAlign: "center", fontSize: 13, color: "var(--pnc-text-muted)" }}>
                Tap dishes on the left grid to add to bill.
              </p>
            ) : (
              cartSummary.rows.map(({ item, qty, lineTotal }) => (
                <div key={item.itemId} style={{ display: "flex", justifyContent: "space-between", alignItems: "center", padding: "6px 0", gap: 8 }}>
                  <div style={{ minWidth: 0, flex: 1 }}>
                    <div style={{ fontWeight: 600, fontSize: 13 }}>{item.name}</div>
                    <div className="pnc-mono" style={{ fontSize: 11.5, color: "var(--pnc-text-muted)" }}>₹{formatMoneyMajor(item.unitPriceMinor)} each</div>
                  </div>
                  <div style={{ display: "flex", alignItems: "center", gap: 5 }}>
                    <button type="button" className="pnc-btn pnc-btn-sm" style={{ minHeight: 28, padding: "2px 8px" }} onClick={() => adjustQty(item.itemId, -1)}>-</button>
                    <span className="pnc-mono" style={{ fontSize: 13, minWidth: 16, textAlign: "center" }}>{qty}</span>
                    <button type="button" className="pnc-btn pnc-btn-sm" style={{ minHeight: 28, padding: "2px 8px" }} onClick={() => adjustQty(item.itemId, 1)}>+</button>
                  </div>
                  <div className="pnc-mono" style={{ fontWeight: 700, fontSize: 13, minWidth: 72, textAlign: "right" }}>
                    {formatRsFromMinor(lineTotal)}
                  </div>
                </div>
              ))
            )}
          </div>

          {/* Discounts & B2B */}
          <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", gap: 6, marginBottom: 10, flexWrap: "wrap" }}>
            <div style={{ display: "flex", gap: 4 }}>
              {[0, 500, 1000, 2500].map((bps) => (
                <button key={bps} type="button" className={`pnc-tab ${discountBps === bps ? "is-active" : ""}`} style={{ minHeight: 30, padding: "3px 8px", fontSize: 11.5 }} onClick={() => setDiscountBps(bps)}>
                  {bps / 100}%
                </button>
              ))}
            </div>
            <label style={{ fontSize: 12, display: "inline-flex", alignItems: "center", gap: 5 }}>
              <input type="checkbox" checked={showB2b} onChange={(e) => setShowB2b(e.target.checked)} />
              B2B GSTIN
            </label>
          </div>

          {showB2b && (
            <div style={{ display: "grid", gap: 6, marginBottom: 10 }}>
              <input className="pnc-input pnc-input-sm" placeholder="Customer GSTIN (15 chars)" value={b2bGstin} onChange={(e) => setB2bGstin(e.target.value)} />
              <input className="pnc-input pnc-input-sm" placeholder="Company Legal Name" value={b2bLegalName} onChange={(e) => setB2bLegalName(e.target.value)} />
            </div>
          )}

          {/* Totals Box */}
          <div style={{ background: "var(--pnc-surface-low)", padding: 12, borderRadius: 10, marginBottom: 12, fontSize: 13 }}>
            <div style={{ display: "flex", justifyContent: "space-between" }}><span>Subtotal</span><span className="pnc-mono">{formatRsFromMinor(cartSummary.subtotal)}</span></div>
            <div style={{ display: "flex", justifyContent: "space-between", color: "var(--pnc-text-muted)" }}><span>CGST (2.5%)</span><span className="pnc-mono">{formatRsFromMinor(cartSummary.cgst)}</span></div>
            <div style={{ display: "flex", justifyContent: "space-between", color: "var(--pnc-text-muted)" }}><span>SGST (2.5%)</span><span className="pnc-mono">{formatRsFromMinor(cartSummary.sgst)}</span></div>
            <div style={{ display: "flex", justifyContent: "space-between", fontWeight: 800, fontSize: 18, marginTop: 6, paddingTop: 6, borderTop: "1px solid var(--pnc-border)" }}>
              <span>Grand Total</span>
              <span className="pnc-mono">{formatRsFromMinor(cartSummary.grand)}</span>
            </div>
          </div>

          {/* Tenders */}
          <div style={{ display: "grid", gridTemplateColumns: "1fr 1fr", gap: 6, marginBottom: 10 }}>
            {([
              ["CASH", "CASH"],
              ["MANUAL_DYNAMIC_UPI", "Dynamic UPI QR"],
              ["CARD", "Card / EDC"],
              ["SPLIT_50_50", "50/50 Split"],
              ["KHATA", "Khata Credit"]
            ] as const).map(([key, label]) => (
              <button key={key} type="button" className={`pnc-tab ${tenderMode === key ? "is-active" : ""}`} style={{ minHeight: 36, fontSize: 12, gridColumn: key === "KHATA" ? "1/-1" : undefined }} onClick={() => setTenderMode(key)}>
                {label}
              </button>
            ))}
          </div>

          {tenderMode === "KHATA" && (
            <select className="pnc-select pnc-select-sm" style={{ marginBottom: 10 }} value={selectedKhataId} onChange={(e) => setSelectedKhataId(e.target.value)}>
              {khataAccounts.length === 0 ? <option value="">No Khata Accounts (Add in Day-End Tab)</option> : khataAccounts.map((a) => (
                <option key={a.khataAccountId} value={a.khataAccountId}>{a.maskedName} (Bal: {formatRsFromMinor(a.currentBalanceMinor)})</option>
              ))}
            </select>
          )}

          <button
            type="button"
            className="pnc-btn pnc-btn-accent"
            style={{ width: "100%", minHeight: 48, fontSize: 15 }}
            disabled={busy || isRevoked || cartSummary.rows.length === 0}
            onClick={() => void handleSettleCheckout()}
          >
            {busy ? "Settling..." : `Settle & Fire KOT (${formatRsFromMinor(cartSummary.grand)})`}
          </button>

          <button
            type="button"
            className="pnc-btn pnc-btn-sm pnc-btn-emerald"
            style={{ width: "100%", marginTop: 6 }}
            disabled={busy || isRevoked || cartSummary.rows.length === 0 || tenderMode === "KHATA"}
            onClick={() => void handlePayFirstInstantCheckout()}
          >
            Pay-First Instant Token (QSR Atomic)
          </button>

          {activeIntent && (
            <div style={{ marginTop: 12, padding: 10, borderRadius: 10, background: "var(--pnc-surface-low)", fontSize: 12 }}>
              <div style={{ display: "flex", justifyContent: "space-between" }}>
                <strong>{activeIntent.providerId}</strong>
                <span className="pnc-badge pnc-badge-gold">{activeIntent.status}</span>
              </div>
              {activeIntent.dynamicQrPayload && <code style={{ display: "block", marginTop: 4, wordBreak: "break-all" }}>{activeIntent.dynamicQrPayload}</code>}
              <div style={{ display: "flex", gap: 6, marginTop: 8 }}>
                <button type="button" className="pnc-btn pnc-btn-sm" onClick={() => void onRefreshPaymentStatus()}>Check Gateway</button>
                <input className="pnc-input pnc-input-sm" placeholder="UTR Ref" value={offlineUtr} onChange={(e) => setOfflineUtr(e.target.value)} />
                <button type="button" className="pnc-btn pnc-btn-sm" onClick={() => void onOfflineUtrSubmit(offlineUtr, "Offline UTR verification")}>Record</button>
              </div>
            </div>
          )}
        </aside>
      </div>

      {/* Add Dish Modal */}
      {showAddDish && (
        <div className="pnc-modal-backdrop" onClick={() => setShowAddDish(false)}>
          <div className="pnc-modal" onClick={(e) => e.stopPropagation()}>
            <h3 style={{ marginTop: 0 }}>Add Dish to Restaurant Menu</h3>
            <form onSubmit={handleQuickAddDish} style={{ display: "grid", gap: 10 }}>
              <div className="pnc-grid-2">
                <div>
                  <label className="pnc-label">SKU Code</label>
                  <input className="pnc-input" placeholder="e.g. STR-105" value={dishSku} onChange={(e) => setDishSku(e.target.value)} required />
                </div>
                <div>
                  <label className="pnc-label">Price (₹ INR)</label>
                  <input className="pnc-input" type="number" step="0.01" value={dishPriceRupees} onChange={(e) => setDishPriceRupees(e.target.value)} required />
                </div>
              </div>
              <div>
                <label className="pnc-label">Dish Name</label>
                <input className="pnc-input" placeholder="e.g. Malai Broccoli Kebab" value={dishName} onChange={(e) => setDishName(e.target.value)} required />
              </div>
              <div className="pnc-grid-3">
                <div>
                  <label className="pnc-label">Category</label>
                  <input className="pnc-input" value={dishCategory} onChange={(e) => setDishCategory(e.target.value)} />
                </div>
                <div>
                  <label className="pnc-label">Dietary</label>
                  <select className="pnc-select" value={dishDietary} onChange={(e) => setDishDietary(e.target.value)}>
                    <option value="VEG">VEG</option>
                    <option value="NON_VEG">NON_VEG</option>
                    <option value="EGG">EGG</option>
                  </select>
                </div>
                <div>
                  <label className="pnc-label">Kitchen Station</label>
                  <input className="pnc-input" value={dishStation} onChange={(e) => setDishStation(e.target.value)} />
                </div>
              </div>
              <div style={{ display: "flex", justifyContent: "flex-end", gap: 8, marginTop: 8 }}>
                <button type="button" className="pnc-btn" onClick={() => setShowAddDish(false)}>Cancel</button>
                <button type="submit" className="pnc-btn pnc-btn-emerald" disabled={busy}>Save Dish</button>
              </div>
            </form>
          </div>
        </div>
      )}

      {/* Printable Invoice & Recent Bills Modal */}
      {showReceiptsModal && (
        <div className="pnc-modal-backdrop" onClick={() => setShowReceiptsModal(false)}>
          <div className="pnc-modal" onClick={(e) => e.stopPropagation()}>
            <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", marginBottom: 12 }} className="pnc-no-print">
              <h3 style={{ margin: 0 }}>Tax Invoice &amp; Recent Settled Bills</h3>
              <div style={{ display: "flex", gap: 8 }}>
                <button type="button" className="pnc-btn pnc-btn-sm pnc-btn-primary" onClick={() => window.print()}>Print 80mm / A4 Receipt</button>
                <button type="button" className="pnc-btn pnc-btn-sm" onClick={() => setShowReceiptsModal(false)}>Close</button>
              </div>
            </div>

            {activeReceipt && (
              <div style={{ padding: 16, borderRadius: 12, border: "1px dashed var(--pnc-border-strong)", background: "#ffffff", color: "#0f172a", marginBottom: 14 }}>
                <div style={{ textAlign: "center", borderBottom: "1px dashed #cbd5e1", paddingBottom: 8, marginBottom: 8 }}>
                  <strong>{license?.outletName ?? "PINNACLE Restaurant"}</strong>
                  <div style={{ fontSize: 12 }}>GST TAX INVOICE &bull; {activeReceipt.invoiceNumber}</div>
                  <div style={{ fontSize: 11 }}>{new Date(activeReceipt.issuedAtUtc).toLocaleString()} &bull; {activeReceipt.channel}</div>
                </div>
                {activeReceipt.b2bGstin && (
                  <div style={{ fontSize: 11.5, marginBottom: 6 }}>B2B: {activeReceipt.b2bLegalName} ({activeReceipt.b2bGstin})</div>
                )}
                <div style={{ display: "flex", justifyContent: "space-between", fontSize: 13 }}><span>Taxable Subtotal</span><span className="pnc-mono">{formatRsFromMinor(activeReceipt.subtotalMinor)}</span></div>
                <div style={{ display: "flex", justifyContent: "space-between", fontSize: 13 }}><span>GST (CGST+SGST)</span><span className="pnc-mono">{formatRsFromMinor(activeReceipt.taxTotalMinor)}</span></div>
                <div style={{ display: "flex", justifyContent: "space-between", fontWeight: 800, fontSize: 17, marginTop: 6, paddingTop: 6, borderTop: "1px solid #cbd5e1" }}>
                  <span>TOTAL PAID ({activeReceipt.tenderSummary})</span>
                  <span className="pnc-mono">{formatRsFromMinor(activeReceipt.grandTotalMinor)}</span>
                </div>
                <div className="pnc-no-print" style={{ display: "flex", gap: 6, marginTop: 10 }}>
                  <input className="pnc-input pnc-input-sm" placeholder="Refund / Credit Note reason..." value={refundReason} onChange={(e) => setRefundReason(e.target.value)} />
                  <button type="button" className="pnc-btn pnc-btn-sm pnc-btn-danger" disabled={refundBusy} onClick={() => void handleIssueCreditNote(activeReceipt)}>
                    Issue Credit Note (CN)
                  </button>
                </div>
              </div>
            )}

            {recentInvoices.length > 0 && (
              <div className="pnc-table-wrap pnc-no-print">
                <table className="pnc-table">
                  <thead><tr><th>Invoice</th><th>Channel</th><th>Total</th><th>Tender</th><th>Action</th></tr></thead>
                  <tbody>
                    {recentInvoices.map((inv) => (
                      <tr key={inv.invoiceId}>
                        <td className="pnc-mono"><strong>{inv.invoiceNumber}</strong></td>
                        <td>{inv.channel}</td>
                        <td className="pnc-mono">{formatRsFromMinor(inv.grandTotalMinor)}</td>
                        <td>{inv.tenderSummary}</td>
                        <td>
                          <button type="button" className="pnc-btn pnc-btn-sm" onClick={() => setActiveReceipt(inv)}>View / Print</button>
                        </td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
          </div>
        </div>
      )}
    </div>
  );
}
