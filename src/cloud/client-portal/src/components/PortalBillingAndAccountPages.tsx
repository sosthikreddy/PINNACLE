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

import React, { useEffect, useState } from "react";
import {
  changeOwnerPassword,
  createSupportTicket,
  createVerifiedBillingOrder,
  fetchActivationKit,
  fetchBillingHistory,
  fetchLicenseRequest,
  fetchOutlets,
  fetchPublicPlans,
  fetchSoftwareDownloads,
  fetchSupportTickets,
  fetchTenantDevices,
  formatMoneyMinor,
  formatUtcDateTime,
  saveLicenseDraft
} from "../api";
import { AppLink } from "../router";
import type {
  BillingTransactionItem,
  ClientLicenseRequestRecord,
  ClientSession,
  PublicPlansCatalog,
  SoftwareDownloadsResponse,
  SupportTicketItem,
  TenantDeviceItem,
  TenantOutletSummary
} from "../types";
import {
  AlertIcon,
  CheckCircleIcon,
  CopyIcon,
  DownloadIcon,
  KeyIcon
} from "./Icons";

export const SubscriptionPage: React.FC<{ session: ClientSession }> = ({ session }) => {
  const [req, setReq] = useState<ClientLicenseRequestRecord | null>(null);
  const [plans, setPlans] = useState<PublicPlansCatalog | null>(null);
  const [selectedProfile, setSelectedProfile] = useState("");
  const [selectedModules, setSelectedModules] = useState<string[]>([]);
  const [loading, setLoading] = useState(true);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");

  const load = async () => {
    setLoading(true);
    setError("");
    try {
      const [lr, p] = await Promise.all([
        fetchLicenseRequest(session.accessToken),
        fetchPublicPlans()
      ]);
      setPlans(p);
      if (lr.exists && lr.request) {
        setReq(lr.request);
        setSelectedProfile(lr.request.posProfile);
        setSelectedModules(lr.request.requestedModules);
      }
    } catch (e) {
      setError(e instanceof Error ? e.message : "Could not load subscription overview");
    } finally {
      setLoading(false);
    }
  };

  useEffect(() => {
    void load();
  }, [session.accessToken]);

  const handlePlanChange = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!req) return;
    setSaving(true);
    setError("");
    setNotice("");
    try {
      await saveLicenseDraft(session.accessToken, {
        posProfile: selectedProfile || req.posProfile,
        enabledModules: Array.from(new Set(["pos_core", ...selectedModules.map((m) => m.toLowerCase())])),
        terminalCounts: {
          owner: req.terminalCounts.owner ?? 1,
          manager: req.terminalCounts.manager ?? 1,
          cashier: req.terminalCounts.cashier ?? 1,
          captain: req.terminalCounts.captain ?? 2,
          kitchenStaff: req.terminalCounts.kitchenStaff ?? 1,
          employee: req.terminalCounts.employee ?? 2
        },
        requirementsNotes: req.requirementsNotes || "Plan update from Customer Portal",
        primaryOutletName: req.outletName,
        outletCountRequested: Math.max(1, req.outletCountRequested || 1)
      });
      setNotice("Subscription edition and module configuration updated cleanly.");
      await load();
    } catch (err) {
      setError(err instanceof Error ? err.message : "Could not save plan changes");
    } finally {
      setSaving(false);
    }
  };

  if (loading) return <div className="pnc-card">Loading subscription overview...</div>;

  return (
    <div style={{ display: "flex", flexDirection: "column", gap: 20 }}>
      <div style={{ display: "flex", justifyContent: "space-between", alignItems: "flex-end", flexWrap: "wrap", gap: 12 }}>
        <div>
          <h1 style={{ fontSize: 26 }}>Subscription Overview &amp; Plan Changes</h1>
          <div style={{ fontSize: 13.5, color: "var(--pnc-muted)" }}>
            Review active entitlement plan, billing cycle, and modify POS edition or add-on modules.
          </div>
        </div>
        <AppLink to="/portal/onboarding" className="pnc-btn pnc-btn-secondary pnc-btn-sm">
          Open Full Wizard
        </AppLink>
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

      {!req ? (
        <div className="pnc-card">
          <h2 style={{ fontSize: 18 }}>No Subscription Request Provisioned Yet</h2>
          <p style={{ color: "var(--pnc-muted)", marginTop: 6 }}>
            Complete the onboarding wizard to activate a free trial or create a commercial subscription order.
          </p>
          <AppLink to="/portal/onboarding" className="pnc-btn pnc-btn-primary">
            Start Onboarding Wizard
          </AppLink>
        </div>
      ) : (
        <>
          <div className="pnc-grid-3">
            <div className="pnc-card">
              <div className="pnc-kpi-label">Plan &amp; Billing Cycle</div>
              <div style={{ fontWeight: 800, fontSize: 20, marginTop: 8 }}>{req.planType}</div>
              <div style={{ fontSize: 12.5, color: "var(--pnc-muted)" }}>Cycle: {req.billingCycle}</div>
            </div>
            <div className="pnc-card">
              <div className="pnc-kpi-label">License Lifecycle Status</div>
              <div style={{ marginTop: 10 }}>
                <span className="pnc-badge pnc-badge-blue pnc-mono">{req.status}</span>
              </div>
              <div style={{ fontSize: 12.5, color: "var(--pnc-muted)", marginTop: 6 }}>
                Payment: {req.paymentStatus}
              </div>
            </div>
            <div className="pnc-card">
              <div className="pnc-kpi-label">Activation &amp; Expiration</div>
              <div style={{ fontSize: 13, marginTop: 8 }}>
                <div><strong>Activated:</strong> {formatUtcDateTime(req.activatedAtUtc)}</div>
                <div style={{ marginTop: 4 }}><strong>Expires:</strong> {formatUtcDateTime(req.expiresAtUtc)}</div>
              </div>
            </div>
          </div>

          <form className="pnc-card" onSubmit={handlePlanChange} style={{ display: "flex", flexDirection: "column", gap: 16 }}>
            <h2 style={{ fontSize: 18 }}>Change POS Edition or Add-On Modules</h2>
            <div className="pnc-field">
              <label className="pnc-label" htmlFor="sub-edition">POS Edition</label>
              <select
                id="sub-edition"
                className="pnc-select"
                value={selectedProfile}
                onChange={(e) => setSelectedProfile(e.target.value)}
              >
                {(plans?.posVariants ?? []).map((v) => (
                  <option key={v.id} value={v.id}>
                    {v.displayName} (INR {v.monthlyPriceInr} / ${v.monthlyPriceUsd} per outlet/mo)
                  </option>
                ))}
              </select>
            </div>

            <div>
              <div className="pnc-label" style={{ marginBottom: 8 }}>Enabled Operational Modules</div>
              <div className="pnc-grid-3" style={{ gap: 8 }}>
                {(plans?.addOnModules ?? []).map((mod) => {
                  const checked = selectedModules.includes(mod.id);
                  return (
                    <label
                      key={mod.id}
                      style={{
                        display: "flex",
                        alignItems: "center",
                        gap: 8,
                        padding: 10,
                        borderRadius: 8,
                        border: "1px solid var(--pnc-border)"
                      }}
                    >
                      <input
                        type="checkbox"
                        checked={checked}
                        disabled={mod.required}
                        onChange={() =>
                          setSelectedModules((prev) =>
                            prev.includes(mod.id) ? prev.filter((x) => x !== mod.id) : [...prev, mod.id]
                          )
                        }
                      />
                      <span style={{ fontSize: 13 }}>{mod.label}</span>
                    </label>
                  );
                })}
              </div>
            </div>

            <div style={{ display: "flex", gap: 10, flexWrap: "wrap" }}>
              <button type="submit" className="pnc-btn pnc-btn-primary" disabled={saving}>
                {saving ? "Updating Plan..." : "Save Subscription Configuration"}
              </button>
              <AppLink to="/portal/billing" className="pnc-btn pnc-btn-secondary">
                Proceed to Verified Payment Checkout
              </AppLink>
            </div>
          </form>
        </>
      )}
    </div>
  );
};

