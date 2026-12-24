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
import {
  buildPosAuthHeaders,
  type AvtVarianceLine,
  type StockSnapshotItem
} from "./types";

interface Props {
  ownerPin: string;
  operatorToken?: string;
}

export function PosStockCountPanel({ ownerPin, operatorToken }: Props) {
  const [items, setItems] = useState<StockSnapshotItem[]>([]);
  const [avtLines, setAvtLines] = useState<AvtVarianceLine[]>([]);
  const [blindMode, setBlindMode] = useState(false);
  const [counts, setCounts] = useState<Record<string, string>>({});
  const [reasons, setReasons] = useState<Record<string, string>>({});
  const [notes, setNotes] = useState("");

  // Add Stock Ingredient modal/form
  const [showAddForm, setShowAddForm] = useState(false);
  const [newSku, setNewSku] = useState("");
  const [newName, setNewName] = useState("");
  const [newUnit, setNewUnit] = useState("kg");
  const [newMinQty, setNewMinQty] = useState("5");
  const [newInitQty, setNewInitQty] = useState("10");
  const [newCostRupees, setNewCostRupees] = useState("250");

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

  async function handleAddIngredient(e: FormEvent) {
    e.preventDefault();
    setErrMsg("");
    setStatusMsg("");
    try {
      const resp = await fetch("/api/local-pos/inventory/stock-items", {
        method: "POST",
        headers: buildPosAuthHeaders(ownerPin, operatorToken),
        body: JSON.stringify({
          sku: newSku.trim(),
          name: newName.trim(),
          baseUnit: newUnit.trim() || "kg",
          purchaseUnit: newUnit.trim() || "kg",
          conversionFactor: 1,
          minLevelQty: Number(newMinQty || "5"),
          parLevelQty: Math.max(Number(newMinQty || "5") * 2, Number(newInitQty || "10")),
          unitCostMinor: Math.round(Number(newCostRupees || "0") * 100),
          initialQty: Number(newInitQty || "0"),
          isPerishable: true
        })
      });
      const json = await resp.json();
      if (!resp.ok) throw new Error(json.message || json.code || "Failed adding stock ingredient.");
      setStatusMsg(`Added Ingredient ${json.sku} (${json.name}) with Opening Batch ${json.initialQty} ${newUnit}.`);
      setNewSku("");
      setNewName("");
      setShowAddForm(false);
      await loadStockAndAvt();
    } catch (ex) {
      setErrMsg(ex instanceof Error ? ex.message : String(ex));
    }
  }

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
        `Posted Physical Count Sheet (${json.itemsCounted} SKUs) • Net Adjustment Impact: ${formatRsFromMinor(json.netVarianceCostMinor)}`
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
            <h3 style={{ margin: 0 }}>Inventory Stock &amp; Physical Count Entry Sheet</h3>
            <small style={{ color: "var(--pnc-text-muted)" }}>
              Commits audited PHYSICAL_AUDIT_ADJ movements feeding Actual vs. Theoretical (AvT) variance.
            </small>
          </div>
          <div style={{ display: "flex", gap: 10, alignItems: "center", flexWrap: "wrap" }}>
            <label style={{ display: "inline-flex", alignItems: "center", gap: 6, fontSize: 13 }}>
              <input type="checkbox" checked={blindMode} onChange={(e) => setBlindMode(e.target.checked)} />
              Blind Count Mode
            </label>
            <button type="button" className="pnc-btn pnc-btn-sm pnc-btn-primary" onClick={() => setShowAddForm(!showAddForm)}>
              {showAddForm ? "Close Form" : "+ Add Stock Ingredient"}
            </button>
          </div>
        </div>

        {showAddForm && (
          <form onSubmit={handleAddIngredient} style={{ display: "grid", gridTemplateColumns: "repeat(auto-fit, minmax(150px, 1fr))", gap: 8, marginBottom: 14, padding: 12, borderRadius: 10, background: "var(--pnc-surface-low)" }}>
            <input className="pnc-input pnc-input-sm" placeholder="SKU (e.g. ING-115)" value={newSku} onChange={(e) => setNewSku(e.target.value)} required />
            <input className="pnc-input pnc-input-sm" placeholder="Ingredient Name" value={newName} onChange={(e) => setNewName(e.target.value)} required />
            <select className="pnc-select pnc-select-sm" value={newUnit} onChange={(e) => setNewUnit(e.target.value)}>
              <option value="kg">kg</option>
              <option value="L">L (Liters)</option>
              <option value="pcs">pcs</option>
              <option value="btl">btl (750ml)</option>
            </select>
            <input className="pnc-input pnc-input-sm" type="number" step="0.1" placeholder="Min Reorder Qty" value={newMinQty} onChange={(e) => setNewMinQty(e.target.value)} required />
            <input className="pnc-input pnc-input-sm" type="number" step="0.1" placeholder="Opening Qty" value={newInitQty} onChange={(e) => setNewInitQty(e.target.value)} required />
            <input className="pnc-input pnc-input-sm" type="number" step="1" placeholder="Cost / Unit (₹)" value={newCostRupees} onChange={(e) => setNewCostRupees(e.target.value)} required />
            <button type="submit" className="pnc-btn pnc-btn-sm pnc-btn-emerald">Save Ingredient + Batch</button>
          </form>
        )}

        <div className="pnc-table-wrap">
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
              {items.length === 0 ? (
                <tr><td colSpan={4} style={{ color: "var(--pnc-text-muted)" }}>No stock items yet. Click &ldquo;+ Add Stock Ingredient&rdquo; or seed starter pack from Counter Billing.</td></tr>
              ) : (
                items.map((it) => (
                  <tr key={it.stockItemId}>
                    <td>
                      <strong>{it.name}</strong><br />
                      <small className="pnc-mono" style={{ color: "var(--pnc-text-muted)" }}>{it.sku} &bull; {it.baseUnit}</small>{" "}
                      {it.currentQty <= it.minLevelQty && (
                        <span className="pnc-badge pnc-badge-danger">LOW STOCK</span>
                      )}
                    </td>
                    <td className="pnc-mono">
                      {blindMode ? "•••• (Blind)" : `${it.currentQty} ${it.baseUnit}`}
                      {it.soonestExpiryUtc && !blindMode ? (
                        <div style={{ fontSize: 11, color: "var(--pnc-text-muted)" }}>
                          FEFO Exp: {new Date(it.soonestExpiryUtc).toLocaleDateString()}
                        </div>
                      ) : null}
                    </td>
                    <td>
                      <input
                        className="pnc-input pnc-input-sm"
                        style={{ maxWidth: 120 }}
                        type="number"
                        step="0.01"
                        min="0"
                        placeholder={`Count (${it.baseUnit})`}
                        value={counts[it.stockItemId] ?? ""}
                        onChange={(e) => setCounts((p) => ({ ...p, [it.stockItemId]: e.target.value }))}
                      />
                    </td>
                    <td>
                      <input
                        className="pnc-input pnc-input-sm"
                        placeholder="e.g. Spoilage / Spill / Audit"
                        value={reasons[it.stockItemId] ?? ""}
                        onChange={(e) => setReasons((p) => ({ ...p, [it.stockItemId]: e.target.value }))}
                      />
                    </td>
                  </tr>
                ))
              )}
            </tbody>
          </table>
        </div>

        <div style={{ display: "flex", gap: 10, marginTop: 12, flexWrap: "wrap" }}>
          <input className="pnc-input" style={{ flex: 1 }} placeholder="Shift audit notes (optional)" value={notes} onChange={(e) => setNotes(e.target.value)} />
          <button type="button" className="pnc-btn pnc-btn-accent" onClick={() => void submitCount()} disabled={items.length === 0}>
            Commit Physical Stock Count
          </button>
        </div>
      </section>

      <section className="pnc-card">
        <h3 style={{ marginTop: 0 }}>AvT (Actual vs. Theoretical) Consumption &amp; Shrinkage Variance (7 Days)</h3>
        {avtLines.length === 0 ? (
          <p style={{ margin: 0, color: "var(--pnc-text-muted)" }}>No AvT consumption data logged in this window yet.</p>
        ) : (
          <div className="pnc-table-wrap">
            <table className="pnc-table">
              <thead>
                <tr><th>SKU</th><th>Opening + Purchases</th><th>Closing</th><th>Actual</th><th>BOM Theoretical</th><th>AvT Variance</th><th>Cost Impact</th></tr>
              </thead>
              <tbody>
                {avtLines.map((l) => (
                  <tr key={l.stockItemId}>
                    <td className="pnc-mono"><strong>{l.stockSku}</strong></td>
                    <td className="pnc-mono">{l.openingQty} + {l.purchasesQty}</td>
                    <td className="pnc-mono">{l.closingAuditedQty}</td>
                    <td className="pnc-mono">{l.actualUsageQty}</td>
                    <td className="pnc-mono">{l.theoreticalBomUsageQty}</td>
                    <td className="pnc-mono" style={{ color: l.avTVarianceQty !== 0 ? "var(--pnc-danger)" : "var(--pnc-emerald)", fontWeight: 700 }}>
                      {l.avTVarianceQty}
                    </td>
                    <td className="pnc-mono">{formatRsFromMinor(l.avTVarianceCostMinor)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </section>
    </div>
  );
}
