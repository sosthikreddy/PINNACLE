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
import { buildPosAuthHeaders, type StaffOperatorSummary } from "./types";

interface Props {
  ownerPin: string;
  operatorToken?: string;
}

interface ExecutiveSummaryPayload {
  pulse: {
    grossInvoicedMinor: number;
    creditNotesMinor: number;
    netSalesMinor: number;
    taxTotalMinor: number;
    priorDayKhataCollectedMinor: number;
    invoiceCount: number;
  };
  menuEngineering: Array<{
    itemName: string;
    unitsSold: number;
    unitContributionMinor?: number;
    unitContributionMarginMinor?: number;
    totalContributionMinor: number;
    modifierAttachRate: number;
    quadrant: string | number;
    simulatedPriceIncreaseAnnualizedLiftMinor?: number;
    simulatedPriceIncreaseLiftMinor?: number;
    simulatedMarginLiftMinor?: number;
  }>;
  forecast: {
    generatedFromDate: string;
    executedOfflineZeroPii: boolean;
    prepPlan: Array<{ itemName: string; forecastDate: string; predictedUnits: number }>;
    suggestedPurchaseOrders: Array<{ ingredientName: string; unit: string; predicted7DayNeed: number; onHandQty: number; suggestedOrderQty: number }>;
    staffingPlan: Array<{ forecastDate: string; predictedCovers: number; recommendedFloorStaff: number; recommendedKitchenStaff: number }>;
  };
  anomalies: Array<{ anomalyId: string; anomalyType: string; severity: string; summary: string; detectedAtUtc: string }>;
  riderSettlements: Array<{ settlementId: string; riderUserId: string; expectedCodMinor: number; collectedCodMinor: number; varianceMinor: number; settledAtUtc: string }>;
  tipDistributions: Array<{ distributionId: string; totalPoolMinor: number; distributedAtUtc: string }>;
}

