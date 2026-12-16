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
import { buildPosAuthHeaders, formatMoneyMajor, type OutletMenuItem } from "./types";

interface Props {
  ownerPin: string;
  operatorToken?: string;
  menuItems: OutletMenuItem[];
}

interface ComboSummary { comboId: string; name: string; sellPriceMinor: number; isActive: boolean; }
interface ScheduleSummary { scheduleId: string; name: string; startTime: string; endTime: string; promoDiscountBps: number; isActive: boolean; }
interface ChannelPriceRow { itemId: string; itemName: string; channelCode: string; priceMinor: number; isAvailable: boolean; }
interface VendorRow { vendorId: string; name: string; taxGstin?: string | null; paymentTermsDays: number; }
interface PoRow { poId: string; poNumber: string; vendorName: string; status: string; totalExpectedMinor: number; }
interface MarginAlertRow { alertId: string; dishName: string; foodCostMinor: number; sellPriceMinor: number; actualMarginBps: number; targetMarginBps: number; }
interface PrepRecipeRow { prepRecipeId: string; name: string; yieldQty: number; shelfLifeHours: number; }
interface TransferRow { transferId: string; transferNumber: string; status: string; toOutletId: string; }
interface RemoteApprovalRow { approvalId: string; requestType: string; requestedByName: string; requestedAmountMinor: number; requestedDiscountBps: number; reason: string; status: string; signedOverrideToken?: string | null; }
interface PulseSummary { grossSalesMinor: number; maxShiftVarianceAbsMinor: number; postKotVoidAndRefundEvents: number; openDishMarginAlerts: number; pendingRemoteApprovals: number; }

