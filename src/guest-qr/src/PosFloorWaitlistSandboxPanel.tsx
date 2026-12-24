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
import { buildPosAuthHeaders, type OutletMenuItem, type StaffOperatorSummary } from "./types";

interface Props {
  ownerPin: string;
  operatorToken?: string;
  menuItems: OutletMenuItem[];
  onSelectTableForOrder?: (tableCode: string) => void;
}

interface TableNode {
  tableId: string;
  tableCode: string;
  floorZone: string;
  seatCapacity: number;
  status: string;
  canvasX: number;
  canvasY: number;
  canvasWidth: number;
  canvasHeight: number;
  shape: string;
  targetTurnMinutes: number;
}

interface HeatmapItem {
  tableId: string;
  heatState: string;
  runningOrderNumber?: string | null;
  dwellMinutes: number;
}

export function PosFloorWaitlistSandboxPanel({ ownerPin, operatorToken, menuItems, onSelectTableForOrder }: Props) {
  const [tables, setTables] = useState<TableNode[]>([]);
  const [heatmap, setHeatmap] = useState<HeatmapItem[]>([]);
  const [zoneFilter, setZoneFilter] = useState<string>("ALL");
  const [modules, setModules] = useState<Array<{ moduleKey: string; adminApproved: boolean; managerEnabledLocally: boolean; effectiveEnabled: boolean }>>([]);
  const [expoBoard, setExpoBoard] = useState<Array<{ orderId: string; tableLabel: string; pacingStatus: string; secondsUntilFastRelease: number }>>([]);
  const [waitlist, setWaitlist] = useState<Array<{ reservationId: string; guestNameMasked: string; partySize: number; status: string; depositAmountMinor: number }>>([]);
  const [operators, setOperators] = useState<StaffOperatorSummary[]>([]);
  const [payrollRows, setPayrollRows] = useState<unknown[]>([]);
  const [sandboxOrders, setSandboxOrders] = useState<Array<{ sandboxOrderId: string; tableLabel: string; kotNumber: number; receiptBanner: string }>>([]);
  const [sandboxActive, setSandboxActive] = useState(false);

  // Add Table Form
  const [showAddTable, setShowAddTable] = useState(false);
  const [newTableCode, setNewTableCode] = useState("");
  const [newTableZone, setNewTableZone] = useState("Main Hall");
  const [newTableSeats, setNewTableSeats] = useState("4");
  const [newTableShape, setNewTableShape] = useState("RECT");
  const [xferFromTableId, setXferFromTableId] = useState("");
  const [xferToTableId, setXferToTableId] = useState("");

  // Waitlist & Attendance Punch Forms
  const [wlGuest, setWlGuest] = useState("");
  const [wlParty, setWlParty] = useState("4");
  const [wlDeposit, setWlDeposit] = useState("0");
  const [sbTable, setSbTable] = useState("PRACTICE-T01");
  const [punchEmployeeId, setPunchEmployeeId] = useState("");
  const [punchType, setPunchType] = useState("CLOCK_IN");
  const [msg, setMsg] = useState("");
  const [err, setErr] = useState("");

  const headers = buildPosAuthHeaders(ownerPin, operatorToken);

  async function refreshAll() {
    setErr("");
    try {
      const [flR, modR, exR, wlR, attR, opR, sbR] = await Promise.all([
        fetch("/api/local-pos/floor/tables", { headers }),
        fetch("/api/local-pos/modules/effective", { headers }),
        fetch("/api/local-pos/kds/expo", { headers }),
        fetch("/api/local-pos/waitlist", { headers }),
        fetch("/api/local-pos/attendance/overview", { headers }),
        fetch("/api/local-pos/staff/operators", { headers }),
        fetch("/api/local-pos/sandbox/orders", { headers })
      ]);
      if (flR.ok) {
        const d = await flR.json();
        const tblList = (d.tables ?? []) as TableNode[];
        setTables(tblList);
        setHeatmap(d.heatmap ?? []);
        if (tblList.length >= 2 && !xferFromTableId) {
          setXferFromTableId(tblList[0].tableId);
          setXferToTableId(tblList[1].tableId);
        }
      }
      if (modR.ok) setModules(await modR.json());
      if (exR.ok) {
        const exD = await exR.json();
        setExpoBoard(Array.isArray(exD) ? exD : (exD.board ?? []));
      }
      if (wlR.ok) setWaitlist(await wlR.json());
      if (attR.ok) {
        const d = await attR.json();
        setPayrollRows(d.payroll?.rows ?? []);
      }
      if (opR.ok) {
        const opList = (await opR.json()) as StaffOperatorSummary[];
        setOperators(opList);
        if (opList.length > 0 && !punchEmployeeId) {
          setPunchEmployeeId(opList[0].userId);
        }
      }
      if (sbR.ok) setSandboxOrders(await sbR.json());
    } catch {
      setErr("Could not reach floor / waitlist services.");
    }
  }

  useEffect(() => {
    void refreshAll();
  }, [ownerPin, operatorToken]);

  async function handleAddTable(e: FormEvent) {
    e.preventDefault();
    setErr(""); setMsg("");
    const r = await fetch("/api/local-pos/floor/tables", {
      method: "POST",
      headers,
      body: JSON.stringify({
        tableCode: newTableCode.trim(),
        floorZone: newTableZone.trim(),
        seatCapacity: Number(newTableSeats || "4"),
        shape: newTableShape,
        targetTurnMinutes: 45
      })
    });
    const d = await r.json().catch(() => ({}));
    if (!r.ok) {
      setErr(d.message || d.code || "Failed saving dining table.");
      return;
    }
    setMsg(`Saved dining table ${d.tableCode} (${d.floorZone}, ${d.seatCapacity} seats).`);
    setNewTableCode("");
    setShowAddTable(false);
    await refreshAll();
  }

  async function handleSeedStarterFloor() {
    setErr(""); setMsg("");
    const r = await fetch("/api/local-pos/starter-pack", { method: "POST", headers });
    const d = await r.json().catch(() => ({}));
    if (!r.ok) { setErr(d.message || d.code || "Could not seed starter pack."); return; }
    setMsg(`Starter Floor Tables (T-01..T-08), Stock & Active Shift initialized cleanly!`);
    await refreshAll();
  }

  async function handleSaveFloorLayout() {
    const payload = tables.map((t, idx) => ({
      tableId: t.tableId,
      tableCode: t.tableCode,
      floorZone: t.floorZone,
      seatCapacity: t.seatCapacity,
      canvasX: t.canvasX || (idx % 4) * 180,
      canvasY: t.canvasY || Math.floor(idx / 4) * 130,
      canvasWidth: t.canvasWidth || 120,
      canvasHeight: t.canvasHeight || 100,
      shape: t.shape || "RECT",
      targetTurnMinutes: t.targetTurnMinutes || 45
    }));
    const r = await fetch("/api/local-pos/floor/layout", { method: "POST", headers, body: JSON.stringify(payload) });
    if (r.ok) setMsg(`Saved ${payload.length} tables floor layout coordinates!`);
  }

  async function handleThrottleStation(station: string, minutes: number) {
    const r = await fetch("/api/local-pos/kds/expo/pacing", {
      method: "POST",
      headers,
      body: JSON.stringify({ orderId: expoBoard[0]?.orderId, tableLabel: "KDS", courseNumber: 1, longestItemPrepSeconds: minutes * 60 })
    }).catch(() => null);
    if (r && r.ok) setMsg(`Updated kitchen pacing target (+${minutes}m) for ${station}.`);
    else {
      await fetch("/api/local-pos/kds/throttle-config", {
        method: "POST",
        headers,
        body: JSON.stringify({ stationId: station, maxPendingKots: 6, extraPrepMinutes: minutes, autoThrottleAggregators: true })
      });
      setMsg(`Updated station throttle (+${minutes}m) for ${station}.`);
    }
  }

  async function handleManagerSelfToggle(moduleKey: string, nextOn: boolean) {
    setMsg(""); setErr("");
    const r = await fetch("/api/local-pos/modules/self-toggle", {
      method: "POST",
      headers,
      body: JSON.stringify({ moduleKey, enableLocally: nextOn })
    });
    const d = await r.json();
    if (!r.ok) { setErr(d.message || d.code || "Blocked by Admin Entitlement"); return; }
    setMsg(`Module '${moduleKey}' locally switched ${nextOn ? "ON" : "OFF"}.`);
    await refreshAll();
  }

  async function handlePingTrayReady(orderId: string) {
    const r = await fetch(`/api/local-pos/kds/expo/${orderId}/tray-ready`, { method: "POST", headers });
    if (r.ok) { setMsg("Waiter Android app pinged: Tray Ready for pickup!"); await refreshAll(); }
  }

  async function handleJoinWaitlist(e: FormEvent) {
    e.preventDefault();
    const dep = Math.round(Number(wlDeposit || 0) * 100);
    const r = await fetch("/api/local-pos/waitlist", {
      method: "POST",
      headers,
      body: JSON.stringify({
        guestName: wlGuest,
        partySize: Number(wlParty || 2),
        quotedWaitMinutes: 15,
        depositAmountMinor: dep,
        depositPaymentRef: dep > 0 ? "ADV-UPI" : null,
        isWaitlistWalkIn: dep === 0
      })
    });
    if (r.ok) {
      setWlGuest(""); setWlDeposit("0");
      setMsg(dep > 0 ? "Deposit reservation added to Deferred Liability!" : "Guest added to waitlist queue!");
      await refreshAll();
    }
  }

  async function handlePingWaitlist(reservationId: string) {
    const r = await fetch(`/api/local-pos/waitlist/${reservationId}/ready-ping`, { method: "POST", headers });
    if (r.ok) { setMsg("Waitlist guest pinged: Table Ready!"); await refreshAll(); }
  }

  async function handleFireSandboxOrder() {
    const first = menuItems[0];
    const r = await fetch("/api/local-pos/sandbox/orders", {
      method: "POST",
      headers,
      body: JSON.stringify({
        tableLabel: sbTable,
        lines: [{ itemName: first?.name ?? "Practice Paneer Tikka", quantity: 1, unitPriceMinor: first?.unitPriceMinor ?? 34500, taxRateBps: 500 }]
      })
    });
    const d = await r.json();
    if (r.ok) {
      setMsg(`Sandbox #${d.kotNumber} printed: "${d.receiptBanner}" (ZERO impact on live GST / Stock / Cash Shift!)`);
      await refreshAll();
    }
  }

  async function handlePunchStaff() {
    if (!punchEmployeeId) {
      setErr("Enroll at least one Staff Operator in Printers & Staff first.");
      return;
    }
    const r = await fetch("/api/local-pos/attendance/punch-demo", {
      method: "POST",
      headers,
      body: JSON.stringify({ employeeUserId: punchEmployeeId, punchType, reason: "Terminal shift attendance punch" })
    });
    if (r.ok) {
      setMsg(`Recorded ${punchType} punch cleanly for selected staff operator.`);
      await refreshAll();
    } else {
      const d = await r.json().catch(() => ({}));
      setErr(d.message || d.code || "Could not record attendance punch.");
    }
  }

  async function handleExportPayrollCsv() {
    const res = await downloadAuthenticatedPosFile("/api/local-pos/attendance/payroll.csv", "pinnacle-payroll.csv", ownerPin, operatorToken);
    if (!res.ok) setErr(res.error || "Could not download Payroll CSV.");
    else setMsg("Downloaded Payroll CSV cleanly.");
  }

  const zones = ["ALL", ...Array.from(new Set(tables.map((t) => t.floorZone)))];
  const visibleTables = zoneFilter === "ALL" ? tables : tables.filter((t) => t.floorZone === zoneFilter);

  return (
    <div style={{ display: "grid", gap: 16 }}>
      {err && <div className="pnc-toast pnc-toast-danger">{err}</div>}
      {msg && <div className="pnc-toast">{msg}</div>}

      {/* Floor Plan & Heatmap */}
      <section className="pnc-card">
        <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", flexWrap: "wrap", gap: 10, marginBottom: 12 }}>
          <div>
            <h2 style={{ margin: 0, fontSize: 20 }}>Interactive Dining Floor, Waitlist &amp; Kitchen Expo</h2>
            <small style={{ color: "var(--pnc-text-muted)" }}>
              Vacancy Green &bull; Occupied Gold &bull; Turn Overdue Red &bull; Tap any table to bill in Counter Register.
            </small>
          </div>
          <div style={{ display: "flex", gap: 8, flexWrap: "wrap" }}>
            <button type="button" className="pnc-btn pnc-btn-sm" onClick={() => setShowAddTable(!showAddTable)}>
              {showAddTable ? "Close Form" : "+ Add Table"}
            </button>
            {tables.length === 0 && (
              <button type="button" className="pnc-btn pnc-btn-sm pnc-btn-emerald" onClick={() => void handleSeedStarterFloor()}>
                Seed T-01..T-08 Floor
              </button>
            )}
            <button type="button" className="pnc-btn pnc-btn-sm pnc-btn-accent" onClick={() => void handleSaveFloorLayout()} disabled={tables.length === 0}>
              Save Layout
            </button>
          </div>
        </div>

        {showAddTable && (
          <form onSubmit={handleAddTable} style={{ display: "grid", gridTemplateColumns: "repeat(auto-fit, minmax(150px, 1fr))", gap: 8, marginBottom: 14, padding: 12, borderRadius: 10, background: "var(--pnc-surface-low)" }}>
            <input className="pnc-input pnc-input-sm" placeholder="Table Code (e.g. T-09)" value={newTableCode} onChange={(e) => setNewTableCode(e.target.value)} required />
            <input className="pnc-input pnc-input-sm" placeholder="Floor Zone (e.g. Rooftop)" value={newTableZone} onChange={(e) => setNewTableZone(e.target.value)} required />
            <input className="pnc-input pnc-input-sm" type="number" min="1" max="32" placeholder="Seats" value={newTableSeats} onChange={(e) => setNewTableSeats(e.target.value)} required />
            <select className="pnc-select pnc-select-sm" value={newTableShape} onChange={(e) => setNewTableShape(e.target.value)}>
              <option value="RECT">Rectangle Table</option>
              <option value="ROUND">Round Table</option>
            </select>
            <button type="submit" className="pnc-btn pnc-btn-sm pnc-btn-emerald">Save Dining Table</button>
          </form>
        )}

        {tables.length >= 2 && (
          <div style={{ display: "flex", gap: 8, flexWrap: "wrap", alignItems: "center", marginBottom: 12 }}>
            <span className="pnc-label" style={{ margin: 0 }}>Transfer Running Table Order:</span>
            <select className="pnc-select pnc-select-sm" style={{ maxWidth: 160 }} value={xferFromTableId} onChange={(e) => setXferFromTableId(e.target.value)}>
              {tables.map((t) => <option key={t.tableId} value={t.tableId}>From {t.tableCode}</option>)}
            </select>
            <span>&rarr;</span>
            <select className="pnc-select pnc-select-sm" style={{ maxWidth: 160 }} value={xferToTableId} onChange={(e) => setXferToTableId(e.target.value)}>
              {tables.map((t) => <option key={t.tableId} value={t.tableId}>To {t.tableCode}</option>)}
            </select>
            <button
              type="button"
              className="pnc-btn pnc-btn-sm"
              onClick={async () => {
                setErr(""); setMsg("");
                const r = await fetch("/api/local-pos/floor/transfer-table", {
                  method: "POST",
                  headers,
                  body: JSON.stringify({ fromTableId: xferFromTableId, toTableId: xferToTableId })
                });
                const d = await r.json().catch(() => ({}));
                if (!r.ok) { setErr(d.message || d.code || "Transfer failed."); return; }
                setMsg("Transferred running order to destination table cleanly!");
                await refreshAll();
              }}
            >
              Transfer Table
            </button>
          </div>
        )}

        <div className="pnc-tabs" style={{ marginBottom: 12 }}>
          {zones.map((z) => (
            <button key={z} type="button" className={`pnc-tab ${zoneFilter === z ? "is-active" : ""}`} onClick={() => setZoneFilter(z)}>
              {z}
            </button>
          ))}
        </div>

        <div className="pnc-grid-4">
          {visibleTables.map((t) => {
            const hm = heatmap.find((h) => h.tableId === t.tableId);
            const heat = hm?.heatState ?? "VACANT";
            const badgeCls = heat === "VACANT" ? "pnc-badge-emerald" : heat === "OVERDUE" ? "pnc-badge-danger" : "pnc-badge-gold";
            return (
              <div
                key={t.tableId}
                className="pnc-kpi"
                style={{ cursor: onSelectTableForOrder ? "pointer" : "default", display: "flex", flexDirection: "column", gap: 6 }}
                onClick={() => onSelectTableForOrder?.(`Table ${t.tableCode}`)}
              >
                <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center" }}>
                  <strong style={{ fontSize: 16 }}>{t.tableCode}</strong>
                  <span className={`pnc-badge ${badgeCls}`}>{heat}</span>
                </div>
                <div style={{ fontSize: 12, color: "var(--pnc-text-muted)" }}>
                  {t.floorZone} &bull; {t.seatCapacity} Seats &bull; {hm?.dwellMinutes ?? 0}m dwell
                </div>
                {onSelectTableForOrder && (
                  <button type="button" className="pnc-btn pnc-btn-sm" style={{ marginTop: 4 }} onClick={(e) => { e.stopPropagation(); onSelectTableForOrder(`Table ${t.tableCode}`); }}>
                    Open Register Order
                  </button>
                )}
              </div>
            );
          })}
          {visibleTables.length === 0 && (
            <p style={{ color: "var(--pnc-text-muted)", gridColumn: "1/-1", margin: 0 }}>
              No dining tables configured yet. Click &ldquo;Seed T-01..T-08 Floor&rdquo; or &ldquo;+ Add Table&rdquo;.
            </p>
          )}
        </div>
      </section>

      {/* Kitchen Expo & Waitlist */}
      <div className="pnc-grid-2">
        <section className="pnc-card">
          <div style={{ display: "flex", justifyContent: "space-between", flexWrap: "wrap", gap: 8, marginBottom: 10 }}>
            <h3 style={{ margin: 0 }}>Kitchen Course Expo &amp; Load Throttle</h3>
            <div style={{ display: "flex", gap: 6 }}>
              <button type="button" className="pnc-btn pnc-btn-sm" onClick={() => void handleThrottleStation("Tandoor", 5)}>+5m Tandoor</button>
              <button type="button" className="pnc-btn pnc-btn-sm" onClick={() => void handleThrottleStation("Main Kitchen", 10)}>+10m Main</button>
            </div>
          </div>

          {expoBoard.length === 0 ? (
            <p style={{ margin: 0, fontSize: 13, color: "var(--pnc-text-muted)" }}>
              No active kitchen orders awaiting course expo release. Fire a KOT from Counter Billing to see it here.
            </p>
          ) : (
            <div className="pnc-table-wrap">
              <table className="pnc-table">
                <thead><tr><th>Table</th><th>Status</th><th>Countdown</th><th>Action</th></tr></thead>
                <tbody>
                  {expoBoard.map((t) => (
                    <tr key={t.orderId}>
                      <td><strong>{t.tableLabel}</strong></td>
                      <td><code>{t.pacingStatus}</code></td>
                      <td className="pnc-mono">{t.secondsUntilFastRelease}s</td>
                      <td>
                        <button type="button" className="pnc-btn pnc-btn-sm pnc-btn-emerald" onClick={() => void handlePingTrayReady(t.orderId)}>
                          Tray Ready
                        </button>
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </section>

        <section className="pnc-card">
          <h3 style={{ marginTop: 0 }}>Guest Waitlist Queue &amp; Deposit Booking</h3>
          <form onSubmit={handleJoinWaitlist} style={{ display: "grid", gridTemplateColumns: "1fr 75px 100px auto", gap: 6, marginBottom: 12 }}>
            <input className="pnc-input pnc-input-sm" value={wlGuest} onChange={(e) => setWlGuest(e.target.value)} placeholder="Guest Name" required />
            <input className="pnc-input pnc-input-sm" type="number" min="1" value={wlParty} onChange={(e) => setWlParty(e.target.value)} placeholder="Pax" />
            <input className="pnc-input pnc-input-sm" type="number" value={wlDeposit} onChange={(e) => setWlDeposit(e.target.value)} placeholder="Dep ₹" />
            <button type="submit" className="pnc-btn pnc-btn-sm pnc-btn-accent">+ Queue</button>
          </form>

          {waitlist.length === 0 ? (
            <p style={{ margin: 0, fontSize: 13, color: "var(--pnc-text-muted)" }}>Waitlist queue is currently clear.</p>
          ) : (
            <div style={{ display: "grid", gap: 8 }}>
              {waitlist.slice(0, 6).map((w) => (
                <div key={w.reservationId} className="pnc-kpi" style={{ padding: 10, display: "flex", justifyContent: "space-between", alignItems: "center", gap: 8 }}>
                  <div>
                    <strong>{w.guestNameMasked} ({w.partySize}p)</strong> &bull; <span className="pnc-badge pnc-badge-gold">{w.status}</span>
                    {w.depositAmountMinor > 0 ? <small style={{ display: "block" }}>Deposit: {formatRsFromMinor(w.depositAmountMinor)}</small> : null}
                  </div>
                  {w.status === "WAITLISTED" && (
                    <button type="button" className="pnc-btn pnc-btn-sm pnc-btn-emerald" onClick={() => void handlePingWaitlist(w.reservationId)}>
                      Ping Table Ready
                    </button>
                  )}
                </div>
              ))}
            </div>
          )}
        </section>
      </div>

      {/* Staff Training Sandbox + Attendance + Local Module Overrides */}
      <div className="pnc-grid-2">
        <section className="pnc-card" style={{ borderColor: sandboxActive ? "var(--pnc-danger)" : undefined }}>
          <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", flexWrap: "wrap", gap: 8 }}>
            <div>
              <h3 style={{ margin: 0 }}>Staff Training Sandbox</h3>
              <small style={{ color: "var(--pnc-text-muted)" }}>Zero GST/Inventory impact practice KOTs.</small>
            </div>
            <button type="button" className={`pnc-btn pnc-btn-sm ${sandboxActive ? "pnc-btn-danger" : "pnc-btn-primary"}`} onClick={() => setSandboxActive(!sandboxActive)}>
              {sandboxActive ? "TRAINING MODE ON" : "Enter Training Mode"}
            </button>
          </div>
          {sandboxActive && (
            <div style={{ display: "flex", gap: 8, marginTop: 12, flexWrap: "wrap" }}>
              <input className="pnc-input pnc-input-sm" style={{ maxWidth: 160 }} value={sbTable} onChange={(e) => setSbTable(e.target.value)} />
              <button type="button" className="pnc-btn pnc-btn-sm pnc-btn-accent" onClick={() => void handleFireSandboxOrder()}>Fire Practice KOT</button>
              <button type="button" className="pnc-btn pnc-btn-sm pnc-btn-danger" onClick={async () => { await fetch("/api/local-pos/sandbox/orders", { method: "DELETE", headers }); await refreshAll(); }}>
                Reset Sandbox ({sandboxOrders.length})
              </button>
            </div>
          )}
        </section>

        <section className="pnc-card">
          <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", flexWrap: "wrap", gap: 8 }}>
            <div>
              <h3 style={{ margin: 0 }}>Shift Attendance &amp; Payroll CSV</h3>
              <small style={{ color: "var(--pnc-text-muted)" }}>Tracked Employees in Period: {payrollRows.length}</small>
            </div>
            <button type="button" className="pnc-btn pnc-btn-sm pnc-btn-accent" onClick={() => void handleExportPayrollCsv()}>
              Export Payroll (.csv)
            </button>
          </div>
          <div style={{ display: "flex", gap: 8, marginTop: 12, flexWrap: "wrap" }}>
            <select className="pnc-select pnc-select-sm" style={{ flex: 1, minWidth: 160 }} value={punchEmployeeId} onChange={(e) => setPunchEmployeeId(e.target.value)}>
              {operators.length === 0 ? <option value="">No operators enrolled yet</option> : operators.map((o) => <option key={o.userId} value={o.userId}>{o.fullName} ({o.role})</option>)}
            </select>
            <select className="pnc-select pnc-select-sm" style={{ width: 125 }} value={punchType} onChange={(e) => setPunchType(e.target.value)}>
              <option value="CLOCK_IN">CLOCK_IN</option>
              <option value="CLOCK_OUT">CLOCK_OUT</option>
            </select>
            <button type="button" className="pnc-btn pnc-btn-sm pnc-btn-primary" onClick={() => void handlePunchStaff()} disabled={!punchEmployeeId}>
              Record Punch
            </button>
          </div>
        </section>
      </div>

      {/* Manager Feature Self-Toggles */}
      {modules.length > 0 && (
        <section className="pnc-card">
          <h3 style={{ marginTop: 0 }}>Local Feature Toggles (Scoped Inside Admin License Entitlement)</h3>
          <div className="pnc-grid-4">
            {modules.map((m) => (
              <div key={m.moduleKey} style={{ padding: 10, borderRadius: 10, border: "1px solid var(--pnc-border)", display: "flex", justifyContent: "space-between", alignItems: "center", gap: 8, fontSize: 12.5 }}>
                <div>
                  <strong>{m.moduleKey}</strong>
                  <div style={{ color: "var(--pnc-text-muted)", fontSize: 11 }}>{m.adminApproved ? "Licensed" : "Not in plan"}</div>
                </div>
                <button
                  type="button"
                  className={`pnc-btn pnc-btn-sm ${m.effectiveEnabled ? "pnc-btn-emerald" : ""}`}
                  disabled={!m.adminApproved}
                  onClick={() => void handleManagerSelfToggle(m.moduleKey, !m.managerEnabledLocally)}
                >
                  {m.effectiveEnabled ? "ON" : "OFF"}
                </button>
              </div>
            ))}
          </div>
        </section>
      )}
    </div>
  );
}
