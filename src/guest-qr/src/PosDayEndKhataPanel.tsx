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

const EXPENSE_CATEGORIES = [
  "ICE",
  "COOKING_GAS",
  "VEGETABLES_DAIRY",
  "STAFF_TEA_MEAL",
  "PACKAGING_EMERGENCY",
  "REPAIRS_MISC"
];

export function PosDayEndKhataPanel({ ownerPin, operatorToken }: Props) {
  const [shiftRecon, setShiftRecon] = useState<ShiftRevenueAndDrawerReconciliation | null>(null);
  const [hashValid, setHashValid] = useState<boolean>(true);
  const [vouchers, setVouchers] = useState<PettyCashVoucherRecord[]>([]);
  const [agingSummary, setAgingSummary] = useState<KhataAgingSummary | null>(null);
  const [agingAccounts, setAgingAccounts] = useState<KhataCustomerAgingRow[]>([]);
  const [unmaskedByCustomer, setUnmaskedByCustomer] = useState<Record<string, { fullName: string; phone: string }>>({});

  // Forms
  const [pcCategory, setPcCategory] = useState("ICE");
  const [pcAmountRupees, setPcAmountRupees] = useState("150.00");
  const [pcReason, setPcReason] = useState("");
  const [pcOverridePin, setPcOverridePin] = useState("");
  const [countedCashRupees, setCountedCashRupees] = useState("");
  const [closeResult, setCloseResult] = useState<string>("");
  const [repayAmounts, setRepayAmounts] = useState<Record<string, string>>({});
  const [repayMode, setRepayMode] = useState<Record<string, string>>({});
  const [statusMsg, setStatusMsg] = useState("");
  const [errMsg, setErrMsg] = useState("");

  async function refreshAll() {
    setErrMsg("");
    try {
      const headers = buildPosAuthHeaders(ownerPin, operatorToken);
      const [reconRes, khataRes] = await Promise.all([
        fetch("/api/local-pos/reconciliation/summary", { headers }),
        fetch("/api/local-pos/khata/aging", { headers })
      ]);

      if (reconRes.ok) {
        const rj = await reconRes.json();
        setShiftRecon(rj.shiftReconciliation);
        setHashValid(Boolean(rj.hashChainAllValid));
        setVouchers(rj.pettyCashVouchers ?? []);
      }

      if (khataRes.ok) {
        const kj = await khataRes.json();
        setAgingSummary(kj.summary);
        setAgingAccounts(kj.accounts ?? []);
      }
    } catch {
      setErrMsg("Could not refresh Day-End & Khata summary.");
    }
  }

  useEffect(() => {
    void refreshAll();
  }, [ownerPin, operatorToken]);

  async function handleIssuePettyCash(e: FormEvent) {
    e.preventDefault();
    setErrMsg("");
    setStatusMsg("");
    const amtMinor = Math.round(Number(pcAmountRupees) * 100);
    if (!Number.isFinite(amtMinor) || amtMinor <= 0) {
      setErrMsg("Enter a valid positive amount.");
      return;
    }

    try {
      const resp = await fetch("/api/local-pos/petty-cash", {
        method: "POST",
        headers: buildPosAuthHeaders(ownerPin, operatorToken),
        body: JSON.stringify({
          shiftId: shiftRecon?.shiftId ?? null,
          expenseCategory: pcCategory,
          amountMinor: amtMinor,
          reason: pcReason,
          receiptMediaId: null,
          managerOverridePin: pcOverridePin || null
        })
      });
      const json = await resp.json();
      if (!resp.ok) throw new Error(json.message || json.code || "Petty cash voucher denied.");
      setStatusMsg(`Issued Voucher ${json.voucherNumber} for INR ${formatMoneyMajor(json.amountMinor)} (${json.approvalStatus}).`);
      setPcReason("");
      setPcOverridePin("");
      await refreshAll();
    } catch (ex) {
      setErrMsg(ex instanceof Error ? ex.message : String(ex));
    }
  }

  async function handleBlindClose(e: FormEvent) {
    e.preventDefault();
    if (!shiftRecon) return;
    setErrMsg("");
    setCloseResult("");
    const cntMinor = Math.round(Number(countedCashRupees) * 100);
    try {
      const resp = await fetch(`/api/local-pos/shifts/${shiftRecon.shiftId}/blind-close`, {
        method: "POST",
        headers: buildPosAuthHeaders(ownerPin, operatorToken),
        body: JSON.stringify({ countedCashMinor: cntMinor })
      });
      const json = await resp.json();
      if (!resp.ok) throw new Error(json.message || "Shift close failed.");
      setCloseResult(
        `Shift Closed • Expected Drawer: INR ${formatMoneyMajor(json.expectedCashMinor)} | Counted: INR ${formatMoneyMajor(json.countedCashMinor)} | Variance: INR ${formatMoneyMajor(json.varianceMinor)}`
      );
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
          shiftId: shiftRecon?.shiftId ?? null,
          tenderMode: repayMode[accountId] ?? "CASH",
          amountPaidMinor: amtMinor
        })
      });
      const json = await resp.json();
      if (!resp.ok) throw new Error(json.message || "Khata repayment failed.");
      setStatusMsg(`Issued Receipt ${json.receiptNumber} • Remaining Balance INR ${formatMoneyMajor(json.balanceAfterMinor)}`);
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

  return (
    <div style={{ display: "grid", gap: 16 }}>
      {statusMsg && <div className="pnc-toast">{statusMsg}</div>}
      {closeResult && <div className="pnc-toast">{closeResult}</div>}
      {errMsg && <div className="pnc-toast pnc-toast-danger">{errMsg}</div>}

      {/* Shift & Accounting Conservation Strip */}
      <div className="pnc-kpi-grid">
        <div className="pnc-kpi">
          <div className="pnc-kpi-label">Today Food Sales (Excl. Khata)</div>
          <div className="pnc-kpi-value" style={{ fontSize: 20 }}>
            INR {formatMoneyMajor(shiftRecon?.todaySalesRevenueMinor ?? 0)}
          </div>
          <div style={{ fontSize: 11.5, color: "var(--pnc-text-muted)" }}>
            Hash Chain Integrity: {hashValid ? "VERIFIED" : "ALERT"}
          </div>
        </div>
        <div className="pnc-kpi">
          <div className="pnc-kpi-label">Cash In + Khata + Advances</div>
          <div className="pnc-kpi-value" style={{ fontSize: 19 }}>
            INR {formatMoneyMajor((shiftRecon?.todayCashSalesMinor ?? 0) + (shiftRecon?.khataCashCollectionsMinor ?? 0) + (shiftRecon?.cashAdvanceDepositsMinor ?? 0))}
          </div>
          <div style={{ fontSize: 11.5, color: "var(--pnc-text-muted)" }}>
            Sales: {formatMoneyMajor(shiftRecon?.todayCashSalesMinor ?? 0)} + Khata: {formatMoneyMajor(shiftRecon?.khataCashCollectionsMinor ?? 0)} + Adv: {formatMoneyMajor(shiftRecon?.cashAdvanceDepositsMinor ?? 0)}
          </div>
        </div>
        <div className="pnc-kpi">
          <div className="pnc-kpi-label">Petty Cash + Cash Refunds</div>
          <div className="pnc-kpi-value" style={{ fontSize: 19, color: "var(--pnc-danger)" }}>
            -INR {formatMoneyMajor((shiftRecon?.pettyCashPayoutsMinor ?? 0) + (shiftRecon?.cashRefundsTodayMinor ?? 0))}
          </div>
          <div style={{ fontSize: 11.5, color: "var(--pnc-text-muted)" }}>
            Petty Cash: {formatMoneyMajor(shiftRecon?.pettyCashPayoutsMinor ?? 0)} &bull; Refunds: {formatMoneyMajor(shiftRecon?.cashRefundsTodayMinor ?? 0)}
          </div>
        </div>
        <div className="pnc-kpi">
          <div className="pnc-kpi-label">Blind Close Status</div>
          <div className="pnc-kpi-value" style={{ fontSize: 18 }}>
            Float: INR {formatMoneyMajor(shiftRecon?.openingFloatMinor ?? 0)}
          </div>
          <div style={{ fontSize: 11.5, color: "var(--pnc-text-muted)" }}>
            Submit physical cash count below to reveal expected variance
          </div>
        </div>
      </div>

      {/* Petty Cash Voucher Issuance + Blind Shift Close */}
      <div style={{ display: "grid", gridTemplateColumns: "repeat(auto-fit, minmax(320px, 1fr))", gap: 16 }}>
        <section className="pnc-card">
          <h3 style={{ marginTop: 0 }}>Cash-Out / Petty Cash Voucher</h3>
          <form onSubmit={handleIssuePettyCash} style={{ display: "grid", gap: 8 }}>
            <select className="pnc-select" value={pcCategory} onChange={(e) => setPcCategory(e.target.value)}>
              {EXPENSE_CATEGORIES.map((c) => <option key={c} value={c}>{c}</option>)}
            </select>
            <input className="pnc-input" type="number" step="0.01" placeholder="Amount (INR)" value={pcAmountRupees} onChange={(e) => setPcAmountRupees(e.target.value)} required />
            <input className="pnc-input" placeholder="Mandatory expense reason (e.g. Ice block emergency)" value={pcReason} onChange={(e) => setPcReason(e.target.value)} required />
            <input className="pnc-input" type="password" placeholder="Manager Override PIN (if > threshold)" value={pcOverridePin} onChange={(e) => setPcOverridePin(e.target.value)} />
            <button type="submit" className="pnc-btn pnc-btn-accent">Issue Sequential PCV Voucher</button>
          </form>

          {vouchers.length > 0 && (
            <table className="pnc-table" style={{ marginTop: 12 }}>
              <thead><tr><th>Voucher</th><th>Category</th><th>Amount</th><th>Status</th></tr></thead>
              <tbody>
                {vouchers.map((v) => (
                  <tr key={v.voucherId}>
                    <td style={{ fontFamily: "monospace" }}>{v.voucherNumber}</td>
                    <td>{v.expenseCategory}<br /><small>{v.reason}</small></td>
                    <td>INR {formatMoneyMajor(v.amountMinor)}</td>
                    <td><span className="pnc-badge pnc-badge-accent">{v.approvalStatus}</span></td>
                  </tr>
                ))}
              </tbody>
            </table>
          )}
        </section>

        <section className="pnc-card">
          <h3 style={{ marginTop: 0 }}>Blind Shift Close &amp; Audit Export</h3>
          <p style={{ fontSize: 12.5, color: "var(--pnc-text-muted)", marginTop: 0 }}>
            Expected Drawer = Opening Float + Cash Sales + Cash Khata Collections &minus; Cash Refunds &minus; Petty Cash Payouts.
          </p>
          <form onSubmit={handleBlindClose} style={{ display: "grid", gap: 10 }}>
            <input className="pnc-input" type="number" step="0.01" placeholder="Counted Drawer Cash (INR)" value={countedCashRupees} onChange={(e) => setCountedCashRupees(e.target.value)} required />
            <div style={{ display: "flex", gap: 8, flexWrap: "wrap" }}>
              <button type="submit" className="pnc-btn pnc-btn-accent" disabled={!shiftRecon}>Submit Blind Count &amp; Close Shift</button>
              <a className="pnc-btn" href="/api/local-pos/reconciliation/export.csv">Download Shifts CSV</a>
            </div>
          </form>
        </section>
      </div>

      {/* Khata Aging Dashboard */}
      <section className="pnc-card">
        <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", flexWrap: "wrap", gap: 10, marginBottom: 12 }}>
          <h3 style={{ margin: 0 }}>Khata / Corporate Credit Aging Dashboard</h3>
          {agingSummary && (
            <div style={{ display: "flex", gap: 8, flexWrap: "wrap" }}>
              <span className="pnc-badge pnc-badge-active">0-15d: INR {formatMoneyMajor(agingSummary.bucket0To15DaysMinor)}</span>
              <span className="pnc-badge pnc-badge-accent">16-30d: INR {formatMoneyMajor(agingSummary.bucket16To30DaysMinor)}</span>
              <span className="pnc-badge pnc-badge-accent">31-60d: INR {formatMoneyMajor(agingSummary.bucket31To60DaysMinor)}</span>
              <span className="pnc-badge pnc-badge-revoked">60+d: INR {formatMoneyMajor(agingSummary.bucket60PlusDaysMinor)}</span>
            </div>
          )}
        </div>

        <table className="pnc-table">
          <thead>
            <tr><th>Customer (Masked PII)</th><th>Outstanding / Limit</th><th>0-15d / 16-30d / 31-60d / 60+d</th><th>Collect Payment</th></tr>
          </thead>
          <tbody>
            {agingAccounts.map((acc) => {
              const revealed = unmaskedByCustomer[acc.customerId];
              return (
                <tr key={acc.khataAccountId}>
                  <td>
                    <strong>{revealed ? revealed.fullName : acc.maskedName}</strong><br />
                    <small>{revealed ? revealed.phone : acc.maskedPhone}</small>{" "}
                    {!revealed && (
                      <button type="button" className="pnc-btn" style={{ padding: "2px 8px", fontSize: 11 }} onClick={() => void handleRevealPhone(acc.customerId)}>
                        Unmask 60s
                      </button>
                    )}
                  </td>
                  <td>
                    INR {formatMoneyMajor(acc.currentBalanceMinor)} / {formatMoneyMajor(acc.creditLimitMinor)}<br />
                    <span className="pnc-badge pnc-badge-accent">{acc.status}</span>
                  </td>
                  <td style={{ fontSize: 12 }}>
                    {formatMoneyMajor(acc.bucket0To15DaysMinor)} / {formatMoneyMajor(acc.bucket16To30DaysMinor)} / {formatMoneyMajor(acc.bucket31To60DaysMinor)} / {formatMoneyMajor(acc.bucket60PlusDaysMinor)}
                  </td>
                  <td>
                    <div style={{ display: "flex", gap: 6, flexWrap: "wrap", alignItems: "center" }}>
                      <input
                        className="pnc-input"
                        style={{ maxWidth: 100 }}
                        type="number"
                        step="0.01"
                        placeholder="Amt INR"
                        value={repayAmounts[acc.khataAccountId] ?? ""}
                        onChange={(e) => setRepayAmounts((p) => ({ ...p, [acc.khataAccountId]: e.target.value }))}
                      />
                      <select
                        className="pnc-select"
                        style={{ maxWidth: 95 }}
                        value={repayMode[acc.khataAccountId] ?? "CASH"}
                        onChange={(e) => setRepayMode((p) => ({ ...p, [acc.khataAccountId]: e.target.value }))}
                      >
                        <option value="CASH">CASH</option>
                        <option value="UPI">UPI</option>
                        <option value="BANK_NEFT">NEFT</option>
                      </select>
                      <button type="button" className="pnc-btn pnc-btn-accent" onClick={() => void handleCollectRepayment(acc.khataAccountId)}>
                        Settle (KH)
                      </button>
                    </div>
                  </td>
                </tr>
              );
            })}
            {agingAccounts.length === 0 && (
              <tr><td colSpan={4} style={{ color: "var(--pnc-text-muted)" }}>No Khata credit accounts provisioned yet for this outlet.</td></tr>
            )}
          </tbody>
        </table>
      </section>
    </div>
  );
}