export function PosReportsAndAnalyticsPanel({ ownerPin, operatorToken }: Props) {
  const [data, setData] = useState<ExecutiveSummaryPayload | null>(null);
  const [operators, setOperators] = useState<StaffOperatorSummary[]>([]);
  const [tipRupees, setTipRupees] = useState("1500");
  const [riderExpectedRupees, setRiderExpectedRupees] = useState("2400");
  const [riderCollectedRupees, setRiderCollectedRupees] = useState("2400");
  const [riderUserId, setRiderUserId] = useState("");
  const [loading, setLoading] = useState(true);
  const [msg, setMsg] = useState("");
  const [err, setErr] = useState("");

  const headers = buildPosAuthHeaders(ownerPin, operatorToken);

  async function refreshAll() {
    setErr("");
    setLoading(true);
    try {
      const [repR, opR] = await Promise.all([
        fetch("/api/local-pos/reports/executive-summary", { headers }),
        fetch("/api/local-pos/staff/operators", { headers })
      ]);
      if (!repR.ok) {
        const d = await repR.json().catch(() => ({}));
        throw new Error(d.message || d.code || "Could not load executive report.");
      }
      setData(await repR.json());
      if (opR.ok) {
        const ops = (await opR.json()) as StaffOperatorSummary[];
        setOperators(ops);
        if (ops.length > 0 && !riderUserId) setRiderUserId(ops[0].userId);
      }
    } catch (ex) {
      setErr(ex instanceof Error ? ex.message : String(ex));
    } finally {
      setLoading(false);
    }
  }

  useEffect(() => {
    void refreshAll();
  }, [ownerPin, operatorToken]);

  async function handleTipPool(e: FormEvent) {
    e.preventDefault();
    setMsg(""); setErr("");
    const totalMinor = Math.round(Number(tipRupees || "0") * 100);
    const activeOps = operators.filter((o) => o.isActive);
    const participants = (activeOps.length > 0 ? activeOps : [{ userId: "11111111-1111-7111-8111-111111111111" }])
      .map((o) => ({ employeeUserId: o.userId, weightUnits: 1 }));
    const r = await fetch("/api/local-pos/reports/tip-pool", {
      method: "POST",
      headers,
      body: JSON.stringify({ totalTipPoolMinor: totalMinor, participants })
    });
    const d = await r.json().catch(() => ({}));
    if (!r.ok) { setErr(d.message || d.code || "Tip pool allocation failed."); return; }
    setMsg(`Allocated 100% of ${formatRsFromMinor(totalMinor)} across ${participants.length} staff member(s) cleanly!`);
    await refreshAll();
  }

  async function handleRiderCod(e: FormEvent) {
    e.preventDefault();
    setMsg(""); setErr("");
    const r = await fetch("/api/local-pos/reports/rider-cod", {
      method: "POST",
      headers,
      body: JSON.stringify({
        riderUserId: riderUserId || "00000000-0000-0000-0000-000000000000",
        expectedCodMinor: Math.round(Number(riderExpectedRupees || "0") * 100),
        collectedCodMinor: Math.round(Number(riderCollectedRupees || "0") * 100)
      })
    });
    const d = await r.json().catch(() => ({}));
    if (!r.ok) { setErr(d.message || d.code || "Rider COD settlement failed."); return; }
    setMsg(`Recorded Rider COD Settlement • Variance: ${formatRsFromMinor(d.varianceMinor ?? 0)}`);
    await refreshAll();
  }

  async function handleScanAnomalies() {
    setMsg(""); setErr("");
    const r = await fetch("/api/local-pos/reports/scan-anomalies", { method: "POST", headers });
    const d = await r.json().catch(() => ({}));
    if (!r.ok) { setErr(d.message || d.code || "Anomaly scan failed."); return; }
    setMsg(`Loss Prevention Scan complete • Detected ${d.count ?? 0} anomaly alert(s).`);
    await refreshAll();
  }

  if (loading && !data) {
    return <div className="pnc-card">Loading live PostgreSQL reports &amp; 7-day forecast...</div>;
  }

  const pulse = data?.pulse;

  return (
    <div style={{ display: "grid", gap: 16 }}>
      {err && <div className="pnc-toast pnc-toast-danger">{err}</div>}
      {msg && <div className="pnc-toast">{msg}</div>}

      <section className="pnc-card">
        <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", flexWrap: "wrap", gap: 10, marginBottom: 14 }}>
          <div>
            <h2 style={{ margin: 0, fontSize: 20 }}>Smart Reporting, Loss Prevention &amp; Offline 7-Day AI Forecast</h2>
            <small style={{ color: "var(--pnc-text-muted)" }}>
              Source: <strong>LOCAL_LIVE PostgreSQL</strong> &bull; Zero-PII EWMA Forecast &bull; Exact 100% Tip Pool Conservation
            </small>
          </div>
          <div style={{ display: "flex", gap: 8 }}>
            <button type="button" className="pnc-btn pnc-btn-sm pnc-btn-accent" onClick={() => void handleScanAnomalies()}>
              Run Anomaly Audit
            </button>
            <button type="button" className="pnc-btn pnc-btn-sm" onClick={() => void refreshAll()}>
              Refresh
            </button>
          </div>
        </div>

        <div className="pnc-grid-4">
          <div className="pnc-kpi">
            <div className="pnc-kpi-label">Gross Invoiced ({pulse?.invoiceCount ?? 0} bills)</div>
            <div className="pnc-kpi-value">{formatRsFromMinor(pulse?.grossInvoicedMinor ?? 0)}</div>
          </div>
          <div className="pnc-kpi">
            <div className="pnc-kpi-label">Net Sales (After Credit Notes)</div>
            <div className="pnc-kpi-value" style={{ color: "var(--pnc-emerald)" }}>{formatRsFromMinor(pulse?.netSalesMinor ?? 0)}</div>
          </div>
          <div className="pnc-kpi">
            <div className="pnc-kpi-label">GST Tax Collected</div>
            <div className="pnc-kpi-value">{formatRsFromMinor(pulse?.taxTotalMinor ?? 0)}</div>
          </div>
          <div className="pnc-kpi">
            <div className="pnc-kpi-label">Credit Notes / Khata Collected</div>
            <div className="pnc-kpi-value" style={{ fontSize: 16 }}>
              {formatRsFromMinor(pulse?.creditNotesMinor ?? 0)} / {formatRsFromMinor(pulse?.priorDayKhataCollectedMinor ?? 0)}
            </div>
          </div>
        </div>
      </section>

      <div className="pnc-grid-2">
        <section className="pnc-card">
          <h3 style={{ marginTop: 0 }}>Exact Tip Pool Distribution ({data?.tipDistributions.length ?? 0} runs)</h3>
          <form onSubmit={handleTipPool} style={{ display: "flex", gap: 8, flexWrap: "wrap", marginBottom: 10 }}>
            <input className="pnc-input pnc-input-sm" style={{ flex: 1 }} type="number" step="1" min="1" value={tipRupees} onChange={(e) => setTipRupees(e.target.value)} placeholder="Total Tip Pool ₹" required />
            <button type="submit" className="pnc-btn pnc-btn-sm pnc-btn-emerald">Distribute 100% Equal Shares</button>
          </form>
          <small style={{ color: "var(--pnc-text-muted)" }}>
            Allocates exact paise across {Math.max(1, operators.filter((o) => o.isActive).length)} active staff without rounding leakage.
          </small>
        </section>

        <section className="pnc-card">
          <h3 style={{ marginTop: 0 }}>Rider COD Cash Handover ({data?.riderSettlements.length ?? 0})</h3>
          <form onSubmit={handleRiderCod} style={{ display: "grid", gridTemplateColumns: "1fr 1fr 1fr auto", gap: 6 }}>
            <select className="pnc-select pnc-select-sm" value={riderUserId} onChange={(e) => setRiderUserId(e.target.value)}>
              <option value="">Owner / Default Rider</option>
              {operators.map((o) => <option key={o.userId} value={o.userId}>{o.fullName}</option>)}
            </select>
            <input className="pnc-input pnc-input-sm" type="number" value={riderExpectedRupees} onChange={(e) => setRiderExpectedRupees(e.target.value)} placeholder="Expected ₹" required />
            <input className="pnc-input pnc-input-sm" type="number" value={riderCollectedRupees} onChange={(e) => setRiderCollectedRupees(e.target.value)} placeholder="Cash ₹" required />
            <button type="submit" className="pnc-btn pnc-btn-sm pnc-btn-primary">Settle COD</button>
          </form>
        </section>
      </div>

      {/* Menu Engineering Matrix + Loss Prevention */}
      <div className="pnc-grid-2">
        <section className="pnc-card">
          <h3 style={{ marginTop: 0 }}>Kasavana-Smith Menu Engineering</h3>
          <div className="pnc-table-wrap">
            <table className="pnc-table">
              <thead><tr><th>Dish</th><th>Sold</th><th>Margin/Unit</th><th>Quadrant</th></tr></thead>
              <tbody>
                {(data?.menuEngineering ?? []).slice(0, 10).map((m) => {
                  const qMap = ["Star", "Plowhorse", "Puzzle", "Dog"];
                  const qLabel = typeof m.quadrant === "number" ? (qMap[m.quadrant] ?? String(m.quadrant)) : m.quadrant;
                  const unitMarginMinor = m.unitContributionMinor ?? m.unitContributionMarginMinor ?? 0;
                  return (
                    <tr key={m.itemName}>
                      <td><strong>{m.itemName}</strong></td>
                      <td className="pnc-mono">{m.unitsSold}</td>
                      <td className="pnc-mono">{formatRsFromMinor(unitMarginMinor)}</td>
                      <td><span className={`pnc-badge ${qLabel === "Star" ? "pnc-badge-emerald" : qLabel === "Dog" ? "pnc-badge-danger" : "pnc-badge-gold"}`}>{qLabel}</span></td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>
        </section>

        <section className="pnc-card">
          <h3 style={{ marginTop: 0 }}>Loss Prevention &amp; Anomaly Alerts ({data?.anomalies.length ?? 0})</h3>
          {(data?.anomalies.length ?? 0) === 0 ? (
            <p style={{ margin: 0, color: "var(--pnc-text-muted)" }}>No cash variance, COD shortfall, or refund spike anomalies detected.</p>
          ) : (
            <div style={{ display: "grid", gap: 8 }}>
              {data!.anomalies.slice(0, 6).map((a) => (
                <div key={a.anomalyId} style={{ padding: 10, borderRadius: 8, border: "1px solid var(--pnc-border)", fontSize: 12.5 }}>
                  <div style={{ display: "flex", justifyContent: "space-between", marginBottom: 4 }}>
                    <strong>{a.anomalyType}</strong>
                    <span className={`pnc-badge ${a.severity === "HIGH" ? "pnc-badge-danger" : "pnc-badge-gold"}`}>{a.severity}</span>
                  </div>
                  <div style={{ color: "var(--pnc-text-muted)" }}>{a.summary}</div>
                </div>
              ))}
            </div>
          )}
        </section>
      </div>

      {/* 7-Day Zero-PII Forecasting */}
      <section className="pnc-card">
        <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", flexWrap: "wrap", gap: 8, marginBottom: 10 }}>
          <div>
            <h3 style={{ margin: 0 }}>Offline 7-Day Prep, BOM Suggested POs &amp; Staffing Forecast</h3>
            <small style={{ color: "var(--pnc-text-muted)" }}>Computed 100% on-premise with EWMA + Day-of-Week seasonality (Zero cloud PII transfer)</small>
          </div>
          <span className="pnc-badge pnc-badge-emerald">{data?.forecast.executedOfflineZeroPii ? "OFFLINE ZERO-PII" : "ACTIVE"}</span>
        </div>

        <div className="pnc-grid-2">
          <div className="pnc-table-wrap">
            <table className="pnc-table">
              <thead><tr><th>Date</th><th>Predicted Covers</th><th>Floor Staff</th><th>Kitchen Staff</th></tr></thead>
              <tbody>
                {(data?.forecast.staffingPlan ?? []).map((s) => (
                  <tr key={s.forecastDate}>
                    <td className="pnc-mono">{s.forecastDate}</td>
                    <td className="pnc-mono">{s.predictedCovers}</td>
                    <td className="pnc-mono">{s.recommendedFloorStaff}</td>
                    <td className="pnc-mono">{s.recommendedKitchenStaff}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>

          <div className="pnc-table-wrap">
            <table className="pnc-table">
              <thead><tr><th>Ingredient</th><th>7d Need</th><th>On Hand</th><th>Suggested Order</th></tr></thead>
              <tbody>
                {(data?.forecast.suggestedPurchaseOrders ?? []).length === 0 ? (
                  <tr><td colSpan={4} style={{ color: "var(--pnc-text-muted)" }}>Add stock ingredients in Inventory &amp; POs to compute suggested purchase quantities.</td></tr>
                ) : (
                  (data?.forecast.suggestedPurchaseOrders ?? []).map((po) => (
                    <tr key={po.ingredientName}>
                      <td><strong>{po.ingredientName}</strong></td>
                      <td className="pnc-mono">{po.predicted7DayNeed} {po.unit}</td>
                      <td className="pnc-mono">{po.onHandQty} {po.unit}</td>
                      <td className="pnc-mono" style={{ color: po.suggestedOrderQty > 0 ? "var(--pnc-danger)" : "var(--pnc-emerald)", fontWeight: 700 }}>
                        {po.suggestedOrderQty} {po.unit}
                      </td>
                    </tr>
                  ))
                )}
              </tbody>
            </table>
          </div>
        </div>
      </section>
    </div>
  );
}
