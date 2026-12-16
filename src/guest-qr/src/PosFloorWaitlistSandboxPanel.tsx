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

interface FloorTableNode {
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

interface EffectiveModule { moduleKey: string; adminApproved: boolean; managerEnabledLocally: boolean; effectiveEnabled: boolean; }
interface ExpoTray { orderId: string; tableLabel: string; pacingStatus: string; secondsUntilFastRelease: number; }
interface StationLoad { stationId: string; pendingKotCount: number; maxPendingKots: number; isOverloaded: boolean; aggregatorBusyExtended: boolean; }
interface WaitlistRow { reservationId: string; guestNameMasked: string; partySize: number; status: string; quotedWaitMinutes: number; depositAmountMinor: number; }
interface GiftCardRow { cardId: string; cardCode: string; initialValueMinor: number; remainingBalanceMinor: number; status: string; }
interface MealPackRow { packId: string; packCode: string; packName: string; totalMeals: number; remainingMeals: number; status: string; }
interface PayrollEmp { employeeUserId: string; workedHours: number; overtimeMinutes: number; lateCount: number; punchCount: number; }

export function PosFloorWaitlistSandboxPanel({ ownerPin, operatorToken, menuItems }: Props) {
  const [tables, setTables] = useState<FloorTableNode[]>([]);
  const [draggingId, setDraggingId] = useState<string | null>(null);
  const [modules, setModules] = useState<EffectiveModule[]>([]);
  const [expoBoard, setExpoBoard] = useState<ExpoTray[]>([]);
  const [stationsLoad, setStationsLoad] = useState<StationLoad[]>([]);
  const [waitlist, setWaitlist] = useState<WaitlistRow[]>([]);
  const [giftCards, setGiftCards] = useState<GiftCardRow[]>([]);
  const [mealPacks, setMealPacks] = useState<MealPackRow[]>([]);
  const [deferredRecon, setDeferredRecon] = useState<{ totalDeferredIssuedMinor: number; totalRealizedRedeemedMinor: number; unredeemedLiabilityRemainingMinor: number } | null>(null);
  const [payrollRows, setPayrollRows] = useState<PayrollEmp[]>([]);
  const [sandboxOrders, setSandboxOrders] = useState<Array<{ sandboxOrderId: string; tableLabel: string; kotNumber: number; grandTotalMinor: number; receiptBanner: string }>>([]);
  const [sandboxActive, setSandboxActive] = useState(false);
  const [msg, setMsg] = useState("");
  const [err, setErr] = useState("");

  // Quick forms
  const [wlGuest, setWlGuest] = useState("");
  const [wlParty, setWlParty] = useState("4");
  const [wlDeposit, setWlDeposit] = useState("0");
  const [gcCode, setGcCode] = useState("GIFT-500");
  const [gcVal, setGcVal] = useState("500");
  const [mpCode, setMpCode] = useState("LUNCH-20");
  const [sbTable, setSbTable] = useState("Training-T01");

  const headers = buildPosAuthHeaders(ownerPin, operatorToken);

  async function refreshAll() {
    setErr("");
    try {
      const [fl, md, ex, wl, gc, mp, att, sb] = await Promise.all([
        fetch("/api/local-pos/floor/tables", { headers }),
        fetch("/api/local-pos/modules/effective", { headers }),
        fetch("/api/local-pos/kds/expo", { headers }),
        fetch("/api/local-pos/waitlist", { headers }),
        fetch("/api/local-pos/gift-cards", { headers }),
        fetch("/api/local-pos/meal-packs", { headers }),
        fetch("/api/local-pos/attendance/overview", { headers }),
        fetch("/api/local-pos/sandbox/orders", { headers })
      ]);
      if (fl.ok) { const d = await fl.json(); setTables(d.tables ?? []); }
      if (md.ok) setModules(await md.json());
      if (ex.ok) { const d = await ex.json(); setExpoBoard(d.board ?? []); setStationsLoad(d.load?.stations ?? []); }
      if (wl.ok) setWaitlist(await wl.json());
      if (gc.ok) { const d = await gc.json(); setGiftCards(d.cards ?? []); setDeferredRecon(d.reconciliation ?? null); }
      if (mp.ok) setMealPacks(await mp.json());
      if (att.ok) { const d = await att.json(); setPayrollRows(d.payroll?.employees ?? []); }
      if (sb.ok) setSandboxOrders(await sb.json());
    } catch (e) {
      setErr(e instanceof Error ? e.message : "Failed loading operations panel.");
    }
  }

  useEffect(() => {
    void refreshAll();
  }, []);

  function nudgeTable(tableId: string, dx: number, dy: number) {
    setTables((prev) =>
      prev.map((t) => (t.tableId === tableId ? { ...t, canvasX: Math.max(8, t.canvasX + dx), canvasY: Math.max(8, t.canvasY + dy) } : t))
    );
  }

  async function handleSaveFloorLayout() {
    setMsg(""); setErr("");
    const payload = tables.map((t) => ({
      tableId: t.tableId,
      tableCode: t.tableCode,
      floorZone: t.floorZone,
      seatCapacity: t.seatCapacity,
      canvasX: t.canvasX,
      canvasY: t.canvasY,
      canvasWidth: t.canvasWidth,
      canvasHeight: t.canvasHeight,
      shape: t.shape,
      targetTurnMinutes: t.targetTurnMinutes
    }));
    const r = await fetch("/api/local-pos/floor/layout", { method: "POST", headers, body: JSON.stringify(payload) });
    if (r.ok) setMsg(`Saved ${payload.length} tables floor layout coordinates!`);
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

  async function handleIssueGiftCard(e: FormEvent) {
    e.preventDefault();
    const r = await fetch("/api/local-pos/gift-cards", {
      method: "POST",
      headers,
      body: JSON.stringify({ cardCode: gcCode, initialValueMinor: Math.round(Number(gcVal || 500) * 100) })
    });
    if (r.ok) { setMsg(`Gift card ${gcCode} issued as Deferred Liability.`); await refreshAll(); }
  }

  async function handleIssueMealPack() {
    const r = await fetch("/api/local-pos/meal-packs", {
      method: "POST",
      headers,
      body: JSON.stringify({ packCode: `${mpCode}-${Math.floor(Math.random() * 90 + 10)}`, packName: "20-Meal Corporate Pack", totalMeals: 20, purchasePriceMinor: 300000 })
    });
    if (r.ok) { setMsg("20-Meal Corporate Prepaid Pack issued!"); await refreshAll(); }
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

  return (
    <div style={{ display: "grid", gap: 16 }}>
      {err && <div className="pnc-toast pnc-toast-danger">{err}</div>}
      {msg && <div className="pnc-toast">{msg}</div>}

      {/* #20 Training Sandbox Banner */}
      <section className="pnc-card" style={{ borderColor: sandboxActive ? "var(--pnc-danger)" : undefined }}>
        <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", flexWrap: "wrap", gap: 10 }}>
          <div>
            <h3 style={{ margin: 0 }}>Staff Training &amp; Practice Sandbox Mode {sandboxActive ? "— TRAINING ACTIVE" : ""}</h3>
            <small style={{ color: "var(--pnc-text-muted)" }}>
              Practice orders &amp; &quot;TRAINING - NOT A TAX INVOICE&quot; receipts run isolated from live GST bills, stock ledger &amp; cash shifts.
            </small>
          </div>
          <div style={{ display: "flex", gap: 8, alignItems: "center" }}>
            <button type="button" className={`pnc-btn ${sandboxActive ? "pnc-btn-accent" : ""}`} onClick={() => setSandboxActive(!sandboxActive)}>
              {sandboxActive ? "Exit Sandbox Mode" : "Enter Training Mode"}
            </button>
            {sandboxActive && (
              <>
                <input className="pnc-input" style={{ maxWidth: 140 }} value={sbTable} onChange={(e) => setSbTable(e.target.value)} />
                <button type="button" className="pnc-btn pnc-btn-accent" onClick={() => void handleFireSandboxOrder()}>
                  Fire Practice KOT &amp; Receipt
                </button>
              </>
            )}
          </div>
        </div>
        {sandboxOrders.length > 0 && (
          <div style={{ marginTop: 10, fontSize: 12.5 }}>
            Practice Tickets: {sandboxOrders.slice(0, 4).map((o) => `KOT #${o.kotNumber} (${o.tableLabel})`).join(" | ")}
          </div>
        )}
      </section>

      {/* #21 Batch 2: Visual Floor & Table Drag-and-Drop Editor */}
      <section className="pnc-card">
        <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", flexWrap: "wrap", gap: 10, marginBottom: 10 }}>
          <div>
            <h3 style={{ margin: 0 }}>Visual Floor Plan &amp; Drag-and-Drop Table Editor</h3>
            <small style={{ color: "var(--pnc-text-muted)" }}>Drag table chips on canvas or nudge X/Y coordinates, then Save Floor Layout.</small>
          </div>
          <button type="button" className="pnc-btn pnc-btn-accent" onClick={() => void handleSaveFloorLayout()}>
            Save Floor Layout
          </button>
        </div>
        <div
          style={{
            position: "relative",
            height: 220,
            borderRadius: 12,
            border: "1px dashed var(--pnc-border-strong)",
            background: "var(--pnc-surface-muted)",
            overflow: "hidden"
          }}
          onMouseUp={() => setDraggingId(null)}
          onMouseMove={(e) => {
            if (!draggingId) return;
            const rect = e.currentTarget.getBoundingClientRect();
            const nx = Math.max(8, Math.min(rect.width - 110, Math.round(e.clientX - rect.left - 45)));
            const ny = Math.max(8, Math.min(rect.height - 60, Math.round(e.clientY - rect.top - 25)));
            setTables((prev) => prev.map((t) => (t.tableId === draggingId ? { ...t, canvasX: nx, canvasY: ny } : t)));
          }}
        >
          {tables.length === 0 ? (
            <div style={{ padding: 20, fontSize: 13, color: "var(--pnc-text-muted)" }}>
              No floor tables in database yet. Tables placed via Order Setup appear here automatically for dragging.
            </div>
          ) : (
            tables.map((t) => (
              <div
                key={t.tableId}
                onMouseDown={() => setDraggingId(t.tableId)}
                style={{
                  position: "absolute",
                  left: Math.min(t.canvasX, 620),
                  top: Math.min(t.canvasY, 155),
                  width: 105,
                  padding: "6px 8px",
                  borderRadius: t.shape === "ROUND" ? 999 : 10,
                  background: t.status === "OCCUPIED" ? "rgba(217, 119, 6, 0.22)" : "var(--pnc-surface)",
                  border: "1px solid var(--pnc-border-strong)",
                  cursor: "grab",
                  userSelect: "none",
                  fontSize: 11.5
                }}
              >
                <strong>{t.tableCode}</strong> ({t.seatCapacity}p)
                <div style={{ display: "flex", gap: 4, marginTop: 4 }}>
                  <button type="button" className="pnc-btn" style={{ padding: "1px 5px", fontSize: 10 }} onClick={() => nudgeTable(t.tableId, 20, 0)}>+X</button>
                  <button type="button" className="pnc-btn" style={{ padding: "1px 5px", fontSize: 10 }} onClick={() => nudgeTable(t.tableId, 0, 15)}>+Y</button>
                </div>
              </div>
            ))
          )}
        </div>
      </section>

      {/* #13 & #14 Kitchen Expo Pacing & Load Throttling */}
      <section className="pnc-card">
        <h3 style={{ marginTop: 0 }}>Kitchen Expo / Pass Pacing &amp; Station Load Throttling</h3>
        <div style={{ display: "flex", gap: 8, flexWrap: "wrap", marginBottom: 10 }}>
          {stationsLoad.map((s) => (
            <span key={s.stationId} className={`pnc-badge ${s.isOverloaded ? "pnc-badge-revoked" : "pnc-badge-active"}`}>
              {s.stationId}: {s.pendingKotCount}/{s.maxPendingKots} KOTs {s.isOverloaded ? "(THROTTLED)" : "(OK)"}
            </span>
          ))}
        </div>
        {expoBoard.length === 0 ? (
          <small style={{ color: "var(--pnc-text-muted)" }}>No orders held at Kitchen Expo pass right now.</small>
        ) : (
          <table className="pnc-table">
            <thead><tr><th>Table</th><th>Status</th><th>Hold Countdown</th><th>Action</th></tr></thead>
            <tbody>
              {expoBoard.map((t) => (
                <tr key={t.orderId}>
                  <td><strong>{t.tableLabel}</strong></td>
                  <td><code>{t.pacingStatus}</code></td>
                  <td>{t.secondsUntilFastRelease}s</td>
                  <td>
                    <button type="button" className="pnc-btn pnc-btn-accent" onClick={() => void handlePingTrayReady(t.orderId)}>
                      Tray Ready -&gt; Ping Waiter
                    </button>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </section>

      {/* #18 & #19 Waitlist Queue, Deposit Reservations, Gift Cards & Meal Packs */}
      <section className="pnc-card">
        <h3 style={{ marginTop: 0 }}>Waitlist, Deposit Reservations, Gift Cards &amp; 20-Meal Packs</h3>
        <form onSubmit={handleJoinWaitlist} style={{ display: "flex", gap: 8, flexWrap: "wrap", marginBottom: 12 }}>
          <input className="pnc-input" style={{ flex: 1, minWidth: 160 }} value={wlGuest} onChange={(e) => setWlGuest(e.target.value)} placeholder="Guest Name (auto-masked)" required />
          <input className="pnc-input" style={{ maxWidth: 85 }} type="number" value={wlParty} onChange={(e) => setWlParty(e.target.value)} placeholder="Party" />
          <input className="pnc-input" style={{ maxWidth: 120 }} type="number" value={wlDeposit} onChange={(e) => setWlDeposit(e.target.value)} placeholder="Deposit INR" />
          <button type="submit" className="pnc-btn pnc-btn-accent">+ Add Waitlist / Deposit</button>
        </form>
        {waitlist.length > 0 && (
          <div style={{ display: "flex", gap: 8, flexWrap: "wrap", marginBottom: 12 }}>
            {waitlist.slice(0, 5).map((w) => (
              <div key={w.reservationId} className="pnc-kpi" style={{ padding: 10 }}>
                <strong>{w.guestNameMasked} ({w.partySize}p)</strong> &bull; {w.status}
                {w.depositAmountMinor > 0 ? ` • Dep: INR ${formatMoneyMajor(w.depositAmountMinor)}` : ""}
                {w.status === "WAITLISTED" && (
                  <button type="button" className="pnc-btn" style={{ marginTop: 6 }} onClick={() => void handlePingWaitlist(w.reservationId)}>
                    Ping &quot;Table Ready&quot;
                  </button>
                )}
              </div>
            ))}
          </div>
        )}

        <form onSubmit={handleIssueGiftCard} style={{ display: "flex", gap: 8, flexWrap: "wrap" }}>
          <input className="pnc-input" style={{ maxWidth: 140 }} value={gcCode} onChange={(e) => setGcCode(e.target.value)} placeholder="Gift Card Code" />
          <input className="pnc-input" style={{ maxWidth: 100 }} type="number" value={gcVal} onChange={(e) => setGcVal(e.target.value)} placeholder="INR" />
          <button type="submit" className="pnc-btn">Issue Gift Card</button>
          <input className="pnc-input" style={{ maxWidth: 130 }} value={mpCode} onChange={(e) => setMpCode(e.target.value)} placeholder="Meal Pack Prefix" />
          <button type="button" className="pnc-btn pnc-btn-accent" onClick={() => void handleIssueMealPack()}>Issue 20-Meal Pack</button>
        </form>
        <p style={{ fontSize: 12.5, color: "var(--pnc-text-muted)", marginBottom: 0 }}>
          Gift Cards: {giftCards.length} &bull; Meal Packs: {mealPacks.length}
          {deferredRecon ? ` • Deferred Unredeemed Liability: INR ${formatMoneyMajor(deferredRecon.unredeemedLiabilityRemainingMinor)}` : ""}
        </p>
      </section>

      {/* #21 Batch 2: Staff Attendance & Payroll Export + Manager Feature Self-Toggles */}
      <section className="pnc-card">
        <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", flexWrap: "wrap", gap: 8 }}>
          <h3 style={{ margin: 0 }}>Staff Attendance &amp; Payroll CSV Export</h3>
          <a className="pnc-btn pnc-btn-accent" href="/api/local-pos/attendance/payroll.csv" target="_blank" rel="noreferrer">
            Export Monthly Payroll (.csv)
          </a>
        </div>
        <p style={{ fontSize: 12.5, color: "var(--pnc-text-muted)" }}>
          Tracked Employees in Current Period: {payrollRows.length}
        </p>

        <h4>Manager On/Off Feature Self-Toggles (Strictly Scoped Within Admin :5500 Grant)</h4>
        <div style={{ display: "grid", gridTemplateColumns: "repeat(auto-fill, minmax(220px, 1fr))", gap: 8 }}>
          {modules.map((m) => (
            <div key={m.moduleKey} style={{ padding: 8, borderRadius: 8, border: "1px solid var(--pnc-border)", display: "flex", justifyContent: "space-between", alignItems: "center", fontSize: 12 }}>
              <div>
                <strong>{m.moduleKey}</strong>
                <div style={{ color: "var(--pnc-text-muted)", fontSize: 11 }}>{m.adminApproved ? "Admin Approved" : "Locked by Admin :5500"}</div>
              </div>
              <button
                type="button"
                className={`pnc-btn ${m.effectiveEnabled ? "pnc-btn-accent" : ""}`}
                disabled={!m.adminApproved}
                onClick={() => void handleManagerSelfToggle(m.moduleKey, !m.managerEnabledLocally)}
              >
                {m.effectiveEnabled ? "ON" : "OFF"}
              </button>
            </div>
          ))}
        </div>
      </section>
    </div>
  );
}
