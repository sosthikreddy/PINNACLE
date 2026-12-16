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
import type { ClientAuthSession, LicenseRequestRecord, PublicPlansCatalog } from "../types";

interface Props {
  session: ClientAuthSession;
  plans: PublicPlansCatalog | null;
  currentRequest: LicenseRequestRecord | null;
  preselectedPosId?: string;
  onRefreshState: () => Promise<void>;
  onGoToDownloads: () => void;
}

export function LicenseWizardView({
  session,
  plans,
  currentRequest,
  preselectedPosId,
  onRefreshState,
  onGoToDownloads
}: Props) {
  const [posProfile, setPosProfile] = useState(
    currentRequest?.posProfile || preselectedPosId || "FULL_DINE_IN_TABLE"
  );
  const [enabledModules, setEnabledModules] = useState<string[]>(
    currentRequest?.requestedModules ?? ["pos_core", "kds", "menu_media", "qr_ordering", "ebill"]
  );
  const [outletName, setOutletName] = useState(
    currentRequest?.outletName || session.restaurantBrandName
  );
  const [terminals, setTerminals] = useState<Record<string, number>>(
    currentRequest?.terminalCounts ?? {
      Owner: 1,
      Manager: 2,
      Cashier: 2,
      Captain: 4,
      KitchenStaff: 2,
      Employee: 15
    }
  );
  const [notes, setNotes] = useState(currentRequest?.requirementsNotes ?? "");
  const [planType, setPlanType] = useState<"FREE_TRIAL" | "PAID_PREMIUM">("FREE_TRIAL");
  const [billingCycle, setBillingCycle] = useState<"MONTHLY" | "ANNUAL">("MONTHLY");
  const [paymentGateway, setPaymentGateway] = useState("RAZORPAY");
  const [savedRequestId, setSavedRequestId] = useState<string>(currentRequest?.requestId ?? "");
  const [busy, setBusy] = useState(false);
  const [msg, setMsg] = useState("");
  const [err, setErr] = useState("");

  useEffect(() => {
    if (currentRequest) {
      setPosProfile(currentRequest.posProfile);
      setEnabledModules(currentRequest.requestedModules);
      setOutletName(currentRequest.outletName);
      setTerminals(currentRequest.terminalCounts ?? terminals);
      setNotes(currentRequest.requirementsNotes ?? "");
      setSavedRequestId(currentRequest.requestId);
    } else if (preselectedPosId) {
      const found = plans?.posVariants.find((p) => p.id === preselectedPosId);
      if (found) {
        setPosProfile(found.id);
        setEnabledModules(found.recommendedModules);
      }
    }
  }, [currentRequest?.requestId, preselectedPosId]);

  function handleSelectPos(posId: string) {
    setPosProfile(posId);
    const variant = plans?.posVariants.find((p) => p.id === posId);
    if (variant) setEnabledModules(variant.recommendedModules);
  }

  function toggleModule(modId: string) {
    if (modId === "pos_core") return;
    setEnabledModules((prev) =>
      prev.includes(modId) ? prev.filter((x) => x !== modId) : [...prev, modId]
    );
  }

  async function handleSaveRequirements(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    setErr("");
    setMsg("");
    try {
      const resp = await fetch("/api/v1/client/license-request", {
        method: "POST",
        headers: {
          "Content-Type": "application/json",
          Authorization: `Bearer ${session.accessToken}`
        },
        body: JSON.stringify({
          posProfile,
          enabledModules,
          terminalCounts: terminals,
          requirementsNotes: notes,
          primaryOutletName: outletName
        })
      });
      const json = (await resp.json()) as { requestId?: string; error?: string; status?: string };
      if (!resp.ok) throw new Error(json.error || "Failed saving requirements.");
      setSavedRequestId(json.requestId ?? "");
      await onRefreshState();
      setMsg("Requirements saved. Now confirm Free Trial or Complete Payment below to submit your request.");
    } catch (ex) {
      setErr(ex instanceof Error ? ex.message : String(ex));
    } finally {
      setBusy(false);
    }
  }

  async function handleConfirmPaymentOrTrial() {
    if (!savedRequestId) {
      setErr("Save your POS requirements first.");
      return;
    }
    setBusy(true);
    setErr("");
    setMsg("");
    try {
      const variant = plans?.posVariants.find((v) => v.id === posProfile);
      const monthlyInrMinor = (variant?.monthlyPriceInr ?? 3499) * 100;
      const amountMinor =
        planType === "FREE_TRIAL"
          ? 0
          : billingCycle === "ANNUAL"
            ? monthlyInrMinor * 10
            : monthlyInrMinor;

      const resp = await fetch("/api/v1/client/license-request/submit", {
        method: "POST",
        headers: {
          "Content-Type": "application/json",
          Authorization: `Bearer ${session.accessToken}`
        },
        body: JSON.stringify({
          requestId: savedRequestId,
          planType,
          billingCycle: planType === "FREE_TRIAL" ? "TRIAL" : billingCycle,
          paymentGateway: planType === "FREE_TRIAL" ? "TRIAL_ZERO" : paymentGateway,
          paymentAmountMinor: amountMinor
        })
      });
      const json = (await resp.json()) as {
        status?: string;
        autoApproved?: boolean;
        licenseKey?: string;
        error?: string;
        message?: string;
      };
      if (!resp.ok) throw new Error(json.message || json.error || "Submission failed.");
      await onRefreshState();
      if (json.autoApproved) {
        setMsg(`Instant approval completed! License Key issued (${json.licenseKey}). Software downloads are unlocked.`);
      } else {
        setMsg("Submitted! Status is now PENDING_APPROVAL. Downloads unlock automatically once reviewed by Platform Operations.");
      }
    } catch (ex) {
      setErr(ex instanceof Error ? ex.message : String(ex));
    } finally {
      setBusy(false);
    }
  }

  const reqStatus = currentRequest?.status;
  const isLocked =
    reqStatus === "PENDING_APPROVAL" ||
    reqStatus === "APPROVED_AWAITING_ACTIVATION" ||
    reqStatus === "ACTIVE";

  const selectedPlan = plans?.posVariants.find((p) => p.id === posProfile);
  const trialDays = plans?.defaultTrialDays ?? 14;

  return (
    <div style={{ display: "grid", gap: 18 }}>
      {reqStatus && (
        <div className={`alert ${reqStatus === "REJECTED" ? "error" : reqStatus === "ACTIVE" || reqStatus === "APPROVED_AWAITING_ACTIVATION" ? "ok" : "warn"}`}>
          <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", flexWrap: "wrap", gap: 12 }}>
            <div>
              <strong>Current Application Status: {reqStatus}</strong>
              {currentRequest?.rejectionReason && (
                <div style={{ marginTop: 4 }}>
                  Reason: {currentRequest.rejectionReason}
                  {currentRequest.refundStatus === "REFUND_TRIGGERED" && " (Payment refund automatically triggered)"}
                </div>
              )}
            </div>
            {(reqStatus === "APPROVED_AWAITING_ACTIVATION" || reqStatus === "ACTIVE") && (
              <button type="button" className="btn btn-primary" onClick={onGoToDownloads}>
                Open Software &amp; License Downloads
              </button>
            )}
          </div>
        </div>
      )}

      {msg && <div className="alert ok">{msg}</div>}
      {err && <div className="alert error">{err}</div>}

      <form className="glass-card" onSubmit={handleSaveRequirements}>
        <span className="eyebrow">Stage 3</span>
        <h2 className="section-title">Configure POS Requirements</h2>
        <p className="subtitle" style={{ marginBottom: 16 }}>
          Choose your restaurant POS tier, active modules, and device terminal count.
        </p>

        <div className="grid-3" style={{ marginBottom: 16 }}>
          {(plans?.posVariants ?? []).map((p) => {
            const active = posProfile === p.id;
            return (
              <button
                key={p.id}
                type="button"
                disabled={isLocked}
                onClick={() => handleSelectPos(p.id)}
                className="glass-card kpi-card"
                style={{
                  textAlign: "left",
                  cursor: isLocked ? "not-allowed" : "pointer",
                  borderColor: active ? "var(--accent)" : undefined,
                  boxShadow: active ? "0 0 0 2px var(--accent-soft)" : undefined
                }}
              >
                <div style={{ display: "flex", justifyContent: "space-between" }}>
                  <span className={`pill ${active ? "accent" : "muted"}`}>{p.id.replaceAll("_", " ")}</span>
                  <strong>INR {p.monthlyPriceInr}/mo</strong>
                </div>
                <strong style={{ marginTop: 6 }}>{p.displayName}</strong>
                <span className="subtitle" style={{ fontSize: 12.5 }}>{p.description}</span>
              </button>
            );
          })}
        </div>

        <div className="form-grid-2">
          <div className="field">
            <label>Primary Outlet Display Name</label>
            <input value={outletName} onChange={(e) => setOutletName(e.target.value)} disabled={isLocked} required />
          </div>
          <div className="field">
            <label>Special Hardware / Outlet Notes</label>
            <input
              value={notes}
              onChange={(e) => setNotes(e.target.value)}
              disabled={isLocked}
              placeholder="e.g., 2 kitchen printers + QR standees"
            />
          </div>
        </div>

        <div style={{ margin: "12px 0 16px" }}>
          <label style={{ fontSize: 12.5, fontWeight: 700, display: "block", marginBottom: 8 }}>Select POS Modules</label>
          <div style={{ display: "grid", gridTemplateColumns: "repeat(auto-fit, minmax(240px, 1fr))", gap: 8 }}>
            {(plans?.addOnModules ?? []).map((m) => (
              <label key={m.id} className="glass-card" style={{ padding: "10px 12px", display: "flex", alignItems: "center", gap: 10, cursor: isLocked || m.required ? "default" : "pointer" }}>
                <input
                  type="checkbox"
                  checked={enabledModules.includes(m.id)}
                  disabled={isLocked || m.required}
                  onChange={() => toggleModule(m.id)}
                />
                <span style={{ fontSize: 13 }}>{m.label}</span>
              </label>
            ))}
          </div>
        </div>

        <div style={{ marginBottom: 16 }}>
          <label style={{ fontSize: 12.5, fontWeight: 700, display: "block", marginBottom: 8 }}>Device Seats / Android App Terminals</label>
          <div style={{ display: "grid", gridTemplateColumns: "repeat(auto-fit, minmax(130px, 1fr))", gap: 10 }}>
            {Object.entries(terminals).map(([role, count]) => (
              <div key={role} className="field" style={{ marginBottom: 0 }}>
                <label>{role}</label>
                <input
                  type="number"
                  min={1}
                  max={200}
                  disabled={isLocked}
                  value={count}
                  onChange={(e) =>
                    setTerminals((prev) => ({ ...prev, [role]: Math.max(1, Number(e.target.value) || 1) }))
                  }
                />
              </div>
            ))}
          </div>
        </div>

        {!isLocked && (
          <button type="submit" className="btn btn-secondary" disabled={busy}>
            {busy ? "Saving..." : savedRequestId ? "Update Saved Requirements" : "Save Requirements & Proceed to Plan Selection"}
          </button>
        )}
      </form>

      {savedRequestId && (!reqStatus || reqStatus === "DRAFT" || reqStatus === "PENDING_PAYMENT" || reqStatus === "REJECTED") && (
        <div className="glass-card glass-card-strong">
          <span className="eyebrow">Stage 4</span>
          <h2 className="section-title">Choose Trial or Complete Payment</h2>
          <p className="subtitle" style={{ marginBottom: 14 }}>
            Your requirements are ready. Start a {trialDays}-day free trial or pay via Razorpay / Stripe to submit your license request.
          </p>

          <div className="grid-2" style={{ marginBottom: 16 }}>
            <button
              type="button"
              className="glass-card kpi-card"
              onClick={() => setPlanType("FREE_TRIAL")}
              style={{
                textAlign: "left",
                cursor: "pointer",
                borderColor: planType === "FREE_TRIAL" ? "var(--accent)" : undefined
              }}
            >
              <span className="pill ok">Free Evaluation</span>
              <h3>Start {trialDays}-Day Free Trial</h3>
              <p className="subtitle" style={{ fontSize: 13 }}>Full features for {trialDays} days. Trial clock starts only when you activate on your restaurant PC.</p>
              <strong>INR 0.00 today</strong>
            </button>

            <button
              type="button"
              className="glass-card kpi-card"
              onClick={() => setPlanType("PAID_PREMIUM")}
              style={{
                textAlign: "left",
                cursor: "pointer",
                borderColor: planType === "PAID_PREMIUM" ? "var(--accent)" : undefined
              }}
            >
              <span className="pill accent">Full Annual / Monthly License</span>
              <h3>Pay Premium Plan</h3>
              <p className="subtitle" style={{ fontSize: 13 }}>Commercial license via Razorpay or Stripe. Automatic refund protection if denied.</p>
              <strong>
                INR {billingCycle === "ANNUAL" ? (selectedPlan?.monthlyPriceInr ?? 3499) * 10 : selectedPlan?.monthlyPriceInr ?? 3499}{" "}
                / {billingCycle === "ANNUAL" ? "year (2 mos free)" : "month"}
              </strong>
            </button>
          </div>

          {planType === "PAID_PREMIUM" && (
            <div className="form-grid-2" style={{ marginBottom: 14 }}>
              <div className="field">
                <label>Billing Cycle</label>
                <select value={billingCycle} onChange={(e) => setBillingCycle(e.target.value as "MONTHLY" | "ANNUAL")}>
                  <option value="MONTHLY">Monthly Plan</option>
                  <option value="ANNUAL">Annual Plan (2 Months Free)</option>
                </select>
              </div>
              <div className="field">
                <label>Payment Gateway Checkout</label>
                <select value={paymentGateway} onChange={(e) => setPaymentGateway(e.target.value)}>
                  <option value="RAZORPAY">Razorpay (UPI / Cards / Netbanking)</option>
                  <option value="STRIPE">Stripe International Cards</option>
                </select>
              </div>
            </div>
          )}

          <button type="button" className="btn btn-primary" disabled={busy} onClick={handleConfirmPaymentOrTrial}>
            {busy
              ? "Submitting..."
              : planType === "FREE_TRIAL"
                ? `Confirm ${trialDays}-Day Free Trial & Submit Request`
                : `Pay via ${paymentGateway} & Submit License Request`}
          </button>
        </div>
      )}
    </div>
  );
}
