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
import {
  buildPosAuthHeaders,
  formatMoneyMajor,
  type KhataAgingSummary,
  type KhataCustomerAgingRow,
  type PettyCashVoucherRecord,
  type ShiftRevenueAndDrawerReconciliation
} from "./types";

interface Props {
  ownerPin: string;
  operatorToken?: string;
}

const EXPENSE_CATEGORIES = ["INGREDIENTS", "ICE_MILK_EMERGENCY", "REPAIR_MAINTENANCE", "TIPS_ADVANCE", "MISC"];

export function PosDayEndKhataPanel({ ownerPin, operatorToken }: Props) {
  const [shiftRecon, setShiftRecon] = useState<ShiftRevenueAndDrawerReconciliation | null>(null);
  const [activeShiftId, setActiveShiftId] = useState<string | null>(null);
  const [openFloatRupees, setOpenFloatRupees] = useState("2000");
  const [vouchers, setVouchers] = useState<PettyCashVoucherRecord[]>([]);
  const [agingSummary, setAgingSummary] = useState<KhataAgingSummary | null>(null);
  const [agingAccounts, setAgingAccounts] = useState<KhataCustomerAgingRow[]>([]);
  const [hashValid, setHashValid] = useState<boolean>(true);
  const [gstr1, setGstr1] = useState<Record<string, unknown> | null>(null);
  const [unmaskedByCustomer, setUnmaskedByCustomer] = useState<Record<string, { fullName: string; phone: string }>>({});

  // Petty Cash form
  const [pcCategory, setPcCategory] = useState("ICE_MILK_EMERGENCY");
  const [pcAmountRupees, setPcAmountRupees] = useState("");
  const [pcReason, setPcReason] = useState("");
  const [pcOverridePin, setPcOverridePin] = useState("");

  // Blind close & repayment
  const [countedCashRupees, setCountedCashRupees] = useState("");
  const [closeResult, setCloseResult] = useState<string>("");
  const [repayAmounts, setRepayAmounts] = useState<Record<string, string>>({});
  const [repayMode, setRepayMode] = useState<Record<string, string>>({});

  // Add Khata Customer
  const [showAddKhata, setShowAddKhata] = useState(false);
  const [newKhataName, setNewKhataName] = useState("");
  const [newKhataPhone, setNewKhataPhone] = useState("");
  const [newKhataLimitRupees, setNewKhataLimitRupees] = useState("25000");

  const [statusMsg, setStatusMsg] = useState("");
  const [errMsg, setErrMsg] = useState("");

  async function refreshAll() {
    setErrMsg("");
    try {
      const headers = buildPosAuthHeaders(ownerPin, operatorToken);
      const [rResp, kResp, stResp, gResp] = await Promise.all([
        fetch("/api/local-pos/reconciliation/summary", { headers }),
        fetch("/api/local-pos/khata/aging", { headers }),
        fetch("/api/local-pos/status", { headers }),
        fetch("/api/local-pos/accounting/gstr1-summary", { headers })
      ]);

      if (stResp.ok) {
        const sj = await stResp.json();
        setActiveShiftId(sj.activeShift?.shiftId ?? null);
      }
      if (rResp.ok) {
        const rj = await rResp.json();
        setShiftRecon(rj.shiftReconciliation ?? null);
        setVouchers(rj.pettyCashVouchers ?? []);
        setHashValid(Boolean(rj.hashChainAllValid));
      }
      if (kResp.ok) {
        const kj = await kResp.json();
        setAgingSummary(kj.summary ?? null);
        setAgingAccounts(kj.accounts ?? []);
      }
      if (gResp.ok) {
        setGstr1(await gResp.json());
      }
    } catch {
      setErrMsg("Day-End reconciliation endpoint unreachable.");
    }
  }

  useEffect(() => {
    void refreshAll();
  }, [ownerPin, operatorToken]);

  async function handleOpenShift(e: FormEvent) {
    e.preventDefault();
    setErrMsg("");
    setStatusMsg("");
    const floatMinor = Math.round(Number(openFloatRupees || "0") * 100);
    if (!Number.isFinite(floatMinor) || floatMinor < 0) {
      setErrMsg("Enter a valid non-negative opening cash float.");
      return;
    }
    try {
      const resp = await fetch("/api/local-pos/shifts/open", {
        method: "POST",
        headers: buildPosAuthHeaders(ownerPin, operatorToken),
        body: JSON.stringify({ openingFloatMinor: floatMinor, terminalId: null })
      });
      const json = await resp.json();
      if (!resp.ok) throw new Error(json.message || json.code || "Could not open register shift.");
      setStatusMsg(`Register Shift Opened cleanly • Opening Float: ${formatRsFromMinor(floatMinor)}`);
      await refreshAll();
    } catch (ex) {
      setErrMsg(ex instanceof Error ? ex.message : String(ex));
    }
  }

  async function handleIssuePettyCash(e: FormEvent) {
    e.preventDefault();
    setErrMsg("");
    setStatusMsg("");
    const amtMinor = Math.round(Number(pcAmountRupees || "0") * 100);
    if (!Number.isFinite(amtMinor) || amtMinor <= 0) {
      setErrMsg("Enter a valid positive amount in INR.");
      return;
    }

    try {
      const resp = await fetch("/api/local-pos/petty-cash", {
        method: "POST",
        headers: buildPosAuthHeaders(ownerPin, operatorToken),
        body: JSON.stringify({
          shiftId: activeShiftId ?? shiftRecon?.shiftId ?? null,
          expenseCategory: pcCategory,
          amountMinor: amtMinor,
          reason: pcReason,
          receiptMediaId: null,
          managerOverridePin: pcOverridePin.trim() || null
        })
      });
      const json = await resp.json();
      if (!resp.ok) throw new Error(json.message || json.code || "Petty cash voucher denied.");
      setStatusMsg(`Issued Immutable Voucher ${json.voucherNumber} (${formatRsFromMinor(json.amountMinor)})`);
      setPcAmountRupees("");
      setPcReason("");
      setPcOverridePin("");
      await refreshAll();
    } catch (ex) {
      setErrMsg(ex instanceof Error ? ex.message : String(ex));
    }
  }

  async function handleBlindClose(e: FormEvent) {
    e.preventDefault();
    const closeId = activeShiftId ?? shiftRecon?.shiftId;
    if (!closeId) {
      setErrMsg("No active shift found to close. Open a Register Shift first.");
      return;
    }
    setErrMsg("");
    setCloseResult("");
    const countedMinor = Math.round(Number(countedCashRupees || "0") * 100);
    try {
      const resp = await fetch(`/api/local-pos/shifts/${closeId}/blind-close`, {
        method: "POST",
        headers: buildPosAuthHeaders(ownerPin, operatorToken),
        body: JSON.stringify({ countedCashMinor: countedMinor })
      });
      const json = await resp.json();
      if (!resp.ok) throw new Error(json.message || "Shift close failed.");
      setCloseResult(
        `Shift Closed • Counted: ${formatRsFromMinor(json.countedCashMinor ?? countedMinor)} • Expected: ${formatRsFromMinor(json.expectedCashMinor ?? 0)} • Variance: ${formatRsFromMinor(json.varianceMinor ?? 0)}`
      );
      setCountedCashRupees("");
      await refreshAll();
    } catch (ex) {
      setErrMsg(ex instanceof Error ? ex.message : String(ex));
    }
  }

  async function handleAddKhataCustomer(e: FormEvent) {
    e.preventDefault();
    setErrMsg("");
    setStatusMsg("");
    try {
      const resp = await fetch("/api/local-pos/khata/customers", {
        method: "POST",
        headers: buildPosAuthHeaders(ownerPin, operatorToken),
        body: JSON.stringify({
          customerName: newKhataName.trim(),
          phone: newKhataPhone.trim(),
          creditLimitMinor: Math.round(Number(newKhataLimitRupees || "25000") * 100),
          paymentTermsDays: 30
        })
      });
      const json = await resp.json();
      if (!resp.ok) throw new Error(json.message || json.code || "Could not enroll Khata account.");
      setStatusMsg(`Khata Account Enrolled: ${json.customer?.maskedName ?? newKhataName}`);
      setNewKhataName("");
      setNewKhataPhone("");
      setShowAddKhata(false);
      await refreshAll();
    } catch (ex) {
      setErrMsg(ex instanceof Error ? ex.message : String(ex));
    }
  }

  async function handleCollectRepayment(accountId: string) {
    setErrMsg("");
    setStatusMsg("");
    const amtMinor = Math.round(Number(repayAmounts[accountId] ?? "0") * 100);
    if (!Number.isFinite(amtMinor) || amtMinor <= 0) {
      setErrMsg("Enter a valid Khata repayment amount.");
      return;
    }

    try {
      const resp = await fetch(`/api/local-pos/khata/${accountId}/repay`, {
        method: "POST",
        headers: buildPosAuthHeaders(ownerPin, operatorToken),
        body: JSON.stringify({
          shiftId: activeShiftId ?? shiftRecon?.shiftId ?? null,
          tenderMode: repayMode[accountId] ?? "CASH",
          amountPaidMinor: amtMinor
        })
      });
      const json = await resp.json();
      if (!resp.ok) throw new Error(json.message || "Khata repayment failed.");
      setStatusMsg(`Issued Receipt ${json.receiptNumber} • Remaining Balance ${formatRsFromMinor(json.balanceAfterMinor)}`);
      setRepayAmounts((p) => ({ ...p, [accountId]: "" }));
      await refreshAll();
    } catch (ex) {
      setErrMsg(ex instanceof Error ? ex.message : String(ex));
    }
  }

  async function handleRevealPhone(customerId: string) {
    setErrMsg("");
    try {
      const resp = await fetch("/api/local-pos/khata/unmask-phone", {
        method: "POST",
        headers: buildPosAuthHeaders(ownerPin, operatorToken),
        body: JSON.stringify({ customerId, reasonCode: "KHATA_COLLECTION_CALL" })
      });
      const json = await resp.json();
      if (!resp.ok) throw new Error(json.message || "Only Owner / authorized Manager can unmask customer PII.");
      setUnmaskedByCustomer((prev) => ({ ...prev, [customerId]: { fullName: json.fullName, phone: json.phone } }));
      setTimeout(() => {
        setUnmaskedByCustomer((prev) => {
          const copy = { ...prev };
          delete copy[customerId];
          return copy;
        });
      }, 60_000);
    } catch (ex) {
      setErrMsg(ex instanceof Error ? ex.message : String(ex));
    }
  }

  async function triggerAuthExport(path: string, filename: string) {
    setErrMsg("");
    setStatusMsg("");
    const res = await downloadAuthenticatedPosFile(path, filename, ownerPin, operatorToken);
    if (!res.ok) {
      setErrMsg(res.error || `Failed downloading ${filename}`);
    } else {
      setStatusMsg(`Exported ${filename} cleanly.`);
    }
  }

  return (
    <div style={{ display: "grid", gap: 16 }}>
      {statusMsg && <div className="pnc-toast">{statusMsg}</div>}
      {closeResult && <div className="pnc-toast">{closeResult}</div>}
      {errMsg && <div className="pnc-toast pnc-toast-danger">{errMsg}</div>}

      {/* Shift Control & Accounting Conservation Strip */}
      <section className="pnc-card">
        <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", flexWrap: "wrap", gap: 12, marginBottom: 14 }}>
          <div>
            <h2 style={{ margin: 0, fontSize: 20 }}>Day-End Reconciliation, Petty Cash &amp; Khata Ledger</h2>
            <small style={{ color: "var(--pnc-text-muted)" }}>
              SHA-256 Invoice Hash Chain: <strong style={{ color: hashValid ? "var(--pnc-emerald)" : "var(--pnc-danger)" }}>{hashValid ? "VERIFIED" : "ALERT"}</strong>
              {" "} &bull; {activeShiftId ? "Register Shift OPEN" : "No Shift Currently Open"}
            </small>
          </div>
          {!activeShiftId && (
            <form onSubmit={handleOpenShift} style={{ display: "flex", gap: 8, alignItems: "center", flexWrap: "wrap" }}>
              <input
                className="pnc-input pnc-input-sm"
                style={{ width: 150 }}
                type="number"
                step="1"
                value={openFloatRupees}
                onChange={(e) => setOpenFloatRupees(e.target.value)}
                placeholder="Opening Float ₹"
              />
              <button type="submit" className="pnc-btn pnc-btn-emerald">Open Register Shift</button>
            </form>
          )}
        </div>

        <div className="pnc-grid-4">
          <div className="pnc-kpi">
            <div className="pnc-kpi-label">Today Food Sales (Excl. Khata)</div>
            <div className="pnc-kpi-value">{formatRsFromMinor(shiftRecon?.todaySalesRevenueMinor ?? 0)}</div>
          </div>
          <div className="pnc-kpi">
            <div className="pnc-kpi-label">Cash In + Khata + Advances</div>
            <div className="pnc-kpi-value" style={{ color: "var(--pnc-emerald)" }}>
              {formatRsFromMinor((shiftRecon?.todayCashSalesMinor ?? 0) + (shiftRecon?.khataCashCollectionsMinor ?? 0) + (shiftRecon?.cashAdvanceDepositsMinor ?? 0))}
            </div>
            <div style={{ fontSize: 11.5, color: "var(--pnc-text-muted)", marginTop: 4 }}>
              Sales: {formatMoneyMajor(shiftRecon?.todayCashSalesMinor ?? 0)} + Khata: {formatMoneyMajor(shiftRecon?.khataCashCollectionsMinor ?? 0)}
            </div>
          </div>
          <div className="pnc-kpi">
            <div className="pnc-kpi-label">Petty Cash + Cash Refunds</div>
            <div className="pnc-kpi-value" style={{ color: "var(--pnc-danger)" }}>
              -{formatRsFromMinor((shiftRecon?.pettyCashPayoutsMinor ?? 0) + (shiftRecon?.cashRefundsTodayMinor ?? 0))}
            </div>
          </div>
          <div className="pnc-kpi">
            <div className="pnc-kpi-label">Opening Cash Float</div>
            <div className="pnc-kpi-value">{formatRsFromMinor(shiftRecon?.openingFloatMinor ?? 0)}</div>
          </div>
        </div>
      </section>

      {/* Petty Cash + Blind Shift Close & ERP Exports */}
      <div className="pnc-grid-2">
        <section className="pnc-card">
          <h3 style={{ marginTop: 0 }}>Cash-Out / Petty Cash Voucher</h3>
          <form onSubmit={handleIssuePettyCash} style={{ display: "grid", gap: 8 }}>
            <select className="pnc-select" value={pcCategory} onChange={(e) => setPcCategory(e.target.value)}>
              {EXPENSE_CATEGORIES.map((c) => <option key={c} value={c}>{c}</option>)}
            </select>
            <input className="pnc-input" type="number" step="0.01" placeholder="Amount (₹ INR)" value={pcAmountRupees} onChange={(e) => setPcAmountRupees(e.target.value)} required />
            <input className="pnc-input" placeholder="Mandatory expense reason (e.g. Ice block emergency)" value={pcReason} onChange={(e) => setPcReason(e.target.value)} required />
            <input className="pnc-input" type="password" placeholder="Manager Override PIN (if > threshold)" value={pcOverridePin} onChange={(e) => setPcOverridePin(e.target.value)} />
            <button type="submit" className="pnc-btn pnc-btn-accent" disabled={!activeShiftId && !shiftRecon}>Issue Sequential PCV Voucher</button>
          </form>

          {vouchers.length > 0 && (
            <div className="pnc-table-wrap" style={{ marginTop: 12 }}>
              <table className="pnc-table">
                <thead><tr><th>Voucher</th><th>Category</th><th>Amount</th><th>Status</th></tr></thead>
                <tbody>
                  {vouchers.map((v) => (
                    <tr key={v.voucherId}>
                      <td className="pnc-mono">{v.voucherNumber}</td>
                      <td>{v.expenseCategory}<br /><small>{v.reason}</small></td>
                      <td className="pnc-mono">{formatRsFromMinor(v.amountMinor)}</td>
                      <td><span className="pnc-badge pnc-badge-gold">{v.approvalStatus}</span></td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </section>

        <section className="pnc-card">
          <h3 style={{ marginTop: 0 }}>Blind Shift Close &amp; Authenticated Tax Exports</h3>
          <p style={{ fontSize: 12.5, color: "var(--pnc-text-muted)", marginTop: 0 }}>
            Expected Drawer = Opening Float + Cash Sales + Cash Khata Collections &minus; Cash Refunds &minus; Petty Cash Payouts.
          </p>
          <form onSubmit={handleBlindClose} style={{ display: "grid", gap: 10 }}>
            <input className="pnc-input" type="number" step="0.01" placeholder="Counted Physical Drawer Cash (₹)" value={countedCashRupees} onChange={(e) => setCountedCashRupees(e.target.value)} required />
            <button type="submit" className="pnc-btn pnc-btn-primary" disabled={!activeShiftId}>
              {activeShiftId ? "Submit Blind Count & Close Shift" : "Open a Shift Above to Blind-Close"}
            </button>
          </form>

          <hr style={{ border: "none", borderTop: "1px solid var(--pnc-border)", margin: "16px 0" }} />
          <div className="pnc-label">Authenticated ERP &amp; Tax Downloads</div>
          <div style={{ display: "flex", gap: 8, flexWrap: "wrap", marginTop: 8 }}>
            <button type="button" className="pnc-btn pnc-btn-sm" onClick={() => void triggerAuthExport("/api/local-pos/reconciliation/export.csv", "pinnacle-dayend-shifts.csv")}>
              Shift Recon CSV
            </button>
            <button type="button" className="pnc-btn pnc-btn-sm pnc-btn-accent" onClick={() => void triggerAuthExport("/api/local-pos/accounting/tally-xml", "pinnacle-tallyprime.xml")}>
              TallyPrime XML
            </button>
            <button type="button" className="pnc-btn pnc-btn-sm pnc-btn-accent" onClick={() => void triggerAuthExport("/api/local-pos/accounting/zoho-csv", "pinnacle-zohobooks.csv")}>
              Zoho Books CSV
            </button>
          </div>
          {gstr1 && (
            <div style={{ marginTop: 10, padding: 10, borderRadius: 8, background: "var(--pnc-surface-low)", fontSize: 12.5 }}>
              <strong>GSTR-1 Summary:</strong> B2B Entries: {Array.isArray(gstr1.b2bSection4A) ? gstr1.b2bSection4A.length : 0} &bull;
              B2CS Taxable: {formatRsFromMinor(Number(gstr1.b2cSmallTaxableMinor ?? 0))}
            </div>
          )}
        </section>
      </div>

      {/* Khata Aging Dashboard + Enroll Customer */}
      <section className="pnc-card">
        <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", flexWrap: "wrap", gap: 10, marginBottom: 12 }}>
          <h3 style={{ margin: 0 }}>Khata / Corporate Credit Aging Dashboard</h3>
          <div style={{ display: "flex", gap: 8, flexWrap: "wrap", alignItems: "center" }}>
            {agingSummary && (
              <>
                <span className="pnc-badge pnc-badge-emerald">0-15d: {formatRsFromMinor(agingSummary.bucket0To15DaysMinor)}</span>
                <span className="pnc-badge pnc-badge-gold">16-30d: {formatRsFromMinor(agingSummary.bucket16To30DaysMinor)}</span>
                <span className="pnc-badge pnc-badge-gold">31-60d: {formatRsFromMinor(agingSummary.bucket31To60DaysMinor)}</span>
                <span className="pnc-badge pnc-badge-danger">60+d: {formatRsFromMinor(agingSummary.bucket60PlusDaysMinor)}</span>
              </>
            )}
            <button type="button" className="pnc-btn pnc-btn-sm pnc-btn-primary" onClick={() => setShowAddKhata(!showAddKhata)}>
              {showAddKhata ? "Close Form" : "+ Add Khata Account"}
            </button>
          </div>
        </div>

        {showAddKhata && (
          <form onSubmit={handleAddKhataCustomer} style={{ display: "grid", gridTemplateColumns: "repeat(auto-fit, minmax(170px, 1fr))", gap: 8, marginBottom: 14, padding: 12, borderRadius: 10, background: "var(--pnc-surface-low)" }}>
            <input className="pnc-input pnc-input-sm" placeholder="Customer / Corporate Name" value={newKhataName} onChange={(e) => setNewKhataName(e.target.value)} required />
            <input className="pnc-input pnc-input-sm" placeholder="Mobile Phone (+91...)" value={newKhataPhone} onChange={(e) => setNewKhataPhone(e.target.value)} required />
            <input className="pnc-input pnc-input-sm" type="number" placeholder="Credit Limit ₹" value={newKhataLimitRupees} onChange={(e) => setNewKhataLimitRupees(e.target.value)} required />
            <button type="submit" className="pnc-btn pnc-btn-sm pnc-btn-emerald">Create Encrypted Account</button>
          </form>
        )}

        <div className="pnc-table-wrap">
          <table className="pnc-table">
            <thead>
              <tr><th>Customer (DPDP Masked PII)</th><th>Outstanding / Limit</th><th>Aging (0-15 / 16-30 / 31-60 / 60+d)</th><th>Collect Repayment</th></tr>
            </thead>
            <tbody>
              {agingAccounts.length === 0 ? (
                <tr><td colSpan={4} style={{ color: "var(--pnc-text-muted)" }}>No Khata credit accounts enrolled yet. Click &ldquo;+ Add Khata Account&rdquo; above.</td></tr>
              ) : (
                agingAccounts.map((acc) => {
                  const revealed = unmaskedByCustomer[acc.customerId];
                  return (
                    <tr key={acc.khataAccountId}>
                      <td>
                        <strong>{revealed ? revealed.fullName : acc.maskedName}</strong><br />
                        <small>{revealed ? revealed.phone : acc.maskedPhone}</small>{" "}
                        {!revealed && (
                          <button type="button" className="pnc-btn pnc-btn-sm" onClick={() => void handleRevealPhone(acc.customerId)}>
                            Unmask 60s
                          </button>
                        )}
                      </td>
                      <td className="pnc-mono">
                        {formatRsFromMinor(acc.currentBalanceMinor)} / {formatRsFromMinor(acc.creditLimitMinor)}<br />
                        <span className="pnc-badge pnc-badge-gold">{acc.status}</span>
                      </td>
                      <td className="pnc-mono" style={{ fontSize: 12 }}>
                        {formatMoneyMajor(acc.bucket0To15DaysMinor)} / {formatMoneyMajor(acc.bucket16To30DaysMinor)} / {formatMoneyMajor(acc.bucket31To60DaysMinor)} / {formatMoneyMajor(acc.bucket60PlusDaysMinor)}
                      </td>
                      <td>
                        <div style={{ display: "flex", gap: 6, flexWrap: "wrap", alignItems: "center" }}>
                          <input
                            className="pnc-input pnc-input-sm"
                            style={{ maxWidth: 100 }}
                            type="number"
                            step="0.01"
                            placeholder="Amt ₹"
                            value={repayAmounts[acc.khataAccountId] ?? ""}
                            onChange={(e) => setRepayAmounts((p) => ({ ...p, [acc.khataAccountId]: e.target.value }))}
                          />
                          <select
                            className="pnc-select pnc-select-sm"
                            style={{ maxWidth: 92 }}
                            value={repayMode[acc.khataAccountId] ?? "CASH"}
                            onChange={(e) => setRepayMode((p) => ({ ...p, [acc.khataAccountId]: e.target.value }))}
                          >
                            <option value="CASH">CASH</option>
                            <option value="UPI">UPI</option>
                            <option value="CARD">CARD</option>
                          </select>
                          <button type="button" className="pnc-btn pnc-btn-sm pnc-btn-accent" onClick={() => void handleCollectRepayment(acc.khataAccountId)}>
                            Settle
                          </button>
                        </div>
                      </td>
                    </tr>
                  );
                })
              )}
            </tbody>
          </table>
        </div>
      </section>
    </div>
  );
}
