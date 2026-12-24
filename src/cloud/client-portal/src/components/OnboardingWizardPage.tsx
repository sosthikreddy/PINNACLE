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

import React, { useEffect, useMemo, useState } from "react";
import {
  createVerifiedBillingOrder,
  currencyForJurisdiction,
  fetchBusinessProfiles,
  fetchLicenseRequest,
  fetchPublicPlans,
  fetchSoftwareDownloads,
  formatMoneyMinor,
  formatUtcDateTime,
  saveLicenseDraft,
  submitFreeTrialRequest
} from "../api";
import { AppLink, useCustomerRouter } from "../router";
import type {
  BillingOrderResponse,
  BusinessProfilePreset,
  ClientLicenseRequestRecord,
  ClientSession,
  PublicPlansCatalog,
  SoftwareDownloadsResponse,
  TerminalCounts
} from "../types";
import {
  AlertIcon,
  ArrowRightIcon,
  CheckCircleIcon,
  CopyIcon,
  DownloadIcon,
  KeyIcon,
  ShieldCheckIcon
} from "./Icons";

const EMPTY_COUNTS: TerminalCounts = {
  owner: 1,
  manager: 1,
  cashier: 1,
  captain: 2,
  kitchenStaff: 1,
  employee: 2
};

export const OnboardingWizardPage: React.FC<{ session: ClientSession }> = ({ session }) => {
  const { query } = useCustomerRouter();
  const [plans, setPlans] = useState<PublicPlansCatalog | null>(null);
  const [presets, setPresets] = useState<BusinessProfilePreset[]>([]);
  const [existingReq, setExistingReq] = useState<ClientLicenseRequestRecord | null>(null);
  const [downloads, setDownloads] = useState<SoftwareDownloadsResponse | null>(null);
  const [selectedPreset, setSelectedPreset] = useState<string>(query.get("preset") || "FULL_DINING");
  const [posProfile, setPosProfile] = useState<string>(query.get("plan") || "FULL_DINE_IN_TABLE");
  const [outletName, setOutletName] = useState<string>(`${session.restaurantBrandName} Main`);
  const [outletCount, setOutletCount] = useState<number>(1);
  const [hardwareNotes, setHardwareNotes] = useState<string>("1x Windows Master Hub, 1x LAN ESC/POS Printer");
  const [enabledModules, setEnabledModules] = useState<string[]>(["pos_core", "kds", "owner_remote_approvals"]);
  const [terminalCounts, setTerminalCounts] = useState<TerminalCounts>(EMPTY_COUNTS);
  const [billingMode, setBillingMode] = useState<"FREE_TRIAL" | "MONTHLY" | "ANNUAL">("FREE_TRIAL");
  const [selectedGateway, setSelectedGateway] = useState<string>("RAZORPAY");
  const [orderResult, setOrderResult] = useState<BillingOrderResponse | null>(null);
  const [loading, setLoading] = useState(true);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");

  const loadAll = async () => {
    setLoading(true);
    setError("");
    try {
      const [planRes, presetRes, reqRes, dlRes] = await Promise.all([
        fetchPublicPlans(),
        fetchBusinessProfiles(),
        fetchLicenseRequest(session.accessToken),
        fetchSoftwareDownloads(session.accessToken).catch(() => null)
      ]);
      setPlans(planRes);
      setPresets(presetRes);
      setDownloads(dlRes);
      if (planRes.supportedGateways?.length > 0) {
        setSelectedGateway(planRes.supportedGateways[0]);
      }
      if (planRes.posVariants?.length > 0 && !planRes.posVariants.some((v) => v.id === posProfile)) {
        setPosProfile(planRes.posVariants[0].id);
      }

      if (reqRes.exists && reqRes.request) {
        const r = reqRes.request;
        setExistingReq(r);
        setOutletName(r.outletName || outletName);
        setPosProfile(r.posProfile || posProfile);
        setOutletCount(Math.max(1, r.outletCountRequested || 1));
        setHardwareNotes(r.requirementsNotes || hardwareNotes);
        if (r.requestedModules?.length) {
          setEnabledModules(Array.from(new Set(["pos_core", ...r.requestedModules])));
        }
        if (r.terminalCounts) {
          setTerminalCounts({
            owner: r.terminalCounts.owner ?? 1,
            manager: r.terminalCounts.manager ?? 1,
            cashier: r.terminalCounts.cashier ?? 1,
            captain: r.terminalCounts.captain ?? 2,
            kitchenStaff: r.terminalCounts.kitchenStaff ?? 1,
            employee: r.terminalCounts.employee ?? 2
          });
        }
      }
    } catch (e) {
      setError(e instanceof Error ? e.message : "Could not load onboarding workspace");
    } finally {
      setLoading(false);
    }
  };

  useEffect(() => {
    void loadAll();
  }, [session.accessToken]);

  const applyPreset = (preset: BusinessProfilePreset) => {
    setSelectedPreset(preset.id);
    if (preset.legacyPosProfile) {
      setPosProfile(preset.legacyPosProfile);
    }
    if (preset.recommendedModules?.length) {
      setEnabledModules(Array.from(new Set(["pos_core", ...preset.recommendedModules])));
    }
  };

  const toggleModule = (modId: string, required: boolean) => {
    if (required) return;
    setEnabledModules((prev) =>
      prev.includes(modId) ? prev.filter((id) => id !== modId) : [...prev, modId]
    );
  };

  const adjustSeat = (key: keyof TerminalCounts, delta: number) => {
    setTerminalCounts((prev) => ({
      ...prev,
      [key]: Math.max(key === "owner" ? 1 : 0, (prev[key] ?? 0) + delta)
    }));
  };

  const totalSeats = useMemo(
    () => Object.values(terminalCounts).reduce((acc, n) => acc + (n || 0), 0),
    [terminalCounts]
  );

  const selectedVariant = useMemo(
    () => plans?.posVariants.find((v) => v.id === posProfile) ?? plans?.posVariants[0],
    [plans, posProfile]
  );

  const handleSaveDraft = async (): Promise<string | null> => {
    setBusy(true);
    setError("");
    setNotice("");
    try {
      const saved = await saveLicenseDraft(session.accessToken, {
        posProfile,
        enabledModules: Array.from(new Set(["pos_core", ...enabledModules.map((m) => m.toLowerCase())])),
        terminalCounts,
        requirementsNotes: hardwareNotes,
        primaryOutletName: outletName.trim() || `${session.restaurantBrandName} Main`,
        outletCountRequested: Math.max(1, outletCount)
      });
      setNotice(`Draft configuration saved (Request ${saved.requestId}).`);
      const refreshed = await fetchLicenseRequest(session.accessToken);
      if (refreshed.exists && refreshed.request) {
        setExistingReq(refreshed.request);
      }
      return saved.requestId;
    } catch (e) {
      setError(e instanceof Error ? e.message : "Could not save license draft");
      return null;
    } finally {
      setBusy(false);
    }
  };

  const handleActivateTrial = async () => {
    const reqId = existingReq?.requestId ?? (await handleSaveDraft());
    if (!reqId) return;
    setBusy(true);
    setError("");
    setNotice("");
    try {
      const res = await submitFreeTrialRequest(session.accessToken, {
        requestId: reqId,
        billingCycle: "FREE_TRIAL"
      });
      setNotice(
        res.autoApproved
          ? `Free Trial activated (${res.trialDays} days). License Key: ${res.licenseKey || "Issued"}.`
          : `Trial submitted (${res.status}) and queued for platform operator review.`
      );
      await loadAll();
    } catch (e) {
      setError(e instanceof Error ? e.message : "Could not activate free trial");
    } finally {
      setBusy(false);
    }
  };

  const handleCreateCheckoutOrder = async () => {
    const reqId = existingReq?.requestId ?? (await handleSaveDraft());
    if (!reqId) return;
    setBusy(true);
    setError("");
    setNotice("");
    try {
      const order = await createVerifiedBillingOrder(session.accessToken, {
        requestId: reqId,
        billingCycle: billingMode === "ANNUAL" ? "ANNUAL" : "MONTHLY",
        paymentGateway: selectedGateway
      });
      setOrderResult(order);
      setNotice(order.message);
      await loadAll();
    } catch (e) {
      setError(e instanceof Error ? e.message : "Could not initiate payment order");
    } finally {
      setBusy(false);
    }
  };

  if (loading) {
    return <div className="pnc-card">Loading Onboarding Wizard and POS catalogs...</div>;
  }

  const currency = currencyForJurisdiction(session.jurisdictionPackId);
  const trialDays = plans?.defaultTrialDays ?? 14;
  const estMonthlyMajor =
    currency === "INR" ? (selectedVariant?.monthlyPriceInr ?? 1999) : (selectedVariant?.monthlyPriceUsd ?? 29);

  return (
    <div style={{ display: "flex", flexDirection: "column", gap: 20 }}>
      <div style={{ display: "flex", justifyContent: "space-between", alignItems: "flex-end", gap: 12, flexWrap: "wrap" }}>
        <div>
          <span className="pnc-eyebrow">Outlet Provisioning Wizard</span>
          <h1 style={{ fontSize: 28, marginTop: 8 }}>Customer Onboarding &amp; POS Configuration</h1>
        </div>
        {existingReq && (
          <div style={{ display: "flex", gap: 8, alignItems: "center" }}>
            <span className="pnc-badge pnc-badge-blue pnc-mono">{existingReq.status}</span>
            <span className="pnc-mono" style={{ fontSize: 12, color: "var(--pnc-subtle)" }}>
              ID: {existingReq.requestId.slice(0, 8)}
            </span>
          </div>
        )}
      </div>

      {error && (
        <div className="pnc-alert pnc-alert-error" role="alert">
          <AlertIcon size={18} />
          <span>{error}</span>
        </div>
      )}
      {notice && (
        <div className="pnc-alert pnc-alert-success">
          <CheckCircleIcon size={18} />
          <span>{notice}</span>
        </div>
      )}

      {/* Step 1: Hospitality Format */}
      <section className="pnc-card">
        <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", gap: 8, marginBottom: 14 }}>
          <div>
            <h2 style={{ fontSize: 18 }}>1. Restaurant Profile &amp; Hospitality Format</h2>
            <div style={{ fontSize: 13, color: "var(--pnc-muted)" }}>
              Select a vertical preset to pre-fill recommended POS workflow and modules.
            </div>
          </div>
          <span className="pnc-badge pnc-badge-slate">{presets.length} Presets</span>
        </div>

        <div className="pnc-grid-3" style={{ gap: 10 }}>
          {presets.map((p) => {
            const active = selectedPreset === p.id;
            return (
              <button
                key={p.id}
                type="button"
                onClick={() => applyPreset(p)}
                className="pnc-card"
                style={{
                  textAlign: "left",
                  padding: 12,
                  cursor: "pointer",
                  border: active ? "2px solid var(--pnc-navy)" : "1px solid var(--pnc-border)",
                  background: active ? "var(--pnc-gold-soft)" : "var(--pnc-surface)"
                }}
              >
                <div style={{ fontWeight: 700, fontSize: 14 }}>{p.displayName}</div>
                <div style={{ fontSize: 12, color: "var(--pnc-muted)", marginTop: 4 }}>{p.description}</div>
              </button>
            );
          })}
        </div>

        <div className="pnc-grid-3" style={{ marginTop: 16, gap: 12 }}>
          <div className="pnc-field">
            <label className="pnc-label" htmlFor="onb-outlet-name">Primary Outlet Name</label>
            <input
              id="onb-outlet-name"
              className="pnc-input"
              value={outletName}
              onChange={(e) => setOutletName(e.target.value)}
            />
          </div>
          <div className="pnc-field">
            <label className="pnc-label" htmlFor="onb-outlet-count">Requested Outlets</label>
            <input
              id="onb-outlet-count"
              className="pnc-input"
              type="number"
              min={1}
              max={250}
              value={outletCount}
              onChange={(e) => setOutletCount(Math.max(1, Number(e.target.value) || 1))}
            />
          </div>
          <div className="pnc-field">
            <label className="pnc-label" htmlFor="onb-hw-notes">Hardware &amp; Floor Notes</label>
            <input
              id="onb-hw-notes"
              className="pnc-input"
              value={hardwareNotes}
              onChange={(e) => setHardwareNotes(e.target.value)}
            />
          </div>
        </div>
      </section>

      {/* Step 2 & 3: POS Edition, Modules, and Seat Counters */}
      <div className="pnc-grid-2" style={{ alignItems: "start" }}>
        <section className="pnc-card">
          <h2 style={{ fontSize: 18 }}>2. POS Edition &amp; Add-On Modules</h2>
          <p style={{ fontSize: 13, color: "var(--pnc-muted)", marginTop: 4, marginBottom: 14 }}>
            Backed directly by <code className="pnc-mono">/api/v1/public/plans</code>.
          </p>

          <div style={{ display: "flex", flexDirection: "column", gap: 8 }}>
            {(plans?.posVariants ?? []).map((v) => {
              const selected = posProfile === v.id;
              return (
                <label
                  key={v.id}
                  style={{
                    display: "flex",
                    justifyContent: "space-between",
                    alignItems: "center",
                    gap: 10,
                    padding: 12,
                    borderRadius: 10,
                    border: selected ? "2px solid var(--pnc-navy)" : "1px solid var(--pnc-border)",
                    background: selected ? "var(--pnc-surface-low)" : "var(--pnc-surface)",
                    cursor: "pointer"
                  }}
                >
                  <div style={{ display: "flex", gap: 10, alignItems: "flex-start" }}>
                    <input
                      type="radio"
                      name="posVariant"
                      checked={selected}
                      onChange={() => setPosProfile(v.id)}
                      style={{ marginTop: 3 }}
                    />
                    <div>
                      <div style={{ fontWeight: 700, fontSize: 14 }}>{v.displayName}</div>
                      <div style={{ fontSize: 12, color: "var(--pnc-muted)" }}>{v.description}</div>
                    </div>
                  </div>
                  <div className="pnc-mono" style={{ fontWeight: 700, fontSize: 12.5, whiteSpace: "nowrap" }}>
                    {currency === "INR" ? `INR ${v.monthlyPriceInr}` : `$${v.monthlyPriceUsd}`}/mo
                  </div>
                </label>
              );
            })}
          </div>

          <h3 style={{ fontSize: 15, marginTop: 18, marginBottom: 10 }}>POS Add-On Modules</h3>
          <div className="pnc-grid-2" style={{ gap: 8 }}>
            {(plans?.addOnModules ?? []).map((mod) => {
              const checked = enabledModules.includes(mod.id);
              return (
                <label
                  key={mod.id}
                  style={{
                    display: "flex",
                    alignItems: "center",
                    gap: 8,
                    padding: 10,
                    borderRadius: 8,
                    border: "1px solid var(--pnc-border)",
                    background: checked ? "var(--pnc-blue-soft)" : "var(--pnc-surface)",
                    cursor: mod.required ? "default" : "pointer",
                    fontSize: 13
                  }}
                >
                  <input
                    type="checkbox"
                    checked={checked}
                    disabled={mod.required}
                    onChange={() => toggleModule(mod.id, mod.required)}
                  />
                  <span style={{ fontWeight: 600 }}>{mod.label}</span>
                </label>
              );
            })}
          </div>
        </section>

        <section className="pnc-card">
          <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", marginBottom: 14 }}>
            <div>
              <h2 style={{ fontSize: 18 }}>3. Device Seat Allocation</h2>
              <div style={{ fontSize: 13, color: "var(--pnc-muted)" }}>
                Allocated LAN &amp; Android roles per outlet.
              </div>
            </div>
            <span className="pnc-badge pnc-badge-blue">{totalSeats} Devices</span>
          </div>

          <div style={{ display: "flex", flexDirection: "column", gap: 10 }}>
            {(
              [
                ["owner", "Owner Portal & Mobile Pulse"],
                ["manager", "Manager Shift Terminals"],
                ["cashier", "Windows Master Hub & Billing Counters"],
                ["captain", "Captain Ordering Handhelds"],
                ["kitchenStaff", "KDS Kitchen Display Tablets"],
                ["employee", "Attendance Roster Kiosks"]
              ] as Array<[keyof TerminalCounts, string]>
            ).map(([roleKey, roleLabel]) => (
              <div
                key={roleKey}
                style={{
                  display: "flex",
                  justifyContent: "space-between",
                  alignItems: "center",
                  padding: "10px 12px",
                  borderRadius: 8,
                  background: "var(--pnc-surface-low)"
                }}
              >
                <span style={{ fontSize: 13.5, fontWeight: 600 }}>{roleLabel}</span>
                <div style={{ display: "flex", alignItems: "center", gap: 8 }}>
                  <button
                    type="button"
                    className="pnc-btn pnc-btn-secondary pnc-btn-sm"
                    aria-label={`Decrease ${roleLabel}`}
                    onClick={() => adjustSeat(roleKey, -1)}
                  >
                    −
                  </button>
                  <span className="pnc-mono" style={{ minWidth: 24, textAlign: "center", fontWeight: 700 }}>
                    {terminalCounts[roleKey]}
                  </span>
                  <button
                    type="button"
                    className="pnc-btn pnc-btn-secondary pnc-btn-sm"
                    aria-label={`Increase ${roleLabel}`}
                    onClick={() => adjustSeat(roleKey, 1)}
                  >
                    +
                  </button>
                </div>
              </div>
            ))}
          </div>

          <div style={{ marginTop: 16 }}>
            <button
              type="button"
              className="pnc-btn pnc-btn-secondary"
              style={{ width: "100%" }}
              disabled={busy}
              onClick={() => void handleSaveDraft()}
            >
              {busy ? "Saving Draft..." : "Save Configuration Draft"}
            </button>
          </div>
        </section>
      </div>

      {/* Step 4: Free Trial vs Verified Commercial Checkout */}
      <section className="pnc-card">
        <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", gap: 12, flexWrap: "wrap", marginBottom: 16 }}>
          <div>
            <h2 style={{ fontSize: 18 }}>4. Billing Frequency &amp; Activation</h2>
            <div style={{ fontSize: 13, color: "var(--pnc-muted)" }}>
              Choose a {trialDays}-day hardware-bound trial or initiate a server-verified commercial order.
            </div>
          </div>

          <div style={{ display: "inline-flex", border: "1px solid var(--pnc-border)", borderRadius: 10, padding: 3 }}>
            {(["FREE_TRIAL", "MONTHLY", "ANNUAL"] as const).map((mode) => (
              <button
                key={mode}
                type="button"
                className={`pnc-btn pnc-btn-sm ${billingMode === mode ? "pnc-btn-primary" : "pnc-btn-ghost"}`}
                onClick={() => setBillingMode(mode)}
              >
                {mode === "FREE_TRIAL" ? `Trial (${trialDays}d)` : mode === "MONTHLY" ? "Monthly" : "Annual (-20%)"}
              </button>
            ))}
          </div>
        </div>

        <div className="pnc-grid-2">
          <div className="pnc-card" style={{ borderColor: "#eed68a", background: "var(--pnc-gold-soft)" }}>
            <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", marginBottom: 10 }}>
              <span style={{ fontWeight: 700, display: "inline-flex", alignItems: "center", gap: 6 }}>
                <ShieldCheckIcon size={17} /> Free Trial Activation
              </span>
              <span className="pnc-badge pnc-badge-gold">No Card Required</span>
            </div>
            <p style={{ fontSize: 13, color: "var(--pnc-ink)", margin: "0 0 12px" }}>
              Provisions a {trialDays}-day trial for <strong>{outletName}</strong>. Your trial expiration timestamp
              is issued and tracked consistently across the Control Plane and Local Hub.
            </p>
            {existingReq?.licenseKey && (
              <div className="pnc-key-box" style={{ marginBottom: 12 }}>
                <span className="pnc-key-text">{existingReq.licenseKey}</span>
                <button
                  type="button"
                  className="pnc-btn pnc-btn-secondary pnc-btn-sm"
                  style={{ flexShrink: 0 }}
                  onClick={() => void navigator.clipboard?.writeText(existingReq.licenseKey || "")}
                >
                  <CopyIcon size={13} /> Copy
                </button>
              </div>
            )}
            <button
              type="button"
              className="pnc-btn pnc-btn-primary"
              disabled={busy}
              onClick={() => void handleActivateTrial()}
            >
              Activate {trialDays}-Day Free Trial <ArrowRightIcon size={15} />
            </button>
          </div>

          <div className="pnc-card">
            <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", marginBottom: 10 }}>
              <span style={{ fontWeight: 700, display: "inline-flex", alignItems: "center", gap: 6 }}>
                <KeyIcon size={17} /> Verified Commercial Checkout
              </span>
              <span className="pnc-badge pnc-badge-blue">Server-Verified Only</span>
            </div>
            <p style={{ fontSize: 13, color: "var(--pnc-muted)", margin: "0 0 12px" }}>
              Commercial pricing is computed exclusively by the Control Plane and marked <code className="pnc-mono">PAID</code>{" "}
              only after cryptographic payment gateway webhook confirmation — never from client form data.
            </p>

            <div className="pnc-field" style={{ marginBottom: 12 }}>
              <label className="pnc-label" htmlFor="onb-gateway">Payment Gateway Provider</label>
              <select
                id="onb-gateway"
                className="pnc-select"
                value={selectedGateway}
                onChange={(e) => setSelectedGateway(e.target.value)}
              >
                {(plans?.supportedGateways ?? ["RAZORPAY", "STRIPE"]).map((gw) => (
                  <option key={gw} value={gw}>{gw}</option>
                ))}
              </select>
            </div>

            <div style={{ fontSize: 13, marginBottom: 12 }}>
              Base Edition Estimate:{" "}
              <strong>
                {currency} {estMonthlyMajor * outletCount}/mo ({outletCount} outlet{outletCount > 1 ? "s" : ""})
              </strong>
            </div>

            {orderResult && (
              <div className="pnc-alert pnc-alert-info" style={{ marginBottom: 12 }}>
                <AlertIcon size={16} />
                <div>
                  Order <code className="pnc-mono">{orderResult.gatewayOrderRef}</code> • Amount{" "}
                  <strong>{formatMoneyMinor(orderResult.expectedAmountMinor, orderResult.currencyCode)}</strong> •
                  Status: <strong>{orderResult.status}</strong>
                </div>
              </div>
            )}

            <button
              type="button"
              className="pnc-btn pnc-btn-secondary"
              disabled={busy}
              onClick={() => void handleCreateCheckoutOrder()}
            >
              Create Server Checkout Order ({billingMode === "FREE_TRIAL" ? "MONTHLY" : billingMode})
            </button>
          </div>
        </div>
      </section>

      {/* Step 5: Downloads & Completion */}
      <section className="pnc-card-dark">
        <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", gap: 12, flexWrap: "wrap" }}>
          <div>
            <span className="pnc-badge pnc-badge-gold">Step 5 • Software &amp; Hub Activation</span>
            <h2 style={{ color: "#ffffff", fontSize: 20, marginTop: 8 }}>
              {downloads?.unlocked ? "Software Installers Unlocked" : "Awaiting License Approval"}
            </h2>
            <p style={{ color: "#cbd5e1", fontSize: 13.5, marginTop: 4 }}>
              {downloads?.message || "Activate your free trial or complete verified payment to unlock signed installers."}
            </p>
            {existingReq?.expiresAtUtc && (
              <div className="pnc-mono" style={{ fontSize: 12, color: "#fed65b", marginTop: 4 }}>
                Trial / Plan Expiration: {formatUtcDateTime(existingReq.expiresAtUtc)}
              </div>
            )}
          </div>
          <div style={{ display: "flex", gap: 10, flexWrap: "wrap" }}>
            <AppLink to="/portal/downloads" className="pnc-btn pnc-btn-gold">
              <DownloadIcon size={16} /> Open Downloads Vault
            </AppLink>
            <AppLink to="/portal/licenses" className="pnc-btn pnc-btn-secondary">
              Inspect License &amp; Kit
            </AppLink>
          </div>
        </div>
      </section>
    </div>
  );
};
