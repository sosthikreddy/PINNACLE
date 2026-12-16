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

import { useEffect, useMemo, useRef, useState, type FormEvent } from "react";
import {
  buildPosAuthHeaders,
  formatMoneyMajor,
  type KotTicketSummary,
  type LocalLicenseStatus,
  type OutletMenuItem,
  type PayFirstCheckoutResult,
  type StoreProfileConfigSpec,
  type StoreUiLayout,
  type TerminalIntentCreatedResult,
  type TokenQueueItem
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
  onSaveKotResetHour: (hr: number) => Promise<void>;
  onTableOrderCheckout: (params: {
    tableLabel: string;
    channel: string;
    paymentProvider: string;
    discountBps: number;
    b2bGstin: string;
    b2bLegalName: string;
    cart: Record<string, number>;
  }) => Promise<void>;
  onSimulateWebhookCapture: () => Promise<void>;
  onOfflineUtrSubmit: (utr: string, reason: string) => Promise<void>;
  onOpenTokenBoard: () => void;
  onRefreshAfterSale: () => Promise<void>;
  onFeedback: (statusMsg: string, errorMsg: string) => void;
}

const EXPRESS_TILE_ACCENTS = [
  "rgba(217, 119, 6, 0.14)",
  "rgba(5, 150, 105, 0.14)",
  "rgba(59, 130, 246, 0.14)",
  "rgba(168, 85, 247, 0.14)",
  "rgba(236, 72, 153, 0.14)"
];

