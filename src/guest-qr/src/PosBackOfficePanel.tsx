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
import { downloadAuthenticatedPosFile, formatRsFromMinor } from "./posHelpers";
import { buildPosAuthHeaders, formatMoneyMajor, type OutletMenuItem } from "./types";

interface Props {
  ownerPin: string;
  operatorToken?: string;
  menuItems: OutletMenuItem[];
}

interface RemoteApprovalItem {
  approvalId: string;
  requestType: string;
  requestedByName: string;
  requestedAmountMinor: number;
  reason: string;
  status: string;
  signedOverrideToken?: string | null;
}

interface VendorRow {
  vendorId: string;
  name: string;
  taxGstin?: string | null;
}

export function PosBackOfficePanel({ ownerPin, operatorToken, menuItems }: Props) {
  const [vendors, setVendors] = useState<VendorRow[]>([]);
  const [pos, setPos] = useState<Array<{ poId: string; poNumber?: string; vendorName?: string; status: string; totalExpectedMinor: number }>>([]);
  const [marginAlerts, setMarginAlerts] = useState<unknown[]>([]);
  const [prepRecipes, setPrepRecipes] = useState<Array<{ prepRecipeId: string; name: string; yieldQty: number }>>([]);
  const [transfers, setTransfers] = useState<Array<{ transferId: string; transferNumber?: string; status: string }>>([]);
  const [combos, setCombos] = useState<unknown[]>([]);
  const [schedules, setSchedules] = useState<unknown[]>([]);
  const [channelPrices, setChannelPrices] = useState<unknown[]>([]);
  const [approvals, setApprovals] = useState<RemoteApprovalItem[]>([]);
  const [pulse, setPulse] = useState<{ netSalesMinor?: number; grossSalesMinor?: number; netRevenueMinor?: number; highVoidCount?: number; voidsCount?: number; lowStockAlerts?: unknown[]; lowStockAlertCount?: number } | null>(null);
  const [gstr1, setGstr1] = useState<Record<string, unknown> | null>(null);
  const [stockList, setStockList] = useState<Array<{ stockItemId: string; sku: string; name: string; baseUnit: string; unitCostMinor: number }>>([]);
  const [newPrepName, setNewPrepName] = useState("");
  const [newPrepYield, setNewPrepYield] = useState("10");
  const [newXferDestOutletId, setNewXferDestOutletId] = useState("11111111-1111-7111-8111-111111111101");

  const [comboName, setComboName] = useState("");
  const [comboPrice, setComboPrice] = useState("299");
  const [chanItemId, setChanItemId] = useState("");
  const [chanCode, setChanCode] = useState("SWIGGY");
  const [chanPrice, setChanPrice] = useState("395");
  const [schedName, setSchedName] = useState("");
  const [schedDiscPct, setSchedDiscPct] = useState("20");

  const [vendorName, setVendorName] = useState("");
  const [vendorGstin, setVendorGstin] = useState("");
  const [approvalReason, setApprovalReason] = useState("");
  const [msg, setMsg] = useState("");
  const [err, setErr] = useState("");

  const headers = buildPosAuthHeaders(ownerPin, operatorToken);

  async function refreshAll() {
    setErr("");
    try {
      const [snapR, vR, pR, mR, prepR, trR, pulseR, gR, stkR] = await Promise.all([
        fetch("/api/local-pos/menu/pricing-snapshot", { headers }),
        fetch("/api/local-pos/vendors", { headers }),
        fetch("/api/local-pos/purchase-orders", { headers }),
        fetch("/api/local-pos/margin-alerts", { headers }),
        fetch("/api/local-pos/prep/recipes", { headers }),
        fetch("/api/local-pos/transfers", { headers }),
        fetch("/api/local-pos/owner/pulse", { headers }),
        fetch("/api/local-pos/accounting/gstr1-summary", { headers }),
        fetch("/api/local-pos/inventory/stock-items", { headers })
      ]);

      if (snapR.ok) {
        const d = await snapR.json();
        setCombos(d.combos ?? []);
        setSchedules(d.schedules ?? []);
        setChannelPrices(d.channelPrices ?? []);
      }
      if (vR.ok) {
        const list = (await vR.json()) as VendorRow[];
        setVendors(list);
      }
      if (pR.ok) setPos(await pR.json());
      if (mR.ok) setMarginAlerts(await mR.json());
      if (prepR.ok) setPrepRecipes(await prepR.json());
      if (trR.ok) setTransfers(await trR.json());
      if (pulseR.ok) {
        const pj = await pulseR.json();
        setPulse(pj.pulse ?? null);
        setApprovals(pj.pendingApprovals ?? []);
      }
      if (gR.ok) setGstr1(await gR.json());
      if (stkR.ok) setStockList(await stkR.json());
    } catch {
      setErr("Could not reach local backoffice services.");
    }
  }

  useEffect(() => {
    void refreshAll();
    if (!chanItemId && menuItems.length > 0) setChanItemId(menuItems[0].itemId);
  }, [ownerPin, operatorToken, menuItems.length]);

  async function handleCreateCombo(e: FormEvent) {
    e.preventDefault();
    setMsg(""); setErr("");
    if (menuItems.length === 0) { setErr("Add menu items first."); return; }
    const priceMinor = Math.round(Number(comboPrice || "299") * 100);
    const groups = [{
      groupName: "Included Selection",
      minSelect: 1,
      maxSelect: 1,
      options: menuItems.slice(0, 3).map((m) => ({ itemId: m.itemId, extraPriceMinor: 0 }))
    }];
    const r = await fetch("/api/local-pos/menu/combos", {
      method: "POST",
      headers,
      body: JSON.stringify({ comboName: comboName || "Value Executive Combo", sellPriceMinor: priceMinor, groups })
    });
    if (!r.ok) { setErr(await r.text()); return; }
    setMsg(`Created combo "${comboName}" at ${formatRsFromMinor(priceMinor)}.`);
    setComboName("");
    await refreshAll();
  }

  async function handleSaveChannelPrice(e: FormEvent) {
    e.preventDefault();
    if (!chanItemId) return;
    const r = await fetch("/api/local-pos/menu/channel-price", {
      method: "POST",
      headers,
      body: JSON.stringify({ itemId: chanItemId, channelCode: chanCode, priceMinor: Math.round(Number(chanPrice) * 100), isAvailable: true })
    });
    if (!r.ok) { setErr(await r.text()); return; }
    setMsg(`Updated ${chanCode} pricing rule cleanly!`);
    await refreshAll();
  }

  async function handleCreateSchedule(e: FormEvent) {
    e.preventDefault();
    const r = await fetch("/api/local-pos/menu/schedules", {
      method: "POST",
      headers,
      body: JSON.stringify({
        name: schedName || "Happy Hour Offer",
        startTime: "16:00",
        endTime: "19:00",
        activeDaysMask: 127,
        promoDiscountBps: Math.round(Number(schedDiscPct || "20") * 100),
        targetItemIds: menuItems.slice(0, 4).map((m) => m.itemId)
      })
    });
    if (!r.ok) { setErr(await r.text()); return; }
    setMsg(`Scheduled "${schedName}" (${schedDiscPct}% Happy Hour promo)!`);
    setSchedName("");
    await refreshAll();
  }

  async function handleAddVendor(e: FormEvent) {
    e.preventDefault();
    const r = await fetch("/api/local-pos/vendors", {
      method: "POST",
      headers,
      body: JSON.stringify({ name: vendorName, taxGstin: vendorGstin || null, paymentTermsDays: 15 })
    });
    if (!r.ok) { setErr(await r.text()); return; }
    setMsg(`Saved vendor "${vendorName}".`);
    setVendorName(""); setVendorGstin("");
    await refreshAll();
  }

  async function handleConvertDraftPos() {
    if (vendors.length === 0) { setErr("Add at least 1 Supplier Vendor first."); return; }
    const vId = vendors[0].vendorId;
    const r = await fetch("/api/local-pos/purchase-orders/convert-drafts", {
      method: "POST",
      headers,
      body: JSON.stringify({ vendorId: vId })
    });
    const d = await r.json();
    if (!r.ok) { setErr(d.message || d.code || "No draft low-stock POs found right now."); return; }
    setMsg(`Converted low-stock items into Purchase Order ${d.poNumber ?? "ISSUED"} cleanly!`);
    await refreshAll();
  }

  async function handleRequestApproval(e: FormEvent) {
    e.preventDefault();
    const r = await fetch("/api/local-pos/owner/remote-approvals", {
      method: "POST",
      headers,
      body: JSON.stringify({
        requestType: "HIGH_DISCOUNT",
        permissionCode: "ORDER_DISCOUNT_OVER_CAP",
        amountMinor: 50000,
        discountBps: 2500,
        reason: approvalReason
      })
    });
    if (r.ok) {
      setMsg("Approval request sent to Owner Mobile Pulse & Dashboard.");
      setApprovalReason("");
      await refreshAll();
    }
  }

  async function handleResolveApproval(id: string, approve: boolean) {
    const r = await fetch(`/api/local-pos/owner/remote-approvals/${id}/resolve`, {
      method: "POST",
      headers,
      body: JSON.stringify({ approve })
    });
    if (r.ok) {
      setMsg(approve ? "Approved cleanly (single-use ticket signed)." : "Rejected approval request.");
      await refreshAll();
    }
  }

  async function handleDownloadExport(url: string, filename: string) {
    setMsg(""); setErr("");
    const res = await downloadAuthenticatedPosFile(url, filename, ownerPin, operatorToken);
    if (!res.ok) setErr(res.error || `Failed downloading ${filename}`);
    else setMsg(`Downloaded ${filename} cleanly.`);
  }

  return (
    <div style={{ display: "grid", gap: 16 }}>
      {err && <div className="pnc-toast pnc-toast-danger">{err}</div>}
      {msg && <div className="pnc-toast">{msg}</div>}

      {/* Owner Mobile Pulse + Remote Approvals */}
      <section className="pnc-card">
        <div style={{ display: "flex", justifyContent: "space-between", flexWrap: "wrap", gap: 12, marginBottom: 10 }}>
          <div>
            <h3 style={{ margin: 0 }}>Owner Mobile Pulse &amp; Remote Override Approvals</h3>
            <small style={{ color: "var(--pnc-text-muted)" }}>Real-time net sales, voids, high discounts, low stock &amp; signed approval tickets.</small>
          </div>
          {pulse && (
            <div style={{ display: "flex", gap: 8, flexWrap: "wrap" }}>
              <span className="pnc-badge pnc-badge-emerald">
                Net: INR {formatMoneyMajor(pulse.netSalesMinor ?? pulse.netRevenueMinor ?? pulse.grossSalesMinor ?? 0)}
              </span>
              <span className="pnc-badge pnc-badge-gold">
                Voids: {pulse.highVoidCount ?? pulse.voidsCount ?? 0}
              </span>
              <span className="pnc-badge pnc-badge-danger">
                Low Stock: {Array.isArray(pulse.lowStockAlerts) ? pulse.lowStockAlerts.length : (pulse.lowStockAlertCount ?? 0)}
              </span>
            </div>
          )}
        </div>

        <form onSubmit={handleRequestApproval} style={{ display: "flex", gap: 8, flexWrap: "wrap" }}>
          <input className="pnc-input" style={{ flex: 1, minWidth: 220 }} value={approvalReason} onChange={(e) => setApprovalReason(e.target.value)} placeholder="Mandatory override reason (e.g. Corporate 25% VIP table discount)" required />
          <button type="submit" className="pnc-btn pnc-btn-accent">Request Owner Approval</button>
        </form>

        {approvals.length > 0 && (
          <div className="pnc-table-wrap" style={{ marginTop: 12 }}>
            <table className="pnc-table">
              <thead><tr><th>Type</th><th>Staff</th><th>Amount</th><th>Reason</th><th>Status</th><th>Action</th></tr></thead>
              <tbody>
                {approvals.slice(0, 6).map((a) => (
                  <tr key={a.approvalId}>
                    <td><strong>{a.requestType}</strong></td>
                    <td>{a.requestedByName}</td>
                    <td className="pnc-mono">{formatRsFromMinor(a.requestedAmountMinor)}</td>
                    <td>{a.reason}</td>
                    <td><code>{a.status}{a.signedOverrideToken ? ` (${a.signedOverrideToken})` : ""}</code></td>
                    <td>
                      {a.status === "PENDING" && (
                        <div style={{ display: "flex", gap: 6 }}>
                          <button type="button" className="pnc-btn pnc-btn-sm pnc-btn-emerald" onClick={() => void handleResolveApproval(a.approvalId, true)}>Approve</button>
                          <button type="button" className="pnc-btn pnc-btn-sm" onClick={() => void handleResolveApproval(a.approvalId, false)}>Reject</button>
                        </div>
                      )}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </section>

      {/* ERP Exports & GST Summary */}
      <section className="pnc-card">
        <h3 style={{ marginTop: 0 }}>Accounting &amp; GST Bridge (Authenticated Exports)</h3>
        <div style={{ display: "flex", gap: 10, flexWrap: "wrap", alignItems: "center" }}>
          <button type="button" className="pnc-btn pnc-btn-accent" onClick={() => void handleDownloadExport("/api/local-pos/accounting/tally-xml", "pinnacle-tallyprime.xml")}>
            Download TallyPrime XML
          </button>
          <button type="button" className="pnc-btn pnc-btn-accent" onClick={() => void handleDownloadExport("/api/local-pos/accounting/zoho-csv", "pinnacle-zohobooks.csv")}>
            Download Zoho Books CSV
          </button>
          {gstr1 && (
            <span className="pnc-badge pnc-badge-emerald">
              GSTR-1 Ready &bull; B2B: {Array.isArray(gstr1.b2bSection4A) ? gstr1.b2bSection4A.length : 0} &bull; B2CS Taxable: {formatRsFromMinor(Number(gstr1.b2cSmallTaxableMinor ?? 0))}
            </span>
          )}
        </div>
      </section>

      {/* Menu Pricing Depth */}
      <section className="pnc-card">
        <h3 style={{ marginTop: 0 }}>Menu Pricing Rules: Combos, Happy Hours &amp; Aggregator Markups</h3>
        <div style={{ display: "grid", gap: 10 }}>
          <form onSubmit={handleCreateCombo} style={{ display: "flex", gap: 8, flexWrap: "wrap" }}>
            <input className="pnc-input pnc-input-sm" style={{ flex: 1, minWidth: 180 }} value={comboName} onChange={(e) => setComboName(e.target.value)} placeholder="Combo / Thali Name" required />
            <input className="pnc-input pnc-input-sm" style={{ maxWidth: 120 }} type="number" value={comboPrice} onChange={(e) => setComboPrice(e.target.value)} placeholder="Price ₹" required />
            <button type="submit" className="pnc-btn pnc-btn-sm pnc-btn-primary">+ Create Combo</button>
          </form>

          <form onSubmit={handleSaveChannelPrice} style={{ display: "flex", gap: 8, flexWrap: "wrap" }}>
            <select className="pnc-select pnc-select-sm" style={{ flex: 1, minWidth: 180 }} value={chanItemId} onChange={(e) => setChanItemId(e.target.value)}>
              {menuItems.map((m) => <option key={m.itemId} value={m.itemId}>{m.name} (Base {formatRsFromMinor(m.unitPriceMinor)})</option>)}
            </select>
            <select className="pnc-select pnc-select-sm" style={{ maxWidth: 150 }} value={chanCode} onChange={(e) => setChanCode(e.target.value)}>
              {["DINE_IN", "TAKEAWAY", "SWIGGY", "ZOMATO", "ONDC", "UBER_EATS", "DOORDASH", "DIRECT_WEB"].map((c) => (
                <option key={c} value={c}>{c}</option>
              ))}
            </select>
            <input className="pnc-input pnc-input-sm" style={{ maxWidth: 110 }} type="number" value={chanPrice} onChange={(e) => setChanPrice(e.target.value)} placeholder="₹" required />
            <button type="submit" className="pnc-btn pnc-btn-sm">Set Channel Price</button>
          </form>

          <form onSubmit={handleCreateSchedule} style={{ display: "flex", gap: 8, flexWrap: "wrap" }}>
            <input className="pnc-input pnc-input-sm" style={{ flex: 1, minWidth: 180 }} value={schedName} onChange={(e) => setSchedName(e.target.value)} placeholder="Happy Hour / Time Schedule Name" required />
            <input className="pnc-input pnc-input-sm" style={{ maxWidth: 110 }} type="number" value={schedDiscPct} onChange={(e) => setSchedDiscPct(e.target.value)} placeholder="Promo %" />
            <button type="submit" className="pnc-btn pnc-btn-sm">Add Schedule Window</button>
          </form>
        </div>

        <p style={{ fontSize: 12.5, color: "var(--pnc-text-muted)", marginBottom: 0 }}>
          Active Combos: {combos.length} &bull; Happy-Hour Schedules: {schedules.length} &bull; Channel Overrides: {channelPrices.length}
        </p>
      </section>

      {/* Vendors, POs, Margin Alerts & Transfers */}
      <section className="pnc-card">
        <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", flexWrap: "wrap", gap: 8, marginBottom: 12 }}>
          <h3 style={{ margin: 0 }}>Suppliers, Purchase Orders, Margin Alerts &amp; Transfers</h3>
          <button type="button" className="pnc-btn pnc-btn-sm pnc-btn-primary" onClick={() => void handleConvertDraftPos()}>
            Auto-Convert Low-Stock POs
          </button>
        </div>

        <form onSubmit={handleAddVendor} style={{ display: "flex", gap: 8, flexWrap: "wrap", marginBottom: 12 }}>
          <input className="pnc-input pnc-input-sm" style={{ flex: 1, minWidth: 180 }} value={vendorName} onChange={(e) => setVendorName(e.target.value)} placeholder="Supplier Vendor Name" required />
          <input className="pnc-input pnc-input-sm" style={{ maxWidth: 190 }} value={vendorGstin} onChange={(e) => setVendorGstin(e.target.value)} placeholder="Vendor GSTIN (optional)" />
          <button type="submit" className="pnc-btn pnc-btn-sm pnc-btn-accent">+ Add Vendor</button>
        </form>

        <div className="pnc-grid-4">
          <div className="pnc-kpi"><div className="pnc-kpi-label">Vendors</div><div className="pnc-kpi-value">{vendors.length}</div></div>
          <div className="pnc-kpi"><div className="pnc-kpi-label">Purchase Orders</div><div className="pnc-kpi-value">{pos.length}</div></div>
          <div className="pnc-kpi"><div className="pnc-kpi-label">Dish Margin Alerts</div><div className="pnc-kpi-value" style={{ color: marginAlerts.length ? "var(--pnc-danger)" : undefined }}>{marginAlerts.length}</div></div>
          <div className="pnc-kpi"><div className="pnc-kpi-label">Prep Recipes / Transfers</div><div className="pnc-kpi-value">{prepRecipes.length} / {transfers.length}</div></div>
        </div>

        {pos.length > 0 && (
          <div className="pnc-table-wrap" style={{ marginTop: 12 }}>
            <table className="pnc-table">
              <thead><tr><th>PO #</th><th>Vendor</th><th>Total</th><th>Status</th><th>GRN Action</th></tr></thead>
              <tbody>
                {pos.slice(0, 6).map((po) => (
                  <tr key={po.poId}>
                    <td className="pnc-mono"><strong>{po.poNumber || po.poId.slice(0, 8)}</strong></td>
                    <td>{po.vendorName || "Supplier"}</td>
                    <td className="pnc-mono">{formatRsFromMinor(po.totalExpectedMinor)}</td>
                    <td><span className="pnc-badge pnc-badge-gold">{po.status}</span></td>
                    <td>
                      {po.status !== "RECEIVED" && vendors.length > 0 && stockList.length > 0 && (
                        <button
                          type="button"
                          className="pnc-btn pnc-btn-sm pnc-btn-emerald"
                          onClick={async () => {
                            const s0 = stockList[0];
                            const r = await fetch("/api/local-pos/grn/receive", {
                              method: "POST",
                              headers,
                              body: JSON.stringify({
                                vendorId: vendors[0].vendorId,
                                poId: po.poId,
                                vendorInvoiceNo: `VINV-${Math.floor(Math.random() * 9000 + 1000)}`,
                                lines: [{ stockItemId: s0.stockItemId, orderedQty: 5, deliveredQty: 5, acceptedQty: 5, unitCostMinor: s0.unitCostMinor || 10000, batchCode: `GRN-${Date.now().toString().slice(-4)}`, expiryUtc: null, varianceNote: null }]
                              })
                            });
                            if (r.ok) { setMsg("Received GRN & updated FEFO stock batches cleanly!"); await refreshAll(); }
                            else setErr(await r.text());
                          }}
                        >
                          Receive GRN
                        </button>
                      )}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}

        <div className="pnc-grid-2" style={{ marginTop: 12 }}>
          <div>
            <div className="pnc-label">Semi-Finished Prep Recipes &amp; Batch Production</div>
            <form
              onSubmit={async (e) => {
                e.preventDefault();
                if (stockList.length === 0) { setErr("Add stock ingredients first."); return; }
                const s0 = stockList[0];
                const r = await fetch("/api/local-pos/prep/recipes", {
                  method: "POST",
                  headers,
                  body: JSON.stringify({
                    outputSemiFinishedStockItemId: s0.stockItemId,
                    name: newPrepName.trim() || "House Base Gravy",
                    yieldQty: Number(newPrepYield || "10"),
                    shelfLifeHours: 48,
                    ingredients: [{ rawStockItemId: s0.stockItemId, qtyRequired: 1 }]
                  })
                });
                if (r.ok) { setMsg(`Saved Prep Recipe "${newPrepName}"`); setNewPrepName(""); await refreshAll(); }
                else setErr(await r.text());
              }}
              style={{ display: "flex", gap: 6, marginBottom: 8, flexWrap: "wrap" }}
            >
              <input className="pnc-input pnc-input-sm" style={{ flex: 1 }} placeholder="Prep Recipe Name" value={newPrepName} onChange={(e) => setNewPrepName(e.target.value)} required />
              <input className="pnc-input pnc-input-sm" style={{ width: 70 }} type="number" value={newPrepYield} onChange={(e) => setNewPrepYield(e.target.value)} />
              <button type="submit" className="pnc-btn pnc-btn-sm">+ Prep Recipe</button>
            </form>
            {prepRecipes.map((pr) => (
              <div key={pr.prepRecipeId} style={{ display: "flex", justifyContent: "space-between", alignItems: "center", fontSize: 12, padding: 6, background: "var(--pnc-surface-low)", borderRadius: 6, marginBottom: 4 }}>
                <span><strong>{pr.name}</strong> ({pr.yieldQty} yield)</span>
                <button
                  type="button"
                  className="pnc-btn pnc-btn-sm pnc-btn-emerald"
                  onClick={async () => {
                    const r = await fetch("/api/local-pos/prep/produce", { method: "POST", headers, body: JSON.stringify({ prepRecipeId: pr.prepRecipeId, multiplier: 1 }) });
                    if (r.ok) { setMsg(`Produced prep batch for ${pr.name}!`); await refreshAll(); }
                    else setErr(await r.text());
                  }}
                >
                  Produce 1x Batch
                </button>
              </div>
            ))}
          </div>

          <div>
            <div className="pnc-label">Inter-Outlet Stock Transfers</div>
            <div style={{ display: "flex", gap: 6, marginBottom: 8, flexWrap: "wrap" }}>
              <input className="pnc-input pnc-input-sm pnc-mono" style={{ flex: 1 }} value={newXferDestOutletId} onChange={(e) => setNewXferDestOutletId(e.target.value)} placeholder="Destination Outlet UUID" />
              <button
                type="button"
                className="pnc-btn pnc-btn-sm"
                onClick={async () => {
                  if (stockList.length === 0) { setErr("Add stock items first."); return; }
                  const r = await fetch("/api/local-pos/transfers", {
                    method: "POST",
                    headers,
                    body: JSON.stringify({ toOutletId: newXferDestOutletId, lines: [{ stockItemId: stockList[0].stockItemId, qty: 2 }] })
                  });
                  if (r.ok) { setMsg("Created Inter-Outlet Stock Transfer indent!"); await refreshAll(); }
                  else setErr(await r.text());
                }}
              >
                + Transfer 2u
              </button>
            </div>
            {transfers.slice(0, 4).map((t) => (
              <div key={t.transferId} style={{ display: "flex", justifyContent: "space-between", alignItems: "center", fontSize: 12, padding: 6, background: "var(--pnc-surface-low)", borderRadius: 6, marginBottom: 4 }}>
                <span className="pnc-mono"><strong>{t.transferNumber || t.transferId.slice(0, 8)}</strong> ({t.status})</span>
                {t.status === "CREATED" && (
                  <button
                    type="button"
                    className="pnc-btn pnc-btn-sm pnc-btn-accent"
                    onClick={async () => {
                      const r = await fetch(`/api/local-pos/transfers/${t.transferId}/dispatch`, { method: "POST", headers });
                      if (r.ok) { setMsg("Transfer Dispatched!"); await refreshAll(); }
                    }}
                  >
                    Dispatch
                  </button>
                )}
                {t.status === "DISPATCHED_IN_TRANSIT" && stockList.length > 0 && (
                  <button
                    type="button"
                    className="pnc-btn pnc-btn-sm pnc-btn-emerald"
                    onClick={async () => {
                      const r = await fetch(`/api/local-pos/transfers/${t.transferId}/receive`, {
                        method: "POST",
                        headers,
                        body: JSON.stringify({ lines: { [stockList[0].stockItemId]: { receivedQty: 2, discrepancyReason: null } } })
                      });
                      if (r.ok) { setMsg("Transfer Received & Stock Updated!"); await refreshAll(); }
                    }}
                  >
                    Receive
                  </button>
                )}
              </div>
            ))}
          </div>
        </div>
      </section>
    </div>
  );
}
