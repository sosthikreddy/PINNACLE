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
import { buildPosAuthHeaders, type OutletMenuItem } from "./types";

interface Props {
  ownerPin: string;
  operatorToken?: string;
  menuItems: OutletMenuItem[];
}

interface AggregatorSetting {
  aggregatorId: string;
  isEnabled: boolean;
  commissionRateBps: number;
  busyModeUntilUtc?: string | null;
}

interface AggregatorOrder {
  aggOrderId: string;
  aggregatorId: string;
  externalOrderId: string;
  status: string;
  riderPickupOtp: string;
  grossTotalMinor: number;
  expectedNetPayoutMinor: number;
}

interface CrmCustomer {
  customerId: string;
  maskedName: string;
  maskedPhone: string;
  maskedEmail?: string | null;
  loyaltyTierId: string;
  pointsBalance: number;
  visitCount: number;
  isAnonymized: boolean;
}

interface PromoRule {
  promotionId: string;
  name: string;
  triggerType: string;
  couponCode?: string | null;
  discountBps: number;
  flatDiscountMinor: number;
  minBillSubtotalMinor: number;
  maxDiscountCapMinor: number;
  isActive: boolean;
}

export function PosAggregatorsCrmPanel({ ownerPin, operatorToken, menuItems }: Props) {
  const [aggSettings, setAggSettings] = useState<AggregatorSetting[]>([]);
  const [aggOrders, setAggOrders] = useState<AggregatorOrder[]>([]);
  const [skuMappings, setSkuMappings] = useState<Array<{ externalSkuId: string; aggregatorId: string; internalMenuItemId: string }>>([]);
  const [otpOrderId, setOtpOrderId] = useState("");
  const [otpInput, setOtpInput] = useState("");
  const [simAgg, setSimAgg] = useState("SWIGGY");
  const [simExtSku, setSimExtSku] = useState("PAN-01");
  const [mapExtSku, setMapExtSku] = useState("PAN-01");
  const [mapMenuItemId, setMapMenuItemId] = useState("");

  // CRM & Loyalty
  const [crmCustomers, setCrmCustomers] = useState<CrmCustomer[]>([]);
  const [crmSearchPhone, setCrmSearchPhone] = useState("");
  const [newCustName, setNewCustName] = useState("");
  const [newCustPhone, setNewCustPhone] = useState("");
  const [newCustEmail, setNewCustEmail] = useState("");

  // Promotions
  const [promos, setPromos] = useState<PromoRule[]>([]);
  const [promoName, setPromoName] = useState("");
  const [promoCode, setPromoCode] = useState("");
  const [promoPct, setPromoPct] = useState("15");

  const [msg, setMsg] = useState("");
  const [err, setErr] = useState("");

  const headers = buildPosAuthHeaders(ownerPin, operatorToken);

  async function refreshAll() {
    setErr("");
    try {
      const [aggR, crmR, prR] = await Promise.all([
        fetch("/api/local-pos/aggregators/overview", { headers }),
        fetch("/api/local-pos/crm/lookup", { headers }),
        fetch("/api/local-pos/promotions", { headers })
      ]);
      if (aggR.ok) {
        const aj = await aggR.json();
        setAggSettings(aj.settings ?? []);
        setAggOrders(aj.orders ?? []);
        setSkuMappings(aj.skuMappings ?? []);
      }
      if (crmR.ok) {
        const cj = await crmR.json();
        setCrmCustomers(cj.customers ?? []);
      }
      if (prR.ok) {
        setPromos(await prR.json());
      }
      if (!mapMenuItemId && menuItems.length > 0) setMapMenuItemId(menuItems[0].itemId);
    } catch {
      setErr("Could not reach Aggregator / CRM services.");
    }
  }

  useEffect(() => {
    void refreshAll();
  }, [ownerPin, operatorToken, menuItems.length]);

  async function handleToggleAgg(aggId: string, enable: boolean) {
    setMsg(""); setErr("");
    const r = await fetch("/api/local-pos/aggregators/config", {
      method: "POST",
      headers,
      body: JSON.stringify({ aggregatorId: aggId, enable, commissionRateBps: 2200 })
    });
    const d = await r.json().catch(() => ({}));
    if (!r.ok) { setErr(d.message || d.code || "Aggregator update failed."); return; }
    setMsg(`${aggId} ${enable ? "ENABLED" : "DISABLED"} cleanly.`);
    await refreshAll();
  }

  async function handleBusyMode(aggId: string, busy: boolean) {
    setMsg(""); setErr("");
    const r = await fetch("/api/local-pos/aggregators/busy-mode", {
      method: "POST",
      headers,
      body: JSON.stringify({ aggregatorId: aggId, busyEnabled: busy, durationMinutes: 30 })
    });
    if (!r.ok) { const d = await r.json().catch(() => ({})); setErr(d.message || d.code || "Busy mode failed."); return; }
    setMsg(`${aggId} Busy Mode turned ${busy ? "ON (30m)" : "OFF"}.`);
    await refreshAll();
  }

  async function handleSimulateOrder() {
    setMsg(""); setErr("");
    await fetch("/api/local-pos/aggregators/config", {
      method: "POST",
      headers,
      body: JSON.stringify({ aggregatorId: simAgg, enable: true, commissionRateBps: 2200 })
    });
    const first = menuItems[0];
    const r = await fetch("/api/local-pos/aggregators/simulate-order", {
      method: "POST",
      headers,
      body: JSON.stringify({
        aggregatorId: simAgg,
        externalOrderId: `${simAgg}-${Math.floor(Math.random() * 9000 + 1000)}`,
        riderOtp: "4821",
        itemName: first?.name ?? "Smoked Paneer Tikka",
        externalSkuId: simExtSku.trim() || "PAN-01",
        quantity: 1,
        unitPriceMinor: first?.unitPriceMinor ?? 34500
      })
    });
    const d = await r.json().catch(() => ({}));
    if (!r.ok && !d.statusCode) { setErr(d.message || d.code || "Simulation failed."); return; }
    setMsg(`Ingested ${simAgg} webhook order -> ${d.statusCode || (d.isQuarantinedForSkuMapping ? "NEEDS_SKU_MAPPING" : "ACCEPTED")}`);
    await refreshAll();
  }

  async function handleMapSku(e: FormEvent) {
    e.preventDefault();
    if (!mapMenuItemId) return;
    const r = await fetch("/api/local-pos/aggregators/sku-map", {
      method: "POST",
      headers,
      body: JSON.stringify({ aggregatorId: simAgg, externalSkuId: mapExtSku.trim(), menuItemId: mapMenuItemId })
    });
    if (r.ok) { setMsg(`Mapped ${simAgg} SKU '${mapExtSku}' cleanly!`); await refreshAll(); }
  }

  async function handleVerifyOtp(e: FormEvent) {
    e.preventDefault();
    const r = await fetch("/api/local-pos/aggregators/verify-rider-otp", {
      method: "POST",
      headers,
      body: JSON.stringify({ externalOrderId: otpOrderId.trim(), providedOtp: otpInput.trim() })
    });
    const d = await r.json().catch(() => ({}));
    if (r.ok && d.verified) setMsg(`Rider OTP ${otpInput} VERIFIED for ${otpOrderId}! Handover approved.`);
    else setErr("Rider OTP mismatch for that External Order ID.");
  }

  async function handleAddCustomer(e: FormEvent) {
    e.preventDefault();
    setMsg(""); setErr("");
    const r = await fetch("/api/local-pos/crm/customers", {
      method: "POST",
      headers,
      body: JSON.stringify({ fullName: newCustName.trim(), phone: newCustPhone.trim(), email: newCustEmail.trim() || null })
    });
    const d = await r.json().catch(() => ({}));
    if (!r.ok) { setErr(d.message || d.code || "Customer save failed."); return; }
    setMsg(`Enrolled Customer ${d.maskedName} (${d.maskedPhone}) in AES-256-GCM PII Vault.`);
    setNewCustName(""); setNewCustPhone(""); setNewCustEmail("");
    await refreshAll();
  }

  async function handleSearchCustomer(e: FormEvent) {
    e.preventDefault();
    const q = crmSearchPhone.trim() ? `?phone=${encodeURIComponent(crmSearchPhone.trim())}` : "";
    const r = await fetch(`/api/local-pos/crm/lookup${q}`, { headers });
    if (r.ok) {
      const cj = await r.json();
      setCrmCustomers(cj.customers ?? []);
    }
  }

  async function handleLoyalty(customerId: string, earn: boolean) {
    const url = earn ? "/api/local-pos/crm/loyalty/earn" : "/api/local-pos/crm/loyalty/redeem";
    const r = await fetch(url, {
      method: "POST",
      headers,
      body: JSON.stringify({ customerId, points: earn ? 100 : 50, verificationCode: "COUNTER_PIN" })
    });
    const d = await r.json().catch(() => ({}));
    if (!r.ok) { setErr(d.message || d.code || "Loyalty update failed."); return; }
    setMsg(`${earn ? "+100 pts Earned" : "-50 pts Redeemed"}! Balance: ${d.pointsBalance} pts`);
    await refreshAll();
  }

  async function handleCreatePromo(e: FormEvent) {
    e.preventDefault();
    const r = await fetch("/api/local-pos/promotions", {
      method: "POST",
      headers,
      body: JSON.stringify({
        name: promoName.trim(),
        triggerType: "COUPON_CODE",
        couponCode: promoCode.trim() || null,
        discountBps: Math.round(Number(promoPct || "10") * 100),
        flatDiscountMinor: 0,
        minBillSubtotalMinor: 50000,
        maxDiscountCapMinor: 100000
      })
    });
    if (r.ok) {
      setMsg(`Saved Promotion "${promoName}" (${promoCode || "AUTO"}).`);
      setPromoName(""); setPromoCode("");
      await refreshAll();
    }
  }

  return (
    <div style={{ display: "grid", gap: 16 }}>
      {err && <div className="pnc-toast pnc-toast-danger">{err}</div>}
      {msg && <div className="pnc-toast">{msg}</div>}

      {/* Aggregator Channel Switchboard */}
      <section className="pnc-card">
        <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", flexWrap: "wrap", gap: 10, marginBottom: 12 }}>
          <div>
            <h2 style={{ margin: 0, fontSize: 20 }}>Food Delivery Aggregator Gateway (Swiggy / Zomato / ONDC)</h2>
            <small style={{ color: "var(--pnc-text-muted)" }}>HMAC/Ed25519 verified order ingest, SKU quarantine resolution &amp; Rider Pickup OTP verification.</small>
          </div>
          <div style={{ display: "flex", gap: 6, flexWrap: "wrap" }}>
            <select className="pnc-select pnc-select-sm" style={{ width: 125 }} value={simAgg} onChange={(e) => setSimAgg(e.target.value)}>
              <option value="SWIGGY">SWIGGY</option>
              <option value="ZOMATO">ZOMATO</option>
              <option value="ONDC">ONDC</option>
              <option value="UBER_EATS">UBER_EATS</option>
            </select>
            <input className="pnc-input pnc-input-sm pnc-mono" style={{ width: 110 }} value={simExtSku} onChange={(e) => setSimExtSku(e.target.value)} placeholder="Ext SKU" />
            <button type="button" className="pnc-btn pnc-btn-sm pnc-btn-accent" onClick={() => void handleSimulateOrder()}>Simulate Webhook Order</button>
          </div>
        </div>

        <div className="pnc-grid-4" style={{ marginBottom: 14 }}>
          {["SWIGGY", "ZOMATO", "ONDC", "UBER_EATS"].map((aggId) => {
            const st = aggSettings.find((s) => s.aggregatorId === aggId);
            const isOn = Boolean(st?.isEnabled);
            const isBusy = Boolean(st?.busyModeUntilUtc && new Date(st.busyModeUntilUtc).getTime() > Date.now());
            return (
              <div key={aggId} className="pnc-kpi" style={{ display: "grid", gap: 8 }}>
                <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center" }}>
                  <strong>{aggId}</strong>
                  <span className={`pnc-badge ${isOn ? "pnc-badge-emerald" : ""}`}>{isOn ? "LIVE" : "OFF"}</span>
                </div>
                <div style={{ display: "flex", gap: 6, flexWrap: "wrap" }}>
                  <button type="button" className="pnc-btn pnc-btn-sm" onClick={() => void handleToggleAgg(aggId, !isOn)}>
                    {isOn ? "Disable" : "Enable"}
                  </button>
                  <button type="button" className={`pnc-btn pnc-btn-sm ${isBusy ? "pnc-btn-danger" : ""}`} onClick={() => void handleBusyMode(aggId, !isBusy)}>
                    {isBusy ? "Busy: ON" : "Busy Mode"}
                  </button>
                </div>
              </div>
            );
          })}
        </div>

        <div style={{ display: "flex", gap: 8, flexWrap: "wrap", marginBottom: 12 }}>
          <form onSubmit={handleMapSku} style={{ display: "flex", gap: 6, flexWrap: "wrap", flex: 1 }}>
            <input className="pnc-input pnc-input-sm pnc-mono" style={{ maxWidth: 130 }} value={mapExtSku} onChange={(e) => setMapExtSku(e.target.value)} placeholder="Ext SKU" required />
            <select className="pnc-select pnc-select-sm" style={{ flex: 1, minWidth: 160 }} value={mapMenuItemId} onChange={(e) => setMapMenuItemId(e.target.value)}>
              {menuItems.map((m) => <option key={m.itemId} value={m.itemId}>{m.name} ({m.sku})</option>)}
            </select>
            <button type="submit" className="pnc-btn pnc-btn-sm pnc-btn-primary">Map SKU ({skuMappings.length})</button>
          </form>

          <form onSubmit={handleVerifyOtp} style={{ display: "flex", gap: 6, flexWrap: "wrap" }}>
            <input className="pnc-input pnc-input-sm" style={{ width: 140 }} value={otpOrderId} onChange={(e) => setOtpOrderId(e.target.value)} placeholder="Ext Order ID" required />
            <input className="pnc-input pnc-input-sm pnc-mono" style={{ width: 90 }} value={otpInput} onChange={(e) => setOtpInput(e.target.value)} placeholder="OTP" required />
            <button type="submit" className="pnc-btn pnc-btn-sm pnc-btn-emerald">Verify Rider OTP</button>
          </form>
        </div>

        <div className="pnc-table-wrap">
          <table className="pnc-table">
            <thead><tr><th>Aggregator</th><th>Order ID</th><th>Gross / Net</th><th>Rider OTP</th><th>Status</th><th>Action</th></tr></thead>
            <tbody>
              {aggOrders.length === 0 ? (
                <tr><td colSpan={6} style={{ color: "var(--pnc-text-muted)" }}>No aggregator orders ingested yet. Click &ldquo;Simulate Webhook Order&rdquo; above to test.</td></tr>
              ) : (
                aggOrders.slice(0, 8).map((o) => (
                  <tr key={o.aggOrderId}>
                    <td><strong>{o.aggregatorId}</strong></td>
                    <td className="pnc-mono">{o.externalOrderId}</td>
                    <td className="pnc-mono">{formatRsFromMinor(o.grossTotalMinor)} / {formatRsFromMinor(o.expectedNetPayoutMinor)}</td>
                    <td className="pnc-mono">{o.riderPickupOtp}</td>
                    <td><span className={`pnc-badge ${o.status === "NEEDS_SKU_MAPPING" ? "pnc-badge-danger" : "pnc-badge-emerald"}`}>{o.status}</span></td>
                    <td>
                      {o.status === "NEEDS_SKU_MAPPING" && (
                        <button
                          type="button"
                          className="pnc-btn pnc-btn-sm pnc-btn-emerald"
                          onClick={async () => {
                            await fetch(`/api/local-pos/aggregators/orders/${o.aggOrderId}/resolve`, { method: "POST", headers });
                            await refreshAll();
                          }}
                        >
                          Resolve Quarantine
                        </button>
                      )}
                    </td>
                  </tr>
                ))
              )}
            </tbody>
          </table>
        </div>
      </section>

      {/* CRM, Loyalty & Promotions Split */}
      <div className="pnc-grid-2">
        <section className="pnc-card">
          <h3 style={{ marginTop: 0 }}>Customer CRM, Loyalty &amp; DPDP Consent ({crmCustomers.length})</h3>
          <form onSubmit={handleAddCustomer} style={{ display: "grid", gridTemplateColumns: "1fr 1fr auto", gap: 6, marginBottom: 10 }}>
            <input className="pnc-input pnc-input-sm" value={newCustName} onChange={(e) => setNewCustName(e.target.value)} placeholder="Customer Name" required />
            <input className="pnc-input pnc-input-sm" value={newCustPhone} onChange={(e) => setNewCustPhone(e.target.value)} placeholder="Mobile (+91...)" required />
            <button type="submit" className="pnc-btn pnc-btn-sm pnc-btn-primary">+ Save</button>
          </form>

          <form onSubmit={handleSearchCustomer} style={{ display: "flex", gap: 6, marginBottom: 10 }}>
            <input className="pnc-input pnc-input-sm" value={crmSearchPhone} onChange={(e) => setCrmSearchPhone(e.target.value)} placeholder="Lookup by exact phone..." />
            <button type="submit" className="pnc-btn pnc-btn-sm">Lookup</button>
          </form>

          <div className="pnc-table-wrap">
            <table className="pnc-table">
              <thead><tr><th>Customer</th><th>Tier / Points</th><th>Actions</th></tr></thead>
              <tbody>
                {crmCustomers.slice(0, 6).map((c) => (
                  <tr key={c.customerId}>
                    <td><strong>{c.maskedName}</strong><br /><small className="pnc-mono">{c.maskedPhone}</small></td>
                    <td className="pnc-mono">{c.loyaltyTierId} &bull; <strong>{c.pointsBalance} pts</strong></td>
                    <td>
                      <div style={{ display: "flex", gap: 4, flexWrap: "wrap" }}>
                        <button type="button" className="pnc-btn pnc-btn-sm" onClick={() => void handleLoyalty(c.customerId, true)}>+100</button>
                        <button type="button" className="pnc-btn pnc-btn-sm" onClick={() => void handleLoyalty(c.customerId, false)}>-50</button>
                        <button
                          type="button"
                          className="pnc-btn pnc-btn-sm"
                          onClick={async () => {
                            await fetch("/api/local-pos/crm/consent", {
                              method: "POST",
                              headers,
                              body: JSON.stringify({ customerId: c.customerId, consentType: "DIGITAL_RECEIPT", granted: true })
                            });
                            setMsg("Opted customer into Digital Receipt / WhatsApp notifications (DPDP consent logged).");
                          }}
                        >
                          WA Consent
                        </button>
                        {!c.isAnonymized && (
                          <button
                            type="button"
                            className="pnc-btn pnc-btn-sm pnc-btn-danger"
                            onClick={async () => {
                              await fetch(`/api/local-pos/crm/erase/${c.customerId}`, { method: "POST", headers });
                              setMsg("Customer PII anonymized (DPDP Right-to-Erasure).");
                              await refreshAll();
                            }}
                          >
                            Erase
                          </button>
                        )}
                      </div>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </section>

        <section className="pnc-card">
          <h3 style={{ marginTop: 0 }}>Promotions &amp; Coupon Rules ({promos.length})</h3>
          <form onSubmit={handleCreatePromo} style={{ display: "grid", gridTemplateColumns: "1fr 110px 80px auto", gap: 6, marginBottom: 12 }}>
            <input className="pnc-input pnc-input-sm" value={promoName} onChange={(e) => setPromoName(e.target.value)} placeholder="Promo Name" required />
            <input className="pnc-input pnc-input-sm pnc-mono" value={promoCode} onChange={(e) => setPromoCode(e.target.value)} placeholder="CODE15" />
            <input className="pnc-input pnc-input-sm" type="number" value={promoPct} onChange={(e) => setPromoPct(e.target.value)} placeholder="%" />
            <button type="submit" className="pnc-btn pnc-btn-sm pnc-btn-accent">+ Add</button>
          </form>

          <div className="pnc-table-wrap">
            <table className="pnc-table">
              <thead><tr><th>Name</th><th>Code</th><th>Discount</th><th>Status</th></tr></thead>
              <tbody>
                {promos.length === 0 ? (
                  <tr><td colSpan={4} style={{ color: "var(--pnc-text-muted)" }}>No promotions configured yet. Create a coupon rule above.</td></tr>
                ) : (
                  promos.map((p) => (
                    <tr key={p.promotionId}>
                      <td><strong>{p.name}</strong></td>
                      <td className="pnc-mono">{p.couponCode || p.triggerType}</td>
                      <td className="pnc-mono">{(p.discountBps / 100).toFixed(0)}%</td>
                      <td><span className="pnc-badge pnc-badge-emerald">{p.isActive ? "ACTIVE" : "OFF"}</span></td>
                    </tr>
                  ))
                )}
              </tbody>
            </table>
          </div>
        </section>
      </div>
    </div>
  );
}