function computeLineTaxAndTotalMinor(item: OutletMenuItem, qty: number, discountBps: number): { subtotal: number; tax: number; gross: number } {
  const raw = Math.round(item.unitPriceMinor * qty);
  const disc = discountBps === 0 ? 0 : Math.round((raw * discountBps) / 10000);
  const net = raw - disc;
  const rateBps = item.taxRateBps || 500;
  const half = Math.floor(rateBps / 2);
  const rem = rateBps - half;
  const t1 = Math.round((net * half) / 10000);
  const t2 = Math.round((net * rem) / 10000);
  return { subtotal: net, tax: t1 + t2, gross: net + t1 + t2 };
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
  onSaveKotResetHour,
  onTableOrderCheckout,
  onSimulateWebhookCapture,
  onOfflineUtrSubmit,
  onOpenTokenBoard,
  onRefreshAfterSale,
  onFeedback
}: Props) {
  const [cart, setCart] = useState<Record<string, number>>({});
  const [categoryFilter, setCategoryFilter] = useState<string>("ALL");
  const [tableLabel, setTableLabel] = useState("Table T-01");
  const [dispatchChannel, setDispatchChannel] = useState("SWIGGY");
  const [dispatchRef, setDispatchRef] = useState("");
  const [paymentProvider, setPaymentProvider] = useState("CASH");
  const [split5050, setSplit5050] = useState(false);
  const [printOnDemand, setPrintOnDemand] = useState(storeConfig.receiptPolicy === "ALWAYS_PRINT");
  const [discountBps, setDiscountBps] = useState(0);
  const [b2bGstin, setB2bGstin] = useState("");
  const [b2bLegalName, setB2bLegalName] = useState("");
  const [utrInput, setUtrInput] = useState("");
  const [utrReason, setUtrReason] = useState("");
  const [busy, setBusy] = useState(false);
  const [lastPayFirst, setLastPayFirst] = useState<PayFirstCheckoutResult | null>(null);
  const [tokens, setTokens] = useState<TokenQueueItem[]>([]);
  const holdTimerRef = useRef<number | null>(null);

  useEffect(() => {
    setPrintOnDemand(storeConfig.receiptPolicy === "ALWAYS_PRINT");
  }, [storeConfig.receiptPolicy]);

  // Live SSE token queue feed when token display or counter mode is active
  useEffect(() => {
    if (!storeConfig.tokenDisplayEnabled && storeConfig.uiLayout !== "COUNTER_TOKEN") {
      return;
    }

    let closed = false;
    let source: EventSource | null = null;

    async function fetchSnapshotFallback() {
      try {
        const resp = await fetch("/api/local-pos/tokens");
        if (resp.ok) {
          const j = (await resp.json()) as { tokens?: TokenQueueItem[] };
          if (!closed && Array.isArray(j.tokens)) setTokens(j.tokens);
        }
      } catch {
        // Offline non-blocking
      }
    }

    void fetchSnapshotFallback();

    if (typeof EventSource !== "undefined") {
      source = new EventSource("/api/local-pos/tokens/stream");
      source.addEventListener("snapshot", (ev) => {
        try {
          const parsed = JSON.parse((ev as MessageEvent).data) as { tokens?: TokenQueueItem[] };
          if (!closed && Array.isArray(parsed.tokens)) setTokens(parsed.tokens);
        } catch {
          // Ignore malformed keepalive
        }
      });
      source.addEventListener("token_update", (ev) => {
        try {
          const updated = JSON.parse((ev as MessageEvent).data) as TokenQueueItem;
          if (closed) return;
          setTokens((prev) => {
            const others = prev.filter((t) => t.tokenId !== updated.tokenId);
            if (updated.status === "COLLECTED") return others;
            return [...others, updated].sort((a, b) => a.tokenNumber - b.tokenNumber);
          });
        } catch {
          // Ignore
        }
      });
    }

    return () => {
      closed = true;
      source?.close();
    };
  }, [storeConfig.tokenDisplayEnabled, storeConfig.uiLayout]);

  const categories = useMemo(
    () => ["ALL", ...Array.from(new Set(menuItems.map((m) => m.category || "Mains")))],
    [menuItems]
  );

  const visibleMenu = useMemo(
    () => menuItems.filter((m) => categoryFilter === "ALL" || (m.category || "Mains") === categoryFilter),
    [menuItems, categoryFilter]
  );

  const cartSummary = useMemo(() => {
    let subtotalMinor = 0;
    let taxTotalMinor = 0;
    let grandTotalMinor = 0;
    let count = 0;
    const activeLines: Array<{ item: OutletMenuItem; qty: number }> = [];

    for (const item of menuItems) {
      const qty = cart[item.itemId] ?? 0;
      if (qty > 0) {
        const calc = computeLineTaxAndTotalMinor(item, qty, discountBps);
        subtotalMinor += calc.subtotal;
        taxTotalMinor += calc.tax;
        grandTotalMinor += calc.gross;
        count += qty;
        activeLines.push({ item, qty });
      }
    }

    return { subtotalMinor, taxTotalMinor, grandTotalMinor, count, activeLines };
  }, [cart, menuItems, discountBps]);

  const isRevoked = license?.licenseStatus === "REVOKED";
  const posEnabled = !license || license.enabledModules.includes("pos_core");
  const layout: StoreUiLayout = storeConfig.uiLayout || "TABLE_FLOOR";

  function adjustQty(itemId: string, delta: number) {
    setCart((prev) => {
      const next = Math.max(0, (prev[itemId] ?? 0) + delta);
      if (next === 0) {
        const copy = { ...prev };
        delete copy[itemId];
        return copy;
      }
      return { ...prev, [itemId]: next };
    });
  }

  function startLongPressDecrement(itemId: string) {
    if (holdTimerRef.current) window.clearTimeout(holdTimerRef.current);
    holdTimerRef.current = window.setTimeout(() => {
      holdTimerRef.current = null;
      adjustQty(itemId, -1);
    }, 480);
  }

  function cancelLongPress() {
    if (holdTimerRef.current) {
      window.clearTimeout(holdTimerRef.current);
      holdTimerRef.current = null;
    }
  }

  async function executePayFirst(modeOverride?: "CASH" | "UPI") {
    onFeedback("", "");
    if (cartSummary.activeLines.length === 0) {
      onFeedback("", "Tap or add at least 1 item to settle.");
      return;
    }

    const total = cartSummary.grandTotalMinor;
    const chosenMode = modeOverride ?? paymentProvider;
    const tenders =
      split5050 && total >= 2
        ? [
            { tenderMode: "CASH", amountMinor: Math.floor(total / 2), gatewayRef: "CASH-SPLIT", maskedLast4: null },
            { tenderMode: "UPI", amountMinor: total - Math.floor(total / 2), gatewayRef: `UPI-${Date.now()}`, maskedLast4: null }
          ]
        : [
            {
              tenderMode: chosenMode === "MANUAL_DYNAMIC_UPI" ? "UPI" : chosenMode,
              amountMinor: total,
              gatewayRef: `${chosenMode}-${Date.now()}`,
              maskedLast4: chosenMode.includes("LABS") || chosenMode.includes("CARD") ? "4242" : null
            }
          ];

    const channel =
      layout === "DISPATCH_ONLY"
        ? dispatchChannel
        : layout === "EXPRESS_ONE_TAP"
          ? "EXPRESS_COUNTER"
          : "COUNTER";

    const label =
      layout === "DISPATCH_ONLY"
        ? `${dispatchChannel}${dispatchRef.trim() ? ` #${dispatchRef.trim()}` : ""}`
        : tableLabel;

    setBusy(true);
    try {
      const resp = await fetch("/api/local-pos/orders/pay-first-checkout", {
        method: "POST",
        headers: buildPosAuthHeaders(ownerPin, operatorToken),
        body: JSON.stringify({
          channel,
          orderDiscountBps: discountBps,
          tableOrLabel: label,
          b2bDetails: b2bGstin.trim()
            ? { customerGstin: b2bGstin.trim(), customerLegalName: b2bLegalName.trim() || "Corporate Guest" }
            : null,
          lines: cartSummary.activeLines.map(({ item, qty }) => ({
            itemId: item.itemId,
            itemName: item.name,
            quantityOrWeight: qty,
            unitPriceMinor: item.unitPriceMinor,
            taxRateBps: item.taxRateBps || 500,
            hsnSacCode: item.hsnSacCode || "996331",
            kitchenStation: item.kitchenStation || "Main Kitchen",
            isTaxInclusive: false
          })),
          tenders
        })
      });
      const json = (await resp.json()) as PayFirstCheckoutResult & { message?: string; code?: string };
      if (!resp.ok) {
        throw new Error(json.message || json.code || "Checkout blocked.");
      }

      setLastPayFirst(json);
      setCart({});
      setDispatchRef("");

      const kotText = json.firedKots.length > 0 ? json.firedKots.map((k) => k.kotDisplayNumber).join(", ") : "No KOT (NONE mode)";
      const tokText = json.tokenDisplayNumber ? `Token #${json.tokenDisplayNumber}` : "Express Instant";
      const printNote = printOnDemand ? " • Receipt Queued" : " • Digital/No-Print";
      onFeedback(`Settled ${json.invoice.invoiceNumber} • ${tokText} • ${kotText}${printNote}`, "");
      await onRefreshAfterSale();
    } catch (ex) {
      onFeedback("", ex instanceof Error ? ex.message : "Pay-First checkout failed.");
    } finally {
      setBusy(false);
    }
  }

  async function updateTokenStatus(tokenId: string, nextStatus: "READY" | "COLLECTED") {
    try {
      const resp = await fetch(`/api/local-pos/tokens/${tokenId}/status`, {
        method: "POST",
        headers: buildPosAuthHeaders(ownerPin, operatorToken),
        body: JSON.stringify({ nextStatus })
      });
      if (!resp.ok) {
        const err = await resp.json().catch(() => ({}));
        throw new Error(err.message || "Token transition denied.");
      }
      const { token } = (await resp.json()) as { token: TokenQueueItem };
      setTokens((prev) =>
        nextStatus === "COLLECTED"
          ? prev.filter((t) => t.tokenId !== token.tokenId)
          : prev.map((t) => (t.tokenId === token.tokenId ? token : t))
      );
      onFeedback(`Token #${token.tokenDisplayNumber} marked ${nextStatus}.`, "");
    } catch (ex) {
      onFeedback("", ex instanceof Error ? ex.message : "Could not update token.");
    }
  }

  async function handleUtrFormSubmit(e: FormEvent) {
    e.preventDefault();
    await onOfflineUtrSubmit(utrInput, utrReason);
    setUtrInput("");
    setUtrReason("");
  }

  return (
    <section className="pnc-card">
      {/* Adaptive Config Header */}
      <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", flexWrap: "wrap", gap: 10, marginBottom: 14 }}>
        <div>
          <h2 style={{ margin: 0, fontSize: 18 }}>
            {layout === "EXPRESS_ONE_TAP" && "Express 1-Tap Touch Register"}
            {layout === "COUNTER_TOKEN" && "Counter & Token Quick-Settle Register"}
            {layout === "DISPATCH_ONLY" && "Cloud Kitchen & Aggregator Dispatch Queue"}
            {layout === "TABLE_FLOOR" && "Dine-In Table & Floor Service Register"}
          </h2>
          <div style={{ display: "flex", gap: 6, flexWrap: "wrap", marginTop: 6 }}>
            <span className="pnc-badge pnc-badge-accent">{storeConfig.businessProfile}</span>
            <span className="pnc-badge pnc-badge-active">Layout: {layout}</span>
            <span className="pnc-badge">Flow: {storeConfig.billingFlow}</span>
            <span className="pnc-badge">KOT: {storeConfig.kotTrigger}</span>
          </div>
        </div>

        <div style={{ display: "flex", gap: 8, flexWrap: "wrap", alignItems: "center" }}>
          {(storeConfig.tokenDisplayEnabled || layout === "COUNTER_TOKEN") && (
            <button type="button" className="pnc-btn pnc-btn-accent" onClick={onOpenTokenBoard}>
              Open Live Token Screen (/local-pos/token-display)
            </button>
          )}
          <select className="pnc-select" style={{ maxWidth: 135 }} value={discountBps} onChange={(e) => setDiscountBps(Number(e.target.value))}>
            <option value={0}>0% Discount</option>
            <option value={500}>5% Discount</option>
            <option value={1000}>10% (Cap Check)</option>
            <option value={2500}>25% (Mgr Only)</option>
          </select>
        </div>
      </div>

      {isRevoked ? (
        <div className="pnc-toast pnc-toast-danger">
          POS Register Locked: {license?.revocationReason || "Admin revoked access. Restore access from Admin Portal and sync."}
        </div>
      ) : !posEnabled ? (
        <div className="pnc-toast pnc-toast-danger">
          POS Core Billing (<code>pos_core</code>) is disabled for this outlet.
        </div>
      ) : layout === "EXPRESS_ONE_TAP" ? (
        /* ==================== EXPRESS_ONE_TAP (Tea Shop / Micro Store) ==================== */
        <div>
          <p style={{ marginTop: 0, fontSize: 12.5, color: "var(--pnc-text-muted)" }}>
            Tap any tile to add (+1). Right-click or hold for 0.5s to subtract (-1). No modal popups.
          </p>
          <div style={{ display: "grid", gridTemplateColumns: "repeat(auto-fill, minmax(175px, 1fr))", gap: 12, marginBottom: 16 }}>
            {menuItems.map((item, idx) => {
              const qty = cart[item.itemId] ?? 0;
              return (
                <button
                  key={item.itemId}
                  type="button"
                  disabled={!item.is86Available || busy}
                  onClick={() => adjustQty(item.itemId, 1)}
                  onContextMenu={(e) => {
                    e.preventDefault();
                    adjustQty(item.itemId, -1);
                  }}
                  onPointerDown={() => startLongPressDecrement(item.itemId)}
                  onPointerUp={cancelLongPress}
                  onPointerLeave={cancelLongPress}
                  style={{
                    textAlign: "left",
                    minHeight: 112,
                    padding: 14,
                    borderRadius: 16,
                    cursor: item.is86Available ? "pointer" : "not-allowed",
                    background: EXPRESS_TILE_ACCENTS[idx % EXPRESS_TILE_ACCENTS.length],
                    border: qty > 0 ? "2px solid var(--pnc-accent)" : "1px solid var(--pnc-border)",
                    color: "var(--pnc-text)",
                    display: "flex",
                    flexDirection: "column",
                    justifyContent: "space-between",
                    opacity: item.is86Available ? 1 : 0.45
                  }}
                >
                  <div style={{ display: "flex", justifyContent: "space-between", alignItems: "flex-start", gap: 6 }}>
                    <strong style={{ fontSize: 15, lineHeight: 1.25 }}>{item.name}</strong>
                    {qty > 0 && <span className="pnc-badge pnc-badge-active">x{qty}</span>}
                  </div>
                  <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", width: "100%", fontSize: 13 }}>
                    <span style={{ fontWeight: 700, color: "var(--pnc-accent)" }}>INR {formatMoneyMajor(item.unitPriceMinor)}</span>
                    <span style={{ fontSize: 11, color: "var(--pnc-text-muted)" }}>{item.is86Available ? "1-Tap" : "86 OUT"}</span>
                  </div>
                </button>
              );
            })}
          </div>

          <div
            style={{
              display: "flex",
              justifyContent: "space-between",
              alignItems: "center",
              flexWrap: "wrap",
              gap: 12,
              padding: 14,
              borderRadius: 14,
              background: "var(--pnc-surface-muted)",
              border: "1px solid var(--pnc-border)"
            }}
          >
            <div>
              <div style={{ fontSize: 12, color: "var(--pnc-text-muted)" }}>
                {cartSummary.count} items &bull; Tax INR {formatMoneyMajor(cartSummary.taxTotalMinor)}
              </div>
              <div style={{ fontSize: 22, fontWeight: 800 }}>INR {formatMoneyMajor(cartSummary.grandTotalMinor)}</div>
            </div>
            <div style={{ display: "flex", gap: 10, flexWrap: "wrap", alignItems: "center" }}>
              <label style={{ fontSize: 12.5, display: "inline-flex", alignItems: "center", gap: 6 }}>
                <input type="checkbox" checked={printOnDemand} onChange={(e) => setPrintOnDemand(e.target.checked)} />
                Print Slip ({storeConfig.receiptPolicy})
              </label>
              <button type="button" className="pnc-btn" disabled={cartSummary.count === 0} onClick={() => setCart({})}>Clear</button>
              <button type="button" className="pnc-btn pnc-btn-accent" disabled={busy || cartSummary.count === 0} onClick={() => void executePayFirst("CASH")}>
                1-Tap CASH Settle
              </button>
              <button type="button" className="pnc-btn pnc-btn-accent" disabled={busy || cartSummary.count === 0} onClick={() => void executePayFirst("UPI")}>
                1-Tap UPI Settle
              </button>
            </div>
          </div>
        </div>
      ) : layout === "COUNTER_TOKEN" || layout === "DISPATCH_ONLY" ? (
        /* ==================== COUNTER_TOKEN & DISPATCH_ONLY ==================== */
        <div>
          {layout === "DISPATCH_ONLY" && (
            <div style={{ display: "flex", gap: 8, flexWrap: "wrap", marginBottom: 12, padding: 12, borderRadius: 12, background: "var(--pnc-surface-muted)" }}>
              <select className="pnc-select" style={{ maxWidth: 165 }} value={dispatchChannel} onChange={(e) => setDispatchChannel(e.target.value)}>
                <option value="SWIGGY">Swiggy Aggregator</option>
                <option value="ZOMATO">Zomato Aggregator</option>
                <option value="ONDC">ONDC Logistics</option>
                <option value="DIRECT">Direct Webstore</option>
                <option value="TAKEAWAY">Self Pickup</option>
              </select>
              <input className="pnc-input" style={{ flex: 1, minWidth: 180 }} placeholder="Rider Pickup OTP / External Order Ref (e.g. #SWG-8812)" value={dispatchRef} onChange={(e) => setDispatchRef(e.target.value)} />
            </div>
          )}

          <div style={{ display: "grid", gridTemplateColumns: "minmax(280px, 2fr) minmax(260px, 1fr)", gap: 16, alignItems: "start" }}>
            <div>
              <div style={{ display: "flex", gap: 6, flexWrap: "wrap", marginBottom: 10 }}>
                {categories.map((cat) => (
                  <button
                    key={cat}
                    type="button"
                    className={`pnc-btn ${categoryFilter === cat ? "pnc-btn-accent" : ""}`}
                    onClick={() => setCategoryFilter(cat)}
                  >
                    {cat}
                  </button>
                ))}
              </div>
              <div style={{ display: "grid", gridTemplateColumns: "repeat(auto-fill, minmax(185px, 1fr))", gap: 10 }}>
                {visibleMenu.map((item) => {
                  const qty = cart[item.itemId] ?? 0;
                  return (
                    <div
                      key={item.itemId}
                      style={{
                        padding: 12,
                        borderRadius: 12,
                        background: "var(--pnc-surface-muted)",
                        border: `1px solid ${qty > 0 ? "var(--pnc-border-strong)" : "var(--pnc-border)"}`
                      }}
                    >
                      <div style={{ fontWeight: 700, fontSize: 14 }}>{item.name}</div>
                      <div style={{ fontSize: 12, color: "var(--pnc-text-muted)", margin: "4px 0" }}>
                        {item.kitchenStation || "Kitchen"} &bull; INR {formatMoneyMajor(item.unitPriceMinor)}
                      </div>
                      <div style={{ display: "flex", gap: 8, alignItems: "center", marginTop: 8 }}>
                        <button type="button" className="pnc-btn" onClick={() => adjustQty(item.itemId, -1)}>-</button>
                        <strong>{qty}</strong>
                        <button type="button" className="pnc-btn pnc-btn-accent" disabled={!item.is86Available} onClick={() => adjustQty(item.itemId, 1)}>+</button>
                      </div>
                    </div>
                  );
                })}
              </div>
            </div>

            <div style={{ padding: 14, borderRadius: 14, background: "var(--pnc-surface-muted)", border: "1px solid var(--pnc-border)" }}>
              <h3 style={{ marginTop: 0, fontSize: 15 }}>Pay-First Cart &amp; Atomic Settlement</h3>
              {cartSummary.activeLines.length === 0 ? (
                <p style={{ fontSize: 12.5, color: "var(--pnc-text-muted)" }}>Select items to start an instant bill.</p>
              ) : (
                <div style={{ display: "grid", gap: 6, marginBottom: 10 }}>
                  {cartSummary.activeLines.map(({ item, qty }) => (
                    <div key={item.itemId} style={{ display: "flex", justifyContent: "space-between", fontSize: 13 }}>
                      <span>{item.name} x{qty}</span>
                      <strong>INR {formatMoneyMajor(item.unitPriceMinor * qty)}</strong>
                    </div>
                  ))}
                  <hr style={{ border: "none", borderTop: "1px solid var(--pnc-border)", width: "100%" }} />
                  <div style={{ display: "flex", justifyContent: "space-between", fontSize: 12.5 }}>
                    <span>Subtotal + Tax</span>
                    <span>INR {formatMoneyMajor(cartSummary.subtotalMinor)} + {formatMoneyMajor(cartSummary.taxTotalMinor)}</span>
                  </div>
                  <div style={{ display: "flex", justifyContent: "space-between", fontSize: 17, fontWeight: 800 }}>
                    <span>Total Payable</span>
                    <span>INR {formatMoneyMajor(cartSummary.grandTotalMinor)}</span>
                  </div>
                </div>
              )}

              <div style={{ display: "grid", gap: 8 }}>
                <select className="pnc-select" value={paymentProvider} onChange={(e) => setPaymentProvider(e.target.value)} disabled={split5050}>
                  <option value="CASH">Cash Drawer</option>
                  <option value="UPI">UPI Instant</option>
                  <option value="CARD">Card / EDC</option>
                </select>
                <label style={{ fontSize: 12, display: "flex", alignItems: "center", gap: 6 }}>
                  <input type="checkbox" checked={split5050} onChange={(e) => setSplit5050(e.target.checked)} />
                  50/50 Split Tender (Cash + UPI)
                </label>
                <input className="pnc-input" placeholder="B2B GSTIN (optional)" value={b2bGstin} onChange={(e) => setB2bGstin(e.target.value)} />
                {b2bGstin && <input className="pnc-input" placeholder="Company Legal Name" value={b2bLegalName} onChange={(e) => setB2bLegalName(e.target.value)} />}
                <button
                  type="button"
                  className="pnc-btn pnc-btn-accent"
                  disabled={busy || cartSummary.count === 0}
                  onClick={() => void executePayFirst()}
                >
                  {layout === "DISPATCH_ONLY" ? "Auto-KOT & Settle Dispatch" : "Settle & Issue Token + KOT"}
                </button>
              </div>
            </div>
          </div>

          {lastPayFirst && (
            <div className="pnc-toast" style={{ marginTop: 12 }}>
              <strong>{lastPayFirst.invoice.invoiceNumber}</strong> &bull;
              {lastPayFirst.tokenDisplayNumber ? ` Token #${lastPayFirst.tokenDisplayNumber} •` : ""}
              {lastPayFirst.firedKots.length > 0 ? ` Fired ${lastPayFirst.firedKots.map((k) => k.kotDisplayNumber).join(", ")}` : " Zero KOT"}
            </div>
          )}

          {tokens.length > 0 && (
            <div style={{ marginTop: 14 }}>
              <h4 style={{ margin: "0 0 8px 0" }}>Live Token Pickup Queue ({tokens.length})</h4>
              <div style={{ display: "flex", gap: 8, flexWrap: "wrap" }}>
                {tokens.map((tok) => (
                  <div key={tok.tokenId} style={{ padding: "8px 12px", borderRadius: 10, background: "var(--pnc-surface-muted)", border: "1px solid var(--pnc-border)", display: "flex", alignItems: "center", gap: 8 }}>
                    <strong>#{tok.tokenDisplayNumber}</strong>
                    <span className={`pnc-badge ${tok.status === "READY" ? "pnc-badge-active" : "pnc-badge-accent"}`}>{tok.status}</span>
                    {tok.status === "PREPARING" && (
                      <button type="button" className="pnc-btn pnc-btn-accent" onClick={() => void updateTokenStatus(tok.tokenId, "READY")}>Mark Ready</button>
                    )}
                    {tok.status === "READY" && (
                      <button type="button" className="pnc-btn" onClick={() => void updateTokenStatus(tok.tokenId, "COLLECTED")}>Collected</button>
                    )}
                  </div>
                ))}
              </div>
            </div>
          )}
        </div>
      ) : (
        /* ==================== TABLE_FLOOR (Full Dining / Bar Lounge) ==================== */
        <>
          <div style={{ display: "flex", gap: 8, flexWrap: "wrap", alignItems: "center", marginBottom: 12 }}>
            <select className="pnc-select" style={{ maxWidth: 155 }} value={paymentProvider} onChange={(e) => setPaymentProvider(e.target.value)}>
              <option value="MANUAL_DYNAMIC_UPI">Dynamic UPI QR</option>
              <option value="PINE_LABS">Pine Labs Plutus EDC</option>
              <option value="RAZORPAY_POS">Razorpay POS EDC</option>
              <option value="PAYTM_POS">Paytm EDC</option>
              <option value="CASH">Cash Drawer</option>
            </select>
            <select className="pnc-select" style={{ maxWidth: 145 }} value={tableLabel} onChange={(e) => setTableLabel(e.target.value)}>
              {["Table T-01", "Table T-02", "Table T-03", "Table T-04", "PATIO-01", "BAR-01"].map((t) => (
                <option key={t} value={t}>{t}</option>
              ))}
            </select>
            <input className="pnc-input" style={{ maxWidth: 155 }} placeholder="B2B GSTIN (optional)" value={b2bGstin} onChange={(e) => setB2bGstin(e.target.value)} />
            {b2bGstin && (
              <input className="pnc-input" style={{ maxWidth: 155 }} placeholder="Company Name" value={b2bLegalName} onChange={(e) => setB2bLegalName(e.target.value)} />
            )}
          </div>

          <div style={{ display: "grid", gridTemplateColumns: "repeat(auto-fill, minmax(210px, 1fr))", gap: 10, marginBottom: 14 }}>
            {menuItems.map((item) => {
              const qty = cart[item.itemId] ?? 0;
              return (
                <div
                  key={item.itemId}
                  style={{
                    padding: 13,
                    borderRadius: 12,
                    background: "var(--pnc-surface-muted)",
                    border: `1px solid ${qty > 0 ? "var(--pnc-border-strong)" : "var(--pnc-border)"}`
                  }}
                >
                  <div style={{ fontWeight: 700, fontSize: 14 }}>{item.name}</div>
                  <div style={{ fontSize: 12, color: "var(--pnc-text-muted)", margin: "4px 0" }}>
                    {item.category} &bull; INR {formatMoneyMajor(item.unitPriceMinor)}
                  </div>
                  <div style={{ display: "flex", gap: 8, alignItems: "center", marginTop: 8 }}>
                    <button type="button" className="pnc-btn" onClick={() => adjustQty(item.itemId, -1)}>-</button>
                    <strong>{qty}</strong>
                    <button type="button" className="pnc-btn pnc-btn-accent" disabled={!item.is86Available} onClick={() => adjustQty(item.itemId, 1)}>+</button>
                  </div>
                </div>
              );
            })}
          </div>
          <button
            type="button"
            className="pnc-btn pnc-btn-accent"
            onClick={() =>
              void onTableOrderCheckout({
                tableLabel,
                channel: "DINE_IN",
                paymentProvider,
                discountBps,
                b2bGstin,
                b2bLegalName,
                cart
              }).then(() => setCart({}))
            }
          >
            Fire Daily KOT &amp; Settle ({paymentProvider})
          </button>

          {activeIntent && (
            <div className="pnc-card" style={{ marginTop: 14, background: "var(--pnc-surface-muted)" }}>
              <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", flexWrap: "wrap", gap: 8 }}>
                <strong>Terminal Payment Intent: {activeIntent.providerId}</strong>
                <span className={`pnc-badge ${activeIntent.status.startsWith("CAPTURED") ? "pnc-badge-active" : "pnc-badge-accent"}`}>
                  {activeIntent.status}
                </span>
              </div>
              {activeIntent.dynamicQrPayload && (
                <div style={{ marginTop: 8, fontSize: 12.5, wordBreak: "break-all" }}>
                  <strong>Exact Dynamic UPI URI:</strong> <code>{activeIntent.dynamicQrPayload}</code>
                </div>
              )}
              {activeIntent.status === "PENDING" && (
                <div style={{ display: "grid", gap: 8, marginTop: 10 }}>
                  <button type="button" className="pnc-btn pnc-btn-accent" onClick={() => void onSimulateWebhookCapture()}>
                    Confirm Payment Webhook (Auto-Settle)
                  </button>
                  <form onSubmit={handleUtrFormSubmit} style={{ display: "flex", gap: 8, flexWrap: "wrap" }}>
                    <input className="pnc-input" style={{ flex: 1, minWidth: 160 }} placeholder="Offline Fallback UTR (min 8 chars)" value={utrInput} onChange={(e) => setUtrInput(e.target.value)} required />
                    <input className="pnc-input" style={{ flex: 1, minWidth: 160 }} placeholder="Audit reason (e.g. ISP down)" value={utrReason} onChange={(e) => setUtrReason(e.target.value)} required />
                    <button type="submit" className="pnc-btn">Record Offline UTR</button>
                  </form>
                </div>
              )}
            </div>
          )}
        </>
      )}

      <div style={{ marginTop: 14, display: "flex", justifyContent: "space-between", alignItems: "center", flexWrap: "wrap", gap: 10 }}>
        <small style={{ color: "var(--pnc-text-muted)" }}>
          Daily KOT tickets today: {kotTickets.slice(0, 5).map((k) => `${k.kotDisplayNumber} (${k.stationId})`).join(", ") || "None fired yet"}
        </small>
        <label style={{ fontSize: 12, display: "inline-flex", alignItems: "center", gap: 6 }}>
          Daily KOT Reset Hour:
          <select className="pnc-select" style={{ maxWidth: 95 }} value={kotResetHour} onChange={(e) => void onSaveKotResetHour(Number(e.target.value))}>
            {[0, 3, 4, 5, 6].map((h) => <option key={h} value={h}>{String(h).padStart(2, "0")}:00</option>)}
          </select>
        </label>
      </div>
    </section>
  );
}