export const BillingPage: React.FC<{ session: ClientSession }> = ({ session }) => {
  const [req, setReq] = useState<ClientLicenseRequestRecord | null>(null);
  const [history, setHistory] = useState<BillingTransactionItem[]>([]);
  const [cycle, setCycle] = useState<"MONTHLY" | "ANNUAL">("MONTHLY");
  const [gateway, setGateway] = useState("RAZORPAY");
  const [loading, setLoading] = useState(true);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");

  const load = async () => {
    setLoading(true);
    setError("");
    try {
      const [lr, bh] = await Promise.all([
        fetchLicenseRequest(session.accessToken),
        fetchBillingHistory(session.accessToken).catch(() => ({ items: [] }))
      ]);
      setReq(lr.exists && lr.request ? lr.request : null);
      setHistory(bh.items || []);
    } catch (e) {
      setError(e instanceof Error ? e.message : "Could not load billing ledger");
    } finally {
      setLoading(false);
    }
  };

  useEffect(() => {
    void load();
  }, [session.accessToken]);

  const handleCreateOrder = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!req) return;
    setBusy(true);
    setError("");
    setNotice("");
    try {
      const order = await createVerifiedBillingOrder(session.accessToken, {
        requestId: req.requestId,
        billingCycle: cycle,
        paymentGateway: gateway
      });
      setNotice(
        `Created order ${order.gatewayOrderRef} (${formatMoneyMinor(order.expectedAmountMinor, order.currencyCode)}) — ${order.message}`
      );
      await load();
    } catch (err) {
      setError(err instanceof Error ? err.message : "Could not create checkout order");
    } finally {
      setBusy(false);
    }
  };

  if (loading) return <div className="pnc-card">Loading billing history and checkout orders...</div>;

  return (
    <div style={{ display: "flex", flexDirection: "column", gap: 20 }}>
      <div>
        <h1 style={{ fontSize: 26 }}>Billing History &amp; Verified Checkout</h1>
        <div style={{ fontSize: 13.5, color: "var(--pnc-muted)" }}>
          All commercial payments require cryptographic gateway verification and webhook settlement before PAID status is granted.
        </div>
      </div>

      {error && (
        <div className="pnc-alert pnc-alert-error" role="alert">
          <AlertIcon size={18} />
          <span>{error}</span>
        </div>
      )}
      {notice && (
        <div className="pnc-alert pnc-alert-info">
          <AlertIcon size={18} />
          <span>{notice}</span>
        </div>
      )}

      <div className="pnc-grid-2">
        <form className="pnc-card" onSubmit={handleCreateOrder} style={{ display: "flex", flexDirection: "column", gap: 12 }}>
          <h2 style={{ fontSize: 18 }}>Initiate Verified Subscription Order</h2>
          <div className="pnc-field">
            <label className="pnc-label" htmlFor="bill-cycle">Billing Frequency</label>
            <select id="bill-cycle" className="pnc-select" value={cycle} onChange={(e) => setCycle(e.target.value as "MONTHLY" | "ANNUAL")}>
              <option value="MONTHLY">Monthly Commercial Plan</option>
              <option value="ANNUAL">Annual Commercial Plan (-20% discount)</option>
            </select>
          </div>
          <div className="pnc-field">
            <label className="pnc-label" htmlFor="bill-gw">Payment Gateway</label>
            <select id="bill-gw" className="pnc-select" value={gateway} onChange={(e) => setGateway(e.target.value)}>
              <option value="RAZORPAY">RAZORPAY</option>
              <option value="STRIPE">STRIPE</option>
            </select>
          </div>
          <button type="submit" className="pnc-btn pnc-btn-primary" disabled={busy || !req}>
            {busy ? "Creating Authoritative Order..." : "Create Server Payment Order"}
          </button>
        </form>

        <div className="pnc-card">
          <h2 style={{ fontSize: 18 }}>Saved Payment Methods Policy</h2>
          <p style={{ fontSize: 13.5, color: "var(--pnc-muted)", marginTop: 8 }}>
            PINNACLE enforces zero raw PAN / card storage under PCI-DSS minimization rules. Payment method mandates are
            held only with your chosen gateway provider and reconciled via verified webhook signatures.
          </p>
        </div>
      </div>

      <section className="pnc-card">
        <h2 style={{ fontSize: 18, marginBottom: 12 }}>Transaction &amp; Order Ledger</h2>
        {history.length === 0 ? (
          <div style={{ fontSize: 13.5, color: "var(--pnc-muted)" }}>
            No commercial payment orders recorded yet.
          </div>
        ) : (
          <div className="pnc-table-wrap">
            <table className="pnc-table">
              <thead>
                <tr>
                  <th>Order Ref</th>
                  <th>Plan / Cycle</th>
                  <th>Gateway</th>
                  <th>Amount</th>
                  <th>Status</th>
                  <th>Verified UTC</th>
                </tr>
              </thead>
              <tbody>
                {history.map((item) => (
                  <tr key={item.orderId}>
                    <td className="pnc-mono">{item.gatewayOrderRef}</td>
                    <td>{item.planType} ({item.billingCycle})</td>
                    <td className="pnc-mono">{item.gateway}</td>
                    <td className="pnc-mono">{formatMoneyMinor(item.amountMinor, item.currencyCode)}</td>
                    <td>
                      <span className={`pnc-badge ${item.status === "PAID" ? "pnc-badge-green" : "pnc-badge-gold"}`}>
                        {item.status}
                      </span>
                    </td>
                    <td style={{ fontSize: 12.5 }}>{formatUtcDateTime(item.webhookVerifiedAtUtc || item.createdAtUtc)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </section>
    </div>
  );
};

export const InvoicesPage: React.FC<{ session: ClientSession }> = ({ session }) => {
  const [items, setItems] = useState<BillingTransactionItem[]>([]);
  const [loading, setLoading] = useState(true);

  useEffect(() => {
    fetchBillingHistory(session.accessToken)
      .then((res) => setItems(res.items || []))
      .catch(() => setItems([]))
      .finally(() => setLoading(false));
  }, [session.accessToken]);

  if (loading) return <div className="pnc-card">Loading billing invoices...</div>;

  return (
    <div style={{ display: "flex", flexDirection: "column", gap: 20 }}>
      <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", flexWrap: "wrap", gap: 12 }}>
        <div>
          <h1 style={{ fontSize: 26 }}>Invoices &amp; Tax Receipts</h1>
          <div style={{ fontSize: 13.5, color: "var(--pnc-muted)" }}>
            Download or print itemized statements for verified paid billing orders.
          </div>
        </div>
        <button type="button" className="pnc-btn pnc-btn-secondary no-print" onClick={() => window.print()}>
          Print Invoice Ledger
        </button>
      </div>

      <section className="pnc-card">
        {items.length === 0 ? (
          <div style={{ fontSize: 13.5, color: "var(--pnc-muted)" }}>
            No invoices available yet. Commercial invoices generate once payment orders settle.
          </div>
        ) : (
          <div className="pnc-table-wrap">
            <table className="pnc-table">
              <thead>
                <tr>
                  <th>Invoice #</th>
                  <th>Gateway Ref</th>
                  <th>Amount</th>
                  <th>Status</th>
                  <th>Issued UTC</th>
                </tr>
              </thead>
              <tbody>
                {items.map((inv) => (
                  <tr key={inv.orderId}>
                    <td className="pnc-mono">{inv.invoiceNumber}</td>
                    <td className="pnc-mono">{inv.gatewayOrderRef}</td>
                    <td className="pnc-mono">{formatMoneyMinor(inv.amountMinor, inv.currencyCode)}</td>
                    <td>
                      <span className={`pnc-badge ${inv.status === "PAID" ? "pnc-badge-green" : "pnc-badge-slate"}`}>
                        {inv.status}
                      </span>
                    </td>
                    <td>{formatUtcDateTime(inv.createdAtUtc)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </section>
    </div>
  );
};

export const LicensesPage: React.FC<{ session: ClientSession }> = ({ session }) => {
  const [req, setReq] = useState<ClientLicenseRequestRecord | null>(null);
  const [dl, setDl] = useState<SoftwareDownloadsResponse | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState("");
  const [downloadingKit, setDownloadingKit] = useState(false);

  useEffect(() => {
    Promise.all([
      fetchLicenseRequest(session.accessToken),
      fetchSoftwareDownloads(session.accessToken)
    ])
      .then(([lr, dlRes]) => {
        setReq(lr.exists && lr.request ? lr.request : null);
        setDl(dlRes);
      })
      .catch((e) => setError(e instanceof Error ? e.message : "Could not load license data"))
      .finally(() => setLoading(false));
  }, [session.accessToken]);

  const handleDownloadKit = async () => {
    setDownloadingKit(true);
    setError("");
    try {
      const kit = await fetchActivationKit(session.accessToken);
      const blob = new Blob([JSON.stringify(kit, null, 2)], { type: "application/json" });
      const url = URL.createObjectURL(blob);
      const a = document.createElement("a");
      a.href = url;
      a.download = `pinnacle-activation-kit-${kit.outletCode || "outlet"}.json`;
      a.click();
      URL.revokeObjectURL(url);
    } catch (e) {
      setError(e instanceof Error ? e.message : "Could not export Activation Kit");
    } finally {
      setDownloadingKit(false);
    }
  };

  if (loading) return <div className="pnc-card">Loading license metadata...</div>;

  return (
    <div style={{ display: "flex", flexDirection: "column", gap: 20 }}>
      <h1 style={{ fontSize: 26 }}>License Keys &amp; Signed Activation Kit</h1>
      {error && (
        <div className="pnc-alert pnc-alert-error" role="alert">
          <AlertIcon size={18} />
          <span>{error}</span>
        </div>
      )}

      {!req ? (
        <div className="pnc-card">
          No license request submitted yet. Complete <AppLink to="/portal/onboarding" style={{ textDecoration: "underline", fontWeight: 700 }}>Onboarding Wizard</AppLink> first.
        </div>
      ) : (
        <div className="pnc-card" style={{ display: "flex", flexDirection: "column", gap: 16 }}>
          <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", flexWrap: "wrap", gap: 10 }}>
            <div style={{ display: "flex", alignItems: "center", gap: 8 }}>
              <KeyIcon size={19} />
              <h2 style={{ fontSize: 18 }}>Master License Key</h2>
            </div>
            <span className="pnc-badge pnc-badge-blue pnc-mono">{req.status}</span>
          </div>

          {req.licenseKey ? (
            <div className="pnc-key-box">
              <span className="pnc-key-text">{req.licenseKey}</span>
              <button
                type="button"
                className="pnc-btn pnc-btn-secondary pnc-btn-sm"
                style={{ flexShrink: 0 }}
                onClick={() => void navigator.clipboard?.writeText(req.licenseKey || "")}
              >
                <CopyIcon size={13} /> Copy Key
              </button>
            </div>
          ) : (
            <div className="pnc-alert pnc-alert-info">
              <AlertIcon size={16} />
              <span>License key issues once trial/paid request is approved ({dl?.message || req.status}).</span>
            </div>
          )}

          <div className="pnc-grid-3">
            <div>
              <div className="pnc-kpi-label">Approved UTC</div>
              <div style={{ fontSize: 13.5, marginTop: 4 }}>{formatUtcDateTime(req.approvedAtUtc)}</div>
            </div>
            <div>
              <div className="pnc-kpi-label">Activated UTC</div>
              <div style={{ fontSize: 13.5, marginTop: 4 }}>{formatUtcDateTime(req.activatedAtUtc)}</div>
            </div>
            <div>
              <div className="pnc-kpi-label">Expires UTC</div>
              <div style={{ fontSize: 13.5, marginTop: 4 }}>{formatUtcDateTime(req.expiresAtUtc)}</div>
            </div>
          </div>

          <div>
            <button
              type="button"
              className="pnc-btn pnc-btn-primary"
              disabled={downloadingKit || !dl?.unlocked}
              onClick={() => void handleDownloadKit()}
            >
              <DownloadIcon size={16} />
              {downloadingKit ? "Exporting..." : "Download Signed Activation Kit (.json)"}
            </button>
          </div>
        </div>
      )}
    </div>
  );
};

export const DevicesPage: React.FC<{ session: ClientSession }> = ({ session }) => {
  const [devices, setDevices] = useState<TenantDeviceItem[]>([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState("");

  useEffect(() => {
    fetchTenantDevices(session.accessToken)
      .then(setDevices)
      .catch((e) => setError(e instanceof Error ? e.message : "Could not load paired devices"))
      .finally(() => setLoading(false));
  }, [session.accessToken]);

  if (loading) return <div className="pnc-card">Loading paired device certificates...</div>;

  return (
    <div style={{ display: "flex", flexDirection: "column", gap: 18 }}>
      <div>
        <h1 style={{ fontSize: 26 }}>Paired Devices &amp; Certificates</h1>
        <div style={{ fontSize: 13.5, color: "var(--pnc-muted)" }}>
          Hardware-bound Local Hubs and paired Captain/KDS terminals verified for your tenant.
        </div>
      </div>

      {error && (
        <div className="pnc-alert pnc-alert-error" role="alert">
          <AlertIcon size={18} />
          <span>{error}</span>
        </div>
      )}

      <section className="pnc-card">
        {devices.length === 0 ? (
          <div style={{ fontSize: 13.5, color: "var(--pnc-muted)" }}>
            No device certificates enrolled yet. Install the Windows Master Hub and run activation to register your first device.
          </div>
        ) : (
          <div className="pnc-table-wrap">
            <table className="pnc-table">
              <thead>
                <tr>
                  <th>Outlet</th>
                  <th>Role</th>
                  <th>Cert Fingerprint</th>
                  <th>Trust Status</th>
                  <th>Issued UTC</th>
                </tr>
              </thead>
              <tbody>
                {devices.map((d) => (
                  <tr key={d.deviceId}>
                    <td>{d.outletName}</td>
                    <td className="pnc-mono">{d.deviceRole}</td>
                    <td className="pnc-mono" style={{ fontSize: 12 }}>{d.certFingerprint}</td>
                    <td>
                      <span className={`pnc-badge ${d.trustStatus === "TRUSTED" ? "pnc-badge-green" : "pnc-badge-red"}`}>
                        {d.trustStatus}
                      </span>
                    </td>
                    <td>{formatUtcDateTime(d.issuedAtUtc)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </section>
    </div>
  );
};

export const DownloadsPage: React.FC<{ session: ClientSession }> = ({ session }) => {
  const [dl, setDl] = useState<SoftwareDownloadsResponse | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState("");

  useEffect(() => {
    fetchSoftwareDownloads(session.accessToken)
      .then(setDl)
      .catch((e) => setError(e instanceof Error ? e.message : "Could not load software downloads"))
      .finally(() => setLoading(false));
  }, [session.accessToken]);

  if (loading) return <div className="pnc-card">Loading signed software downloads vault...</div>;

  return (
    <div style={{ display: "flex", flexDirection: "column", gap: 18 }}>
      <div>
        <h1 style={{ fontSize: 26 }}>Signed Software Vault</h1>
        <div style={{ fontSize: 13.5, color: "var(--pnc-muted)" }}>
          One-click Windows Native Desktop installer (`.exe`), portable ZIP bundle &amp; 5 signed Android APKs authenticated with HMAC time-bound download URLs.
        </div>
      </div>

      {error && (
        <div className="pnc-alert pnc-alert-error" role="alert">
          <AlertIcon size={18} />
          <span>{error}</span>
        </div>
      )}

      {dl && (
        <>
          <div className={`pnc-alert ${dl.unlocked ? "pnc-alert-success" : "pnc-alert-warn"}`}>
            <AlertIcon size={18} />
            <div>
              <strong>Status: {dl.status}</strong>
              {dl.message ? ` — ${dl.message}` : " — Signed installers ready for download"}
              {dl.expiresAtUtc && (
                <div className="pnc-mono" style={{ fontSize: 12, marginTop: 4 }}>
                  Entitlement Expiry: {formatUtcDateTime(dl.expiresAtUtc)}
                </div>
              )}
            </div>
          </div>

          <div className="pnc-card" style={{ background: "var(--pnc-surface-low)", display: "flex", flexDirection: "column", gap: 6 }}>
            <div style={{ fontWeight: 700, fontSize: 14.5 }}>Zero-Trouble Windows Installation Steps</div>
            <div style={{ fontSize: 13, color: "var(--pnc-muted)" }}>
              1. Download <strong>PINNACLE-Desktop-Setup.exe</strong> below (no ZIP extraction or admin rights required). &nbsp;
              2. Double-click the setup file and click <strong>Install &amp; Launch PINNACLE Desktop</strong>. &nbsp;
              3. Open <strong>License &amp; Cloud Sync</strong> inside the desktop app and enter your Owner email, password, and License Key.
            </div>
          </div>

          <div className="pnc-grid-2">
            {dl.artifacts.map((art) => {
              const isDirectNativeExe = art.artifactId === "desktop-native-installer" || art.fileName.toLowerCase().endsWith(".exe");
              return (
                <div
                  key={art.artifactId}
                  className="pnc-card"
                  style={{
                    display: "flex",
                    flexDirection: "column",
                    justifyContent: "space-between",
                    gap: 12,
                    borderColor: isDirectNativeExe ? "var(--pnc-gold-600)" : undefined
                  }}
                >
                  <div>
                    <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", gap: 8, flexWrap: "wrap" }}>
                      <h2 style={{ fontSize: 17 }}>{art.displayName}</h2>
                      <span className={`pnc-badge ${isDirectNativeExe ? "pnc-badge-gold" : "pnc-badge-slate"}`}>
                        {isDirectNativeExe ? "RECOMMENDED • 1-CLICK .EXE" : art.platform}
                      </span>
                    </div>
                    <p style={{ fontSize: 13, color: "var(--pnc-muted)", marginTop: 6 }}>{art.description}</p>
                    <div className="pnc-mono" style={{ fontSize: 11.5, color: "var(--pnc-subtle)", marginTop: 8 }}>
                      Version: {art.version} • File: {art.fileName}
                    </div>
                    <div className="pnc-mono" style={{ fontSize: 11, color: "var(--pnc-subtle)", marginTop: 4, wordBreak: "break-all" }}>
                      SHA-256: {art.sha256Hex}
                    </div>
                  </div>
                  <a
                    href={dl.unlocked ? art.signedDownloadUrl : "#"}
                    download={dl.unlocked ? art.fileName : undefined}
                    className={`pnc-btn ${dl.unlocked ? "pnc-btn-primary" : "pnc-btn-secondary"}`}
                    onClick={(e) => {
                      if (!dl.unlocked) e.preventDefault();
                    }}
                  >
                    <DownloadIcon size={15} />
                    {dl.unlocked ? `Download ${art.fileName}` : "Locked Until Approved"}
                  </a>
                </div>
              );
            })}
          </div>
        </>
      )}
    </div>
  );
};

export const SettingsPage: React.FC<{ session: ClientSession }> = ({ session }) => {
  const [currentPassword, setCurrentPassword] = useState("");
  const [newPassword, setNewPassword] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");

  const handlePasswordChange = async (e: React.FormEvent) => {
    e.preventDefault();
    setError("");
    setNotice("");
    if (newPassword.length < 8) {
      setError("New password must be at least 8 characters long.");
      return;
    }
    setBusy(true);
    try {
      await changeOwnerPassword(session.accessToken, { currentPassword, newPassword });
      setCurrentPassword("");
      setNewPassword("");
      setNotice("Account password rotated cleanly.");
    } catch (err) {
      setError(err instanceof Error ? err.message : "Could not change password");
    } finally {
      setBusy(false);
    }
  };

  return (
    <div style={{ display: "flex", flexDirection: "column", gap: 20, maxWidth: 740 }}>
      <h1 style={{ fontSize: 26 }}>Account Settings &amp; Security</h1>

      <div className="pnc-card">
        <h2 style={{ fontSize: 18 }}>Owner Identity</h2>
        <div className="pnc-grid-2" style={{ marginTop: 12 }}>
          <div>
            <div className="pnc-kpi-label">Full Name</div>
            <div style={{ fontWeight: 700 }}>{session.fullName}</div>
          </div>
          <div>
            <div className="pnc-kpi-label">Registered Email</div>
            <div className="pnc-mono">{session.email}</div>
          </div>
        </div>
        <div className="pnc-alert pnc-alert-info" style={{ marginTop: 14 }}>
          <AlertIcon size={16} />
          <span>Customer Owner TOTP 2FA enrollment is marked for future backend security extension.</span>
        </div>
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

      <form className="pnc-card" onSubmit={handlePasswordChange} style={{ display: "flex", flexDirection: "column", gap: 14 }}>
        <h2 style={{ fontSize: 18 }}>Rotate Account Password</h2>
        <div className="pnc-field">
          <label className="pnc-label" htmlFor="sec-cur-pw">Current Password</label>
          <input id="sec-cur-pw" className="pnc-input" type="password" required value={currentPassword} onChange={(e) => setCurrentPassword(e.target.value)} />
        </div>
        <div className="pnc-field">
          <label className="pnc-label" htmlFor="sec-new-pw">New Password (min 8 chars)</label>
          <input id="sec-new-pw" className="pnc-input" type="password" minLength={8} required value={newPassword} onChange={(e) => setNewPassword(e.target.value)} />
        </div>
        <div>
          <button type="submit" className="pnc-btn pnc-btn-primary" disabled={busy}>
            {busy ? "Updating Password..." : "Update Password"}
          </button>
        </div>
      </form>
    </div>
  );
};

export const SupportPage: React.FC<{ session: ClientSession }> = ({ session }) => {
  const [outlets, setOutlets] = useState<TenantOutletSummary[]>([]);
  const [tickets, setTickets] = useState<SupportTicketItem[]>([]);
  const [outletId, setOutletId] = useState(session.primaryOutletId);
  const [severity, setSeverity] = useState("NORMAL");
  const [subject, setSubject] = useState("");
  const [loading, setLoading] = useState(true);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");

  const load = async () => {
    setLoading(true);
    try {
      const [oList, tList] = await Promise.all([
        fetchOutlets(session.accessToken),
        fetchSupportTickets(session.accessToken)
      ]);
      setOutlets(oList);
      setTickets(tList);
      if (oList[0] && !oList.some((x) => x.outletId === outletId)) {
        setOutletId(oList[0].outletId);
      }
    } catch (e) {
      setError(e instanceof Error ? e.message : "Could not load support tickets");
    } finally {
      setLoading(false);
    }
  };

  useEffect(() => {
    void load();
  }, [session.accessToken]);

  const handleSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!subject.trim()) return;
    setBusy(true);
    setError("");
    setNotice("");
    try {
      await createSupportTicket(session.accessToken, {
        outletId,
        severity,
        subject: subject.trim()
      });
      setSubject("");
      setNotice("Support ticket logged in PINNACLE Control Plane (zero guest PII stored).");
      await load();
    } catch (err) {
      setError(err instanceof Error ? err.message : "Could not submit ticket");
    } finally {
      setBusy(false);
    }
  };

  if (loading) return <div className="pnc-card">Loading support desk...</div>;

  return (
    <div style={{ display: "flex", flexDirection: "column", gap: 20 }}>
      <h1 style={{ fontSize: 26 }}>Customer Support Desk</h1>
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

      <div className="pnc-grid-2" style={{ alignItems: "start" }}>
        <form className="pnc-card" onSubmit={handleSubmit} style={{ display: "flex", flexDirection: "column", gap: 12 }}>
          <h2 style={{ fontSize: 18 }}>Open New Support Ticket</h2>
          <div className="pnc-field">
            <label className="pnc-label" htmlFor="sup-outlet">Affected Outlet</label>
            <select id="sup-outlet" className="pnc-select" value={outletId} onChange={(e) => setOutletId(e.target.value)}>
              {outlets.map((o) => (
                <option key={o.outletId} value={o.outletId}>{o.outletName} ({o.outletCode})</option>
              ))}
            </select>
          </div>
          <div className="pnc-field">
            <label className="pnc-label" htmlFor="sup-severity">Severity</label>
            <select id="sup-severity" className="pnc-select" value={severity} onChange={(e) => setSeverity(e.target.value)}>
              <option value="LOW">LOW — Configuration guidance</option>
              <option value="NORMAL">NORMAL — Terminal / Printer setup</option>
              <option value="HIGH">HIGH — Shift sync degraded</option>
              <option value="CRITICAL">CRITICAL — Outlet counter offline</option>
            </select>
          </div>
          <div className="pnc-field">
            <label className="pnc-label" htmlFor="sup-subject">Subject (Include no guest PII)</label>
            <input id="sup-subject" className="pnc-input" required value={subject} onChange={(e) => setSubject(e.target.value)} placeholder="LAN ESC/POS cutter command timing on Epson TM-T82" />
          </div>
          <button type="submit" className="pnc-btn pnc-btn-primary" disabled={busy}>
            {busy ? "Logging Ticket..." : "Submit Support Ticket"}
          </button>
        </form>

        <section className="pnc-card">
          <h2 style={{ fontSize: 18, marginBottom: 12 }}>Your Tickets ({tickets.length})</h2>
          {tickets.length === 0 ? (
            <div style={{ fontSize: 13.5, color: "var(--pnc-muted)" }}>No support tickets opened for your restaurant group.</div>
          ) : (
            <div style={{ display: "flex", flexDirection: "column", gap: 10 }}>
              {tickets.map((t) => (
                <div key={t.ticketId} style={{ padding: 12, borderRadius: 8, border: "1px solid var(--pnc-border)" }}>
                  <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", gap: 8 }}>
                    <span className="pnc-badge pnc-badge-gold">{t.severity}</span>
                    <span className="pnc-badge pnc-badge-blue">{t.status}</span>
                  </div>
                  <div style={{ fontWeight: 700, marginTop: 6 }}>{t.subject}</div>
                  <div style={{ fontSize: 12, color: "var(--pnc-subtle)", marginTop: 4 }}>
                    Opened {formatUtcDateTime(t.createdAtUtc)}
                  </div>
                </div>
              ))}
            </div>
          )}
        </section>
      </div>
    </div>
  );
};