export function PosBackOfficePanel({ ownerPin, operatorToken, menuItems }: Props) {
  const [combos, setCombos] = useState<ComboSummary[]>([]);
  const [schedules, setSchedules] = useState<ScheduleSummary[]>([]);
  const [channelPrices, setChannelPrices] = useState<ChannelPriceRow[]>([]);
  const [vendors, setVendors] = useState<VendorRow[]>([]);
  const [pos, setPos] = useState<PoRow[]>([]);
  const [marginAlerts, setMarginAlerts] = useState<MarginAlertRow[]>([]);
  const [prepRecipes, setPrepRecipes] = useState<PrepRecipeRow[]>([]);
  const [transfers, setTransfers] = useState<TransferRow[]>([]);
  const [pulse, setPulse] = useState<PulseSummary | null>(null);
  const [approvals, setApprovals] = useState<RemoteApprovalRow[]>([]);
  const [gstr1, setGstr1] = useState<Record<string, unknown> | null>(null);
  const [msg, setMsg] = useState("");
  const [err, setErr] = useState("");

  // Forms state
  const [comboName, setComboName] = useState("Executive Lunch Thali");
  const [comboPrice, setComboPrice] = useState("399");
  const [chanItemId, setChanItemId] = useState("");
  const [chanCode, setChanCode] = useState("SWIGGY");
  const [chanPrice, setChanPrice] = useState("375");
  const [schedName, setSchedName] = useState("Happy Hour 4PM-7PM");
  const [schedDiscPct, setSchedDiscPct] = useState("20");
  const [vendorName, setVendorName] = useState("");
  const [vendorGstin, setVendorGstin] = useState("");
  const [approvalType, setApprovalType] = useState("POST_KOT_VOID");
  const [approvalAmt, setApprovalAmt] = useState("450");
  const [approvalReason, setApprovalReason] = useState("Guest allergen change after KOT");

  const headers = buildPosAuthHeaders(ownerPin, operatorToken);

  async function refreshAll() {
    setErr("");
    try {
      const [pr, vr, por, ma, prep, tr, pu, gs] = await Promise.all([
        fetch("/api/local-pos/menu/pricing-snapshot", { headers }),
        fetch("/api/local-pos/vendors", { headers }),
        fetch("/api/local-pos/purchase-orders", { headers }),
        fetch("/api/local-pos/margin-alerts", { headers }),
        fetch("/api/local-pos/prep/recipes", { headers }),
        fetch("/api/local-pos/transfers", { headers }),
        fetch("/api/local-pos/owner/pulse", { headers }),
        fetch("/api/local-pos/accounting/gstr1-summary", { headers })
      ]);
      if (pr.ok) {
        const d = await pr.json();
        setCombos(d.combos ?? []);
        setSchedules(d.schedules ?? []);
        setChannelPrices(d.channelPrices ?? []);
      }
      if (vr.ok) setVendors(await vr.json());
      if (por.ok) setPos(await por.json());
      if (ma.ok) setMarginAlerts(await ma.json());
      if (prep.ok) setPrepRecipes(await prep.json());
      if (tr.ok) setTransfers(await tr.json());
      if (pu.ok) {
        const pd = await pu.json();
        setPulse(pd.pulse ?? null);
        setApprovals(pd.approvalRequests ?? []);
      }
      if (gs.ok) setGstr1(await gs.json());
    } catch (e) {
      setErr(e instanceof Error ? e.message : "Failed to load Phase 2 data.");
    }
  }

  useEffect(() => {
    if (!chanItemId && menuItems.length > 0) setChanItemId(menuItems[0].itemId);
    void refreshAll();
  }, [menuItems.length]);

  async function handleCreateCombo(e: FormEvent) {
    e.preventDefault();
    setMsg(""); setErr("");
    const firstId = chanItemId || menuItems[0]?.itemId;
    if (!firstId) { setErr("Add at least 1 menu item first."); return; }
    const r = await fetch("/api/local-pos/menu/combos", {
      method: "POST",
      headers,
      body: JSON.stringify({
        comboName,
        sellPriceMinor: Math.round(Number(comboPrice || 0) * 100),
        groups: [{ groupName: "Main Curry / Selection", minSelect: 1, maxSelect: 1, options: [{ itemId: firstId, extraPriceMinor: 0 }] }]
      })
    });
    const d = await r.json();
    if (!r.ok) { setErr(d.message || d.code || "Failed"); return; }
    setMsg(`Combo "${comboName}" saved!`);
    await refreshAll();
  }

  async function handleSaveChannelPrice(e: FormEvent) {
    e.preventDefault();
    if (!chanItemId) return;
    const r = await fetch("/api/local-pos/menu/channel-price", {
      method: "POST",
      headers,
      body: JSON.stringify({
        itemId: chanItemId,
        channelCode: chanCode,
        priceMinor: Math.round(Number(chanPrice || 0) * 100),
        isAvailable: true
      })
    });
    if (r.ok) {
      setMsg(`Saved ${chanCode} price override!`);
      await refreshAll();
    }
  }

  async function handleCreateSchedule(e: FormEvent) {
    e.preventDefault();
    const r = await fetch("/api/local-pos/menu/schedules", {
      method: "POST",
      headers,
      body: JSON.stringify({
        name: schedName,
        startTime: "16:00:00",
        endTime: "19:00:00",
        activeDaysMask: 127,
        promoDiscountBps: Math.round(Number(schedDiscPct || 0) * 100),
        targetItemIds: null
      })
    });
    if (r.ok) {
      setMsg(`Schedule "${schedName}" activated!`);
      await refreshAll();
    }
  }

  async function handleAddVendor(e: FormEvent) {
    e.preventDefault();
    const r = await fetch("/api/local-pos/vendors", {
      method: "POST",
      headers,
      body: JSON.stringify({ name: vendorName, taxGstin: vendorGstin || null, paymentTermsDays: 15 })
    });
    if (r.ok) {
      setVendorName(""); setVendorGstin("");
      setMsg("Supplier vendor added!");
      await refreshAll();
    }
  }

  async function handleConvertDraftPos() {
    if (vendors.length === 0) { setErr("Create at least 1 supplier vendor first."); return; }
    const r = await fetch("/api/local-pos/purchase-orders/convert-drafts", {
      method: "POST",
      headers,
      body: JSON.stringify({ vendorId: vendors[0].vendorId })
    });
    const d = await r.json();
    setMsg(d.converted ? `Converted draft PO -> ${d.po.poNumber}` : d.message);
    await refreshAll();
  }

  async function handleCreateRemoteApproval(e: FormEvent) {
    e.preventDefault();
    const r = await fetch("/api/local-pos/owner/remote-approvals", {
      method: "POST",
      headers,
      body: JSON.stringify({
        requestType: approvalType,
        permissionCode: approvalType === "HIGH_DISCOUNT" ? "pos.discount.high" : "pos.void.post_kot",
        amountMinor: Math.round(Number(approvalAmt || 0) * 100),
        discountBps: approvalType === "HIGH_DISCOUNT" ? 3000 : 0,
        reason: approvalReason
      })
    });
    if (r.ok) {
      setMsg("Remote Override Approval request pushed to Owner!");
      await refreshAll();
    }
  }

  async function handleResolveApproval(approvalId: string, approve: boolean) {
    const r = await fetch(`/api/local-pos/owner/remote-approvals/${approvalId}/resolve`, {
      method: "POST",
      headers,
      body: JSON.stringify({ approve })
    });
    const d = await r.json();
    if (!r.ok) { setErr(d.message || "Only Manager/Owner can resolve."); return; }
    setMsg(approve ? `Approved 60s signed ticket: ${d.signedOverrideToken}` : "Request rejected & audited.");
    await refreshAll();
  }

  return (
    <div style={{ display: "grid", gap: 16 }}>
      {err && <div className="pnc-toast pnc-toast-danger">{err}</div>}
      {msg && <div className="pnc-toast">{msg}</div>}

      {/* #12 Owner Live Pulse & 1-Tap Remote Approvals */}
      <section className="pnc-card">
        <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", flexWrap: "wrap", gap: 8 }}>
          <h3 style={{ margin: 0 }}>Owner Mobile Pulse &amp; 1-Tap Remote Approvals</h3>
          <button type="button" className="pnc-btn" onClick={() => void refreshAll()}>Refresh Pulse</button>
        </div>
        {pulse && (
          <div className="pnc-kpi-grid" style={{ marginTop: 10 }}>
            <div className="pnc-kpi"><div className="pnc-kpi-label">Gross Sales Today</div><div className="pnc-kpi-value">INR {formatMoneyMajor(pulse.grossSalesMinor)}</div></div>
            <div className="pnc-kpi"><div className="pnc-kpi-label">Shift Cash Variance</div><div className="pnc-kpi-value">INR {formatMoneyMajor(pulse.maxShiftVarianceAbsMinor)}</div></div>
            <div className="pnc-kpi"><div className="pnc-kpi-label">Post-KOT Voids &amp; Refunds</div><div className="pnc-kpi-value">{pulse.postKotVoidAndRefundEvents}</div></div>
            <div className="pnc-kpi"><div className="pnc-kpi-label">Margin Alerts / Pending Approvals</div><div className="pnc-kpi-value">{pulse.openDishMarginAlerts} / {pulse.pendingRemoteApprovals}</div></div>
          </div>
        )}

        <form onSubmit={handleCreateRemoteApproval} style={{ display: "flex", gap: 8, flexWrap: "wrap", marginTop: 12 }}>
          <select className="pnc-select" style={{ maxWidth: 185 }} value={approvalType} onChange={(e) => setApprovalType(e.target.value)}>
            <option value="POST_KOT_VOID">Post-KOT Void Request</option>
            <option value="HIGH_DISCOUNT">High Discount (&gt;cap)</option>
            <option value="CREDIT_NOTE">Credit Note Refund</option>
          </select>
          <input className="pnc-input" style={{ maxWidth: 110 }} type="number" value={approvalAmt} onChange={(e) => setApprovalAmt(e.target.value)} placeholder="Amt (INR)" />
          <input className="pnc-input" style={{ flex: 1, minWidth: 200 }} value={approvalReason} onChange={(e) => setApprovalReason(e.target.value)} placeholder="Mandatory override reason" required />
          <button type="submit" className="pnc-btn pnc-btn-accent">Request Owner Approval</button>
        </form>

        {approvals.length > 0 && (
          <table className="pnc-table" style={{ marginTop: 10 }}>
            <thead><tr><th>Type</th><th>Staff</th><th>Amount</th><th>Reason</th><th>Status / Signed Ticket</th><th>Action</th></tr></thead>
            <tbody>
              {approvals.slice(0, 6).map((a) => (
                <tr key={a.approvalId}>
                  <td><strong>{a.requestType}</strong></td>
                  <td>{a.requestedByName}</td>
                  <td>INR {formatMoneyMajor(a.requestedAmountMinor)}</td>
                  <td>{a.reason}</td>
                  <td><code>{a.status}{a.signedOverrideToken ? ` (${a.signedOverrideToken})` : ""}</code></td>
                  <td>
                    {a.status === "PENDING" && (
                      <div style={{ display: "flex", gap: 6 }}>
                        <button type="button" className="pnc-btn pnc-btn-accent" onClick={() => void handleResolveApproval(a.approvalId, true)}>Approve</button>
                        <button type="button" className="pnc-btn" onClick={() => void handleResolveApproval(a.approvalId, false)}>Reject</button>
                      </div>
                    )}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </section>

      {/* #11 1-Click Accounting & GST Bridge */}
      <section className="pnc-card">
        <h3 style={{ marginTop: 0 }}>1-Click Accounting &amp; GST Bridge (TallyPrime, Zoho Books, GSTR-1)</h3>
        <div style={{ display: "flex", gap: 10, flexWrap: "wrap", alignItems: "center" }}>
          <a className="pnc-btn pnc-btn-accent" href={`/api/local-pos/accounting/tally-xml`} target="_blank" rel="noreferrer">Download TallyPrime XML</a>
          <a className="pnc-btn pnc-btn-accent" href={`/api/local-pos/accounting/zoho-csv`} target="_blank" rel="noreferrer">Download Zoho Books CSV</a>
          {gstr1 && (
            <span className="pnc-badge pnc-badge-active">
              GSTR-1 Ready &bull; B2B: {Array.isArray(gstr1.b2bSection4A) ? gstr1.b2bSection4A.length : 0} &bull; B2CS Minor: {String(gstr1.b2cSmallTaxableMinor ?? 0)}
            </span>
          )}
        </div>
      </section>

      {/* #6 Menu Pricing Depth */}
      <section className="pnc-card">
        <h3 style={{ marginTop: 0 }}>Menu Pricing Depth: Combos / Thalis, Happy Hours &amp; Channel Prices</h3>
        <div style={{ display: "grid", gap: 10 }}>
          <form onSubmit={handleCreateCombo} style={{ display: "flex", gap: 8, flexWrap: "wrap" }}>
            <input className="pnc-input" style={{ flex: 1, minWidth: 180 }} value={comboName} onChange={(e) => setComboName(e.target.value)} placeholder="Combo/Thali name" required />
            <input className="pnc-input" style={{ maxWidth: 110 }} type="number" value={comboPrice} onChange={(e) => setComboPrice(e.target.value)} placeholder="INR Price" required />
            <button type="submit" className="pnc-btn pnc-btn-accent">+ Create Combo</button>
          </form>

          <form onSubmit={handleSaveChannelPrice} style={{ display: "flex", gap: 8, flexWrap: "wrap" }}>
            <select className="pnc-select" style={{ flex: 1, minWidth: 180 }} value={chanItemId} onChange={(e) => setChanItemId(e.target.value)}>
              {menuItems.map((m) => <option key={m.itemId} value={m.itemId}>{m.name} (Base INR {formatMoneyMajor(m.unitPriceMinor)})</option>)}
            </select>
            <select className="pnc-select" style={{ maxWidth: 150 }} value={chanCode} onChange={(e) => setChanCode(e.target.value)}>
              {["DINE_IN", "TAKEAWAY", "SWIGGY", "ZOMATO", "ONDC", "UBER_EATS", "DOORDASH", "DIRECT_WEB"].map((c) => (
                <option key={c} value={c}>{c}</option>
              ))}
            </select>
            <input className="pnc-input" style={{ maxWidth: 110 }} type="number" value={chanPrice} onChange={(e) => setChanPrice(e.target.value)} placeholder="INR" required />
            <button type="submit" className="pnc-btn">Set Channel Price</button>
          </form>

          <form onSubmit={handleCreateSchedule} style={{ display: "flex", gap: 8, flexWrap: "wrap" }}>
            <input className="pnc-input" style={{ flex: 1, minWidth: 180 }} value={schedName} onChange={(e) => setSchedName(e.target.value)} placeholder="Schedule / Happy Hour" required />
            <input className="pnc-input" style={{ maxWidth: 110 }} type="number" value={schedDiscPct} onChange={(e) => setSchedDiscPct(e.target.value)} placeholder="Promo %" />
            <button type="submit" className="pnc-btn">Add Schedule Window</button>
          </form>
        </div>

        <p style={{ fontSize: 12, color: "var(--pnc-text-muted)", marginBottom: 0 }}>
          Active Combos: {combos.length} &bull; Happy-Hour Schedules: {schedules.length} &bull; Channel Overrides: {channelPrices.length}
        </p>
      </section>

      {/* #7-#10 Procurement, Margin Alerts, Sub-Recipes, Transfers */}
      <section className="pnc-card">
        <h3 style={{ marginTop: 0 }}>Suppliers, POs, GRN Margin Alerts, Prep Sub-Recipes &amp; Inter-Outlet Transfers</h3>
        <form onSubmit={handleAddVendor} style={{ display: "flex", gap: 8, flexWrap: "wrap", marginBottom: 10 }}>
          <input className="pnc-input" style={{ flex: 1, minWidth: 180 }} value={vendorName} onChange={(e) => setVendorName(e.target.value)} placeholder="Supplier Vendor Name" required />
          <input className="pnc-input" style={{ maxWidth: 190 }} value={vendorGstin} onChange={(e) => setVendorGstin(e.target.value)} placeholder="Vendor GSTIN (optional)" />
          <button type="submit" className="pnc-btn pnc-btn-accent">+ Add Vendor</button>
          <button type="button" className="pnc-btn" onClick={() => void handleConvertDraftPos()}>Auto-Convert Low-Stock POs</button>
        </form>
        <div style={{ display: "flex", gap: 12, flexWrap: "wrap", fontSize: 13 }}>
          <span><strong>Vendors:</strong> {vendors.length}</span>
          <span><strong>Purchase Orders:</strong> {pos.length}</span>
          <span><strong>Dish Margin Alerts:</strong> <span style={{ color: marginAlerts.length ? "var(--pnc-danger)" : "inherit" }}>{marginAlerts.length}</span></span>
          <span><strong>Prep Sub-Recipes:</strong> {prepRecipes.length}</span>
          <span><strong>Inter-Outlet Transfers:</strong> {transfers.length}</span>
        </div>
      </section>
    </div>
  );
}
