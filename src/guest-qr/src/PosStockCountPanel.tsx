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
import {
  buildPosAuthHeaders,
  formatMoneyMajor,
  type AvtVarianceLine,
  type StockSnapshotItem
} from "./types";

interface Props {
  ownerPin: string;
  operatorToken?: string;
}

export function PosStockCountPanel({ ownerPin, operatorToken }: Props) {
  const [items, setItems] = useState<StockSnapshotItem[]>([]);
  const [counts, setCounts] = useState<Record<string, string>>({});
  const [reasons, setReasons] = useState<Record<string, string>>({});
  const [notes, setNotes] = useState("");
  const [blindMode, setBlindMode] = useState(false);
  const [avtLines, setAvtLines] = useState<AvtVarianceLine[]>([]);
  const [statusMsg, setStatusMsg] = useState("");
  const [errMsg, setErrMsg] = useState("");

  async function loadStockAndAvt() {
    setErrMsg("");
    try {
      const headers = buildPosAuthHeaders(ownerPin, operatorToken);
      const [sResp, aResp] = await Promise.all([
        fetch("/api/local-pos/inventory/stock-items", { headers }),
        fetch("/api/local-pos/inventory/avt-variance", { headers })
      ]);
      if (sResp.ok) {
        const list = (await sResp.json()) as StockSnapshotItem[];
        setItems(list);
      }
      if (aResp.ok) {
        const aj = (await aResp.json()) as { lines?: AvtVarianceLine[] };
        setAvtLines(aj.lines ?? []);
      }
    } catch {
      setErrMsg("Could not load stock snapshot.");
    }
  }

  useEffect(() => {
    void loadStockAndAvt();
  }, [ownerPin, operatorToken]);

  async function submitCount() {
    setErrMsg("");
    setStatusMsg("");
    const lines = items
      .filter((it) => counts[it.stockItemId] !== undefined && counts[it.stockItemId] !== "")
      .map((it) => ({
        stockItemId: it.stockItemId,
        countedQty: Number(counts[it.stockItemId]),
        reason: reasons[it.stockItemId] || "PHYSICAL_COUNT"
      }));

    if (lines.length === 0) {
      setErrMsg("Enter counted physical quantities for at least one SKU.");
      return;
    }

    try {
      const resp = await fetch("/api/local-pos/inventory/physical-counts", {
        method: "POST",
        headers: buildPosAuthHeaders(ownerPin, operatorToken),
        body: JSON.stringify({ notes, lines })
      });
      const json = await resp.json();
      if (!resp.ok) throw new Error(json.message || json.code || "Failed posting physical stock count.");
      setStatusMsg(
        `Posted Physical Count Sheet (${json.itemsCounted} SKUs) • Net Adjustment Impact: INR ${formatMoneyMajor(json.netVarianceCostMinor)}`
      );
      setCounts({});
      setNotes("");
      await loadStockAndAvt();
    } catch (ex) {
      setErrMsg(ex instanceof Error ? ex.message : String(ex));
    }
  }

  return (
    <div style={{ display: "grid", gap: 16 }}>
      {statusMsg && <div className="pnc-toast">{statusMsg}</div>}
      {errMsg && <div className="pnc-toast pnc-toast-danger">{errMsg}</div>}

      <section className="pnc-card">
        <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", flexWrap: "wrap", gap: 10, marginBottom: 12 }}>
          <div>
            <h3 style={{ margin: 0 }}>Physical Stock Count Entry Sheet</h3>
            <small style={{ color: "var(--pnc-text-muted)" }}>
              Commits audited PHYSICAL_AUDIT_ADJ movements feeding Actual vs. Theoretical (AvT) variance.
            </small>
          </div>
          <label style={{ display: "inline-flex", alignItems: "center", gap: 6, fontSize: 13 }}>
            <input type="checkbox" checked={blindMode} onChange={(e) => setBlindMode(e.target.checked)} />
            Blind Count (Hide Theoretical System Stock)
          </label>
        </div>

        <table className="pnc-table">
          <thead>
            <tr>
              <th>SKU &amp; Ingredient</th>
              <th>{blindMode ? "Theoretical (Hidden)" : "System Stock (FEFO)"}</th>
              <th>Physical Counted Qty</th>
              <th>Adjustment Note</th>
            </tr>
          </thead>
          <tbody>
            {items.map((it) => (
              <tr key={it.stockItemId}>
                <td>
                  <strong>{it.name}</strong> (<code>{it.sku}</code>)<br />
                  <small>Unit: {it.baseUnit} &bull; Cost: INR {formatMoneyMajor(it.unitCostMinor)}</small>
                </td>
                <td>{blindMode ? "Hidden" : `${it.currentQty} ${it.baseUnit}`}</td>
                <td>
                  <input
                    className="pnc-input"
                    style={{ maxWidth: 130 }}
                    type="number"
                    step="0.001"
                    min={0}
                    placeholder="Qty"
                    value={counts[it.stockItemId] ?? ""}
                    onChange={(e) => setCounts((p) => ({ ...p, [it.stockItemId]: e.target.value }))}
                  />
                </td>
                <td>
                  <input
                    className="pnc-input"
                    placeholder="Optional variance note"
                    value={reasons[it.stockItemId] ?? ""}
                    onChange={(e) => setReasons((p) => ({ ...p, [it.stockItemId]: e.target.value }))}
                  />
                </td>
              </tr>
            ))}
            {items.length === 0 && (
              <tr><td colSpan={4} style={{ color: "var(--pnc-text-muted)" }}>No stock items found in local store inventory ledger yet.</td></tr>
            )}
          </tbody>
        </table>

        {items.length > 0 && (
          <div style={{ display: "flex", gap: 10, alignItems: "center", flexWrap: "wrap", marginTop: 12 }}>
            <input className="pnc-input" style={{ flex: 1, minWidth: 200 }} placeholder="Audit shift remarks..." value={notes} onChange={(e) => setNotes(e.target.value)} />
            <button type="button" className="pnc-btn pnc-btn-accent" onClick={() => void submitCount()}>Submit &amp; Lock Stock Count</button>
          </div>
        )}
      </section>

      <section className="pnc-card">
        <h3 style={{ marginTop: 0 }}>Actual vs. Theoretical (AvT) Kitchen Variance (Last 7 Days)</h3>
        <table className="pnc-table">
          <thead>
            <tr><th>SKU</th><th>Actual Usage</th><th>Theoretical BOM</th><th>Recorded Waste</th><th>Unexplained Variance</th><th>Cost Impact</th></tr>
          </thead>
          <tbody>
            {avtLines.map((a) => (
              <tr key={a.stockItemId}>
                <td><code>{a.stockSku}</code></td>
                <td>{a.actualUsageQty}</td>
                <td>{a.theoreticalBomUsageQty}</td>
                <td>{a.loggedWasteAndStaffQty}</td>
                <td style={{ color: a.avTVarianceQty > 0 ? "var(--pnc-danger)" : "var(--pnc-emerald)", fontWeight: 700 }}>
                  {a.avTVarianceQty}
                </td>
                <td>INR {formatMoneyMajor(a.avTVarianceCostMinor)}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </section>
    </div>
  );
}
