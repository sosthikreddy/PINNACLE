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
  createBranchOutlet,
  currencyForJurisdiction,
  fetchLicenseRequest,
  fetchOutletDetail,
  fetchOutlets,
  fetchOwnerDashboard,
  fetchOwnerPulse,
  fetchPaymentProviders,
  formatMoneyMinor,
  formatUtcDateTime,
  resolveRemoteApproval,
  saveOutletPaymentProvider,
  updateRestaurantProfile
} from "../api";
import { AppLink } from "../router";
import type {
  ClientLicenseRequestRecord,
  ClientSession,
  CloudDashboardResponse,
  CloudPulseResponse,
  PaymentProviderCatalogItem,
  TenantOutletDetail,
  TenantOutletSummary
} from "../types";
import {
  ActivityIcon,
  AlertIcon,
  CheckCircleIcon,
  KeyIcon,
  RefreshIcon,
  ShieldCheckIcon,
  StoreIcon
} from "./Icons";

export const PortalDashboardPage: React.FC<{ session: ClientSession }> = ({ session }) => {
  const [dashboard, setDashboard] = useState<CloudDashboardResponse | null>(null);
  const [pulse, setPulse] = useState<CloudPulseResponse | null>(null);
  const [licenseReq, setLicenseReq] = useState<ClientLicenseRequestRecord | null>(null);
  const [loading, setLoading] = useState(true);
  const [busyApproval, setBusyApproval] = useState<string>("");
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");

  const loadDashboard = async () => {
    setLoading(true);
    setError("");
    try {
      const [dash, p, lr] = await Promise.all([
        fetchOwnerDashboard(session.accessToken),
        fetchOwnerPulse(session.accessToken),
        fetchLicenseRequest(session.accessToken)
      ]);
      setDashboard(dash);
      setPulse(p);
      setLicenseReq(lr.exists && lr.request ? lr.request : null);
    } catch (e) {
      setError(e instanceof Error ? e.message : "Could not load Owner Dashboard");
    } finally {
      setLoading(false);
    }
  };

  useEffect(() => {
    void loadDashboard();
  }, [session.accessToken]);

  const handleResolveApproval = async (approvalId: string, approve: boolean) => {
    setBusyApproval(approvalId);
    setError("");
    setNotice("");
    try {
      await resolveRemoteApproval(session.accessToken, approvalId, approve);
      setNotice(`Remote override request ${approve ? "approved" : "rejected"}.`);
      await loadDashboard();
    } catch (e) {
      setError(e instanceof Error ? e.message : "Could not resolve approval");
    } finally {
      setBusyApproval("");
    }
  };

  const currency = currencyForJurisdiction(dashboard?.tenant?.jurisdictionPackId || session.jurisdictionPackId);

  if (loading) {
    return <div className="pnc-card">Loading live Owner Dashboard telemetry...</div>;
  }

  return (
    <div style={{ display: "flex", flexDirection: "column", gap: 20 }}>
      <div style={{ display: "flex", justifyContent: "space-between", alignItems: "flex-end", gap: 12, flexWrap: "wrap" }}>
        <div>
          <h1 style={{ fontSize: 28 }}>Owner Dashboard</h1>
          <div style={{ fontSize: 13.5, color: "var(--pnc-muted)" }}>
            Multi-outlet outbox sync, remote shift approvals, and fiscal order ledger.
          </div>
        </div>
        <button type="button" className="pnc-btn pnc-btn-secondary pnc-btn-sm" onClick={() => void loadDashboard()}>
          <RefreshIcon size={14} /> Refresh Sync
        </button>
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

      {!licenseReq && (
        <div className="pnc-alert pnc-alert-info">
          <AlertIcon size={18} />
          <div style={{ flex: 1 }}>
            You have not completed outlet configuration yet. Launch the Onboarding Wizard to configure POS modules and unlock downloads.
          </div>
          <AppLink to="/portal/onboarding" className="pnc-btn pnc-btn-primary pnc-btn-sm">
            Complete Onboarding
          </AppLink>
        </div>
      )}

      {/* KPI Cards */}
      <div className="pnc-grid-4">
        <div className="pnc-card">
          <div className="pnc-kpi-header">
            <span className="pnc-kpi-label">Active Outlets</span>
            <StoreIcon size={17} />
          </div>
          <div className="pnc-kpi-value">{dashboard?.totals.activeOutlets ?? 0}</div>
          <div style={{ fontSize: 12.5, color: "var(--pnc-muted)", marginTop: 4 }}>
            {dashboard?.outlets.filter((o) => o.isOnline).length ?? 0} online in last heartbeat
          </div>
        </div>

        <div className="pnc-card">
          <div className="pnc-kpi-header">
            <span className="pnc-kpi-label">Synced Orders Today</span>
            <ActivityIcon size={17} />
          </div>
          <div className="pnc-kpi-value">{dashboard?.totals.ordersToday ?? 0}</div>
          <div style={{ fontSize: 12.5, color: "var(--pnc-muted)", marginTop: 4 }}>
            Signed Local Hub outbox ledger
          </div>
        </div>

        <div className="pnc-card">
          <div className="pnc-kpi-header">
            <span className="pnc-kpi-label">Gross Revenue Synced</span>
            <ActivityIcon size={17} />
          </div>
          <div className="pnc-kpi-value">
            {formatMoneyMinor(dashboard?.totals.grossSalesMinor ?? 0, currency)}
          </div>
          <div style={{ fontSize: 12.5, color: "var(--pnc-muted)", marginTop: 4 }}>
            Tax: {formatMoneyMinor(dashboard?.totals.taxCollectedMinor ?? 0, currency)}
          </div>
        </div>

        <div className="pnc-card">
          <div className="pnc-kpi-header">
            <span className="pnc-kpi-label">License &amp; Expiry</span>
            <KeyIcon size={17} />
          </div>
          <div style={{ marginTop: 10 }}>
            <span className="pnc-badge pnc-badge-blue pnc-mono">
              {licenseReq?.status || dashboard?.tenant?.licenseStatus || "UNPROVISIONED"}
            </span>
          </div>
          <div style={{ fontSize: 12, color: "var(--pnc-muted)", marginTop: 8 }}>
            {licenseReq?.expiresAtUtc
              ? `Expires: ${formatUtcDateTime(licenseReq.expiresAtUtc)}`
              : "Awaiting activation"}
          </div>
        </div>
      </div>

      {/* Live Outlets Table */}
      <section className="pnc-card">
        <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", marginBottom: 12 }}>
          <h2 style={{ fontSize: 18 }}>Live Synced Multi-Outlet Overview</h2>
          <AppLink to="/portal/outlets" className="pnc-btn pnc-btn-secondary pnc-btn-sm">
            Manage Outlets
          </AppLink>
        </div>

        {!dashboard?.outlets.length ? (
          <div style={{ fontSize: 13.5, color: "var(--pnc-muted)" }}>No outlet telemetry synced yet.</div>
        ) : (
          <div className="pnc-table-wrap">
            <table className="pnc-table">
              <thead>
                <tr>
                  <th>Outlet</th>
                  <th>Status</th>
                  <th>Today Orders</th>
                  <th>Gross Sales</th>
                  <th>Outbox Queue</th>
                  <th>Last Sync</th>
                </tr>
              </thead>
              <tbody>
                {dashboard.outlets.map((o) => (
                  <tr key={o.outletId}>
                    <td>
                      <strong>{o.outletName}</strong>
                      <div className="pnc-mono" style={{ fontSize: 11.5, color: "var(--pnc-subtle)" }}>
                        {o.outletCode}
                      </div>
                    </td>
                    <td>
                      <span className={`pnc-badge ${o.isOnline ? "pnc-badge-green" : "pnc-badge-slate"}`}>
                        {o.isOnline ? "Online / Synced" : "Offline / Local LAN"}
                      </span>
                    </td>
                    <td className="pnc-mono">{o.ordersToday}</td>
                    <td className="pnc-mono">{formatMoneyMinor(o.grossSalesMinor, currency)}</td>
                    <td className="pnc-mono">{o.outboxBacklog} pending</td>
                    <td style={{ fontSize: 12.5, color: "var(--pnc-muted)" }}>{formatUtcDateTime(o.lastSyncUtc)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </section>

      {/* Owner Pulse + Remote Approvals */}
      <div className="pnc-grid-2">
        <section className="pnc-card">
          <div style={{ display: "flex", alignItems: "center", gap: 8, marginBottom: 12 }}>
            <ShieldCheckIcon size={18} />
            <h2 style={{ fontSize: 18 }}>Owner Mobile Pulse Exceptions</h2>
          </div>
          <div className="pnc-grid-2" style={{ gap: 10 }}>
            <div style={{ padding: 12, borderRadius: 8, background: "var(--pnc-surface-low)" }}>
              <div style={{ fontSize: 12, color: "var(--pnc-subtle)" }}>Cash Variance</div>
              <div className="pnc-mono" style={{ fontSize: 18, fontWeight: 700, marginTop: 4 }}>
                {formatMoneyMinor(pulse?.metrics.totalCashVarianceMinor ?? 0, currency)}
              </div>
            </div>
            <div style={{ padding: 12, borderRadius: 8, background: "var(--pnc-surface-low)" }}>
              <div style={{ fontSize: 12, color: "var(--pnc-subtle)" }}>Shift Voids</div>
              <div className="pnc-mono" style={{ fontSize: 18, fontWeight: 700, marginTop: 4 }}>
                {pulse?.metrics.totalVoidCount ?? 0}
              </div>
            </div>
            <div style={{ padding: 12, borderRadius: 8, background: "var(--pnc-surface-low)" }}>
              <div style={{ fontSize: 12, color: "var(--pnc-subtle)" }}>Refunds</div>
              <div className="pnc-mono" style={{ fontSize: 18, fontWeight: 700, marginTop: 4 }}>
                {pulse?.metrics.totalRefundCount ?? 0}
              </div>
            </div>
            <div style={{ padding: 12, borderRadius: 8, background: "var(--pnc-surface-low)" }}>
              <div style={{ fontSize: 12, color: "var(--pnc-subtle)" }}>Margin Alerts</div>
              <div className="pnc-mono" style={{ fontSize: 18, fontWeight: 700, marginTop: 4 }}>
                {pulse?.metrics.totalMarginAlertCount ?? 0}
              </div>
            </div>
          </div>
        </section>

        <section className="pnc-card">
          <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", marginBottom: 12 }}>
            <h2 style={{ fontSize: 18 }}>Remote Manager Approvals</h2>
            <span className="pnc-badge pnc-badge-gold">
              {pulse?.approvals.filter((a) => a.status === "PENDING").length ?? 0} Pending
            </span>
          </div>

          {!pulse?.approvals.length ? (
            <div style={{ fontSize: 13.5, color: "var(--pnc-muted)" }}>
              Zero pending manager override requests across active outlets.
            </div>
          ) : (
            <div style={{ display: "flex", flexDirection: "column", gap: 10 }}>
              {pulse.approvals.map((app) => (
                <div
                  key={app.approvalId}
                  style={{
                    padding: 12,
                    borderRadius: 10,
                    border: "1px solid var(--pnc-border)",
                    display: "flex",
                    justifyContent: "space-between",
                    alignItems: "center",
                    gap: 10,
                    flexWrap: "wrap"
                  }}
                >
                  <div style={{ minWidth: 0 }}>
                    <div style={{ fontWeight: 700, fontSize: 13.5 }}>
                      {app.actionType} • {formatMoneyMinor(app.amountMinor, currency)}
                    </div>
                    <div style={{ fontSize: 12, color: "var(--pnc-muted)" }}>
                      {app.requestedBy} — {app.reason}
                    </div>
                  </div>
                  {app.status === "PENDING" ? (
                    <div style={{ display: "flex", gap: 6 }}>
                      <button
                        type="button"
                        className="pnc-btn pnc-btn-primary pnc-btn-sm"
                        disabled={busyApproval === app.approvalId}
                        onClick={() => void handleResolveApproval(app.approvalId, true)}
                      >
                        Approve
                      </button>
                      <button
                        type="button"
                        className="pnc-btn pnc-btn-danger pnc-btn-sm"
                        disabled={busyApproval === app.approvalId}
                        onClick={() => void handleResolveApproval(app.approvalId, false)}
                      >
                        Reject
                      </button>
                    </div>
                  ) : (
                    <span className="pnc-badge pnc-badge-slate">{app.status}</span>
                  )}
                </div>
              ))}
            </div>
          )}
        </section>
      </div>

      {/* Recent Synced Orders */}
      <section className="pnc-card">
        <h2 style={{ fontSize: 18, marginBottom: 12 }}>Recent Synced Orders Ledger</h2>
        {!dashboard?.recentSyncedOrders.length ? (
          <div style={{ fontSize: 13.5, color: "var(--pnc-muted)" }}>
            Synced orders will appear here once an active Local Outlet Hub connects and pushes completed shifts.
          </div>
        ) : (
          <div className="pnc-table-wrap">
            <table className="pnc-table">
              <thead>
                <tr>
                  <th>Order #</th>
                  <th>Channel</th>
                  <th>Amount</th>
                  <th>Tax</th>
                  <th>Occurred UTC</th>
                </tr>
              </thead>
              <tbody>
                {dashboard.recentSyncedOrders.map((ord) => (
                  <tr key={ord.syncEventId}>
                    <td className="pnc-mono">{ord.orderNumber}</td>
                    <td>{ord.channel}</td>
                    <td className="pnc-mono">{formatMoneyMinor(ord.grandTotalMinor, currency)}</td>
                    <td className="pnc-mono">{formatMoneyMinor(ord.taxTotalMinor, currency)}</td>
                    <td style={{ fontSize: 12.5, color: "var(--pnc-muted)" }}>{formatUtcDateTime(ord.occurredAtUtc)}</td>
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

export const RestaurantProfilePage: React.FC<{
  session: ClientSession;
  onSessionUpdate: (s: ClientSession) => void;
}> = ({ session, onSessionUpdate }) => {
  const [brandName, setBrandName] = useState(session.restaurantBrandName);
  const [legalName, setLegalName] = useState(session.restaurantBrandName);
  const [stateOrRegion, setStateOrRegion] = useState("");
  const [posProfile, setPosProfile] = useState("FULL_DINE_IN_TABLE");
  const [loading, setLoading] = useState(true);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");

  useEffect(() => {
    fetchOwnerDashboard(session.accessToken)
      .then((d) => {
        if (d.tenant) {
          setBrandName(d.tenant.brandName);
          setLegalName(d.tenant.legalName);
          setPosProfile(d.tenant.posProfile);
        }
      })
      .catch((e) => setError(e instanceof Error ? e.message : "Could not load restaurant profile"))
      .finally(() => setLoading(false));
  }, [session.accessToken]);

  const handleSave = async (e: React.FormEvent) => {
    e.preventDefault();
    setSaving(true);
    setError("");
    setNotice("");
    try {
      const updated = await updateRestaurantProfile(session.accessToken, {
        brandName: brandName.trim(),
        legalName: legalName.trim() || brandName.trim(),
        stateOrRegion: stateOrRegion.trim() || undefined
      });
      const nextSession = { ...session, restaurantBrandName: updated.brandName };
      onSessionUpdate(nextSession);
      setNotice("Restaurant brand profile updated cleanly.");
    } catch (err) {
      setError(err instanceof Error ? err.message : "Could not update restaurant profile");
    } finally {
      setSaving(false);
    }
  };

  if (loading) return <div className="pnc-card">Loading restaurant profile...</div>;

  return (
    <div style={{ display: "flex", flexDirection: "column", gap: 18 }}>
      <div>
        <h1 style={{ fontSize: 26 }}>Restaurant Brand Profile</h1>
        <div style={{ fontSize: 13.5, color: "var(--pnc-muted)" }}>
          Organization identity printed across statutory receipts and owner reports.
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

      <form className="pnc-card" onSubmit={handleSave} style={{ display: "flex", flexDirection: "column", gap: 16 }}>
        <div className="pnc-grid-2">
          <div className="pnc-field">
            <label className="pnc-label" htmlFor="prof-brand">Brand Display Name</label>
            <input id="prof-brand" className="pnc-input" required value={brandName} onChange={(e) => setBrandName(e.target.value)} />
          </div>
          <div className="pnc-field">
            <label className="pnc-label" htmlFor="prof-legal">Legal Entity Name</label>
            <input id="prof-legal" className="pnc-input" required value={legalName} onChange={(e) => setLegalName(e.target.value)} />
          </div>
        </div>

        <div className="pnc-grid-3">
          <div className="pnc-field">
            <label className="pnc-label" htmlFor="prof-region">State / Fiscal Region</label>
            <input id="prof-region" className="pnc-input" value={stateOrRegion} onChange={(e) => setStateOrRegion(e.target.value)} placeholder="Karnataka" />
          </div>
          <div className="pnc-field">
            <label className="pnc-label" htmlFor="prof-pack">Tax Jurisdiction Pack (Locked per tenant)</label>
            <input id="prof-pack" className="pnc-input pnc-mono" value={session.jurisdictionPackId} readOnly />
          </div>
          <div className="pnc-field">
            <label className="pnc-label" htmlFor="prof-edition">POS Engine Edition</label>
            <input id="prof-edition" className="pnc-input pnc-mono" value={posProfile} readOnly />
          </div>
        </div>

        <div>
          <button type="submit" className="pnc-btn pnc-btn-primary" disabled={saving}>
            {saving ? "Saving..." : "Save Brand Profile"}
          </button>
        </div>
      </form>
    </div>
  );
};

export const OutletsPage: React.FC<{ session: ClientSession }> = ({ session }) => {
  const [outlets, setOutlets] = useState<TenantOutletSummary[]>([]);
  const [selectedId, setSelectedId] = useState<string>("");
  const [detail, setDetail] = useState<TenantOutletDetail | null>(null);
  const [providers, setProviders] = useState<PaymentProviderCatalogItem[]>([]);
  const [newCode, setNewCode] = useState("");
  const [newName, setNewName] = useState("");
  const [gwProvider, setGwProvider] = useState("");
  const [gwMode, setGwMode] = useState("UPI_DYNAMIC");
  const [gwMerchantRef, setGwMerchantRef] = useState("");
  const [loading, setLoading] = useState(true);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");

  const loadOutlets = async () => {
    setLoading(true);
    setError("");
    try {
      const [list, provs] = await Promise.all([
        fetchOutlets(session.accessToken),
        fetchPaymentProviders(session.jurisdictionPackId)
      ]);
      setOutlets(list);
      setProviders(provs);
      if (provs.length > 0 && !gwProvider) {
        setGwProvider(provs[0].providerId);
        setGwMode(provs[0].supportedModes[0] || "CARD_PRESENT");
      }
      const targetId = selectedId || list[0]?.outletId || "";
      if (targetId) {
        setSelectedId(targetId);
        const det = await fetchOutletDetail(session.accessToken, targetId);
        setDetail(det);
      }
    } catch (e) {
      setError(e instanceof Error ? e.message : "Could not load outlets");
    } finally {
      setLoading(false);
    }
  };

  useEffect(() => {
    void loadOutlets();
  }, [session.accessToken]);

  const handleSelectOutlet = async (id: string) => {
    setSelectedId(id);
    setError("");
    try {
      const det = await fetchOutletDetail(session.accessToken, id);
      setDetail(det);
    } catch (e) {
      setError(e instanceof Error ? e.message : "Could not load outlet details");
    }
  };

  const handleCreateOutlet = async (e: React.FormEvent) => {
    e.preventDefault();
    setBusy(true);
    setError("");
    setNotice("");
    try {
      const created = await createBranchOutlet(session.accessToken, {
        outletCode: newCode.trim().toUpperCase(),
        outletName: newName.trim()
      });
      setNewCode("");
      setNewName("");
      setNotice(`Branch outlet ${created.outletCode} provisioned.`);
      setSelectedId(created.outletId);
      await loadOutlets();
    } catch (err) {
      setError(err instanceof Error ? err.message : "Could not provision branch outlet");
    } finally {
      setBusy(false);
    }
  };

  const handleSaveGateway = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!selectedId || !gwProvider) return;
    setBusy(true);
    setError("");
    setNotice("");
    try {
      await saveOutletPaymentProvider(session.accessToken, selectedId, {
        providerId: gwProvider,
        paymentMode: gwMode,
        merchantRefMasked: gwMerchantRef.trim() || "MID-MASKED",
        isEnabled: true
      });
      setNotice(`Saved payment terminal config (${gwProvider}) for outlet.`);
      const det = await fetchOutletDetail(session.accessToken, selectedId);
      setDetail(det);
    } catch (err) {
      setError(err instanceof Error ? err.message : "Could not save gateway config");
    } finally {
      setBusy(false);
    }
  };

  if (loading) return <div className="pnc-card">Loading restaurant outlets...</div>;

  return (
    <div style={{ display: "flex", flexDirection: "column", gap: 20 }}>
      <div>
        <h1 style={{ fontSize: 26 }}>Outlets &amp; Terminal Payment Gateways</h1>
        <div style={{ fontSize: 13.5, color: "var(--pnc-muted)" }}>
          Inspect outlets belonging to your tenant and configure certified POS payment providers per outlet.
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

      <div className="pnc-grid-2" style={{ alignItems: "start" }}>
        <div style={{ display: "flex", flexDirection: "column", gap: 16 }}>
          <section className="pnc-card">
            <h2 style={{ fontSize: 18, marginBottom: 12 }}>Provisioned Outlets ({outlets.length})</h2>
            <div style={{ display: "flex", flexDirection: "column", gap: 8 }}>
              {outlets.map((o) => (
                <button
                  key={o.outletId}
                  type="button"
                  onClick={() => void handleSelectOutlet(o.outletId)}
                  className="pnc-card"
                  style={{
                    textAlign: "left",
                    padding: 12,
                    cursor: "pointer",
                    border: selectedId === o.outletId ? "2px solid var(--pnc-navy)" : "1px solid var(--pnc-border)"
                  }}
                >
                  <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center" }}>
                    <strong>{o.outletName}</strong>
                    <span className="pnc-badge pnc-badge-green pnc-mono">{o.outletCode}</span>
                  </div>
                  <div style={{ fontSize: 12.5, color: "var(--pnc-muted)", marginTop: 4 }}>
                    POS Profile: {o.posProfile} • Status: {o.status}
                  </div>
                </button>
              ))}
            </div>
          </section>

          <form className="pnc-card" onSubmit={handleCreateOutlet} style={{ display: "flex", flexDirection: "column", gap: 12 }}>
            <h3 style={{ fontSize: 16 }}>Add Branch Outlet</h3>
            <div className="pnc-field">
              <label className="pnc-label" htmlFor="new-outlet-code">Outlet Code</label>
              <input id="new-outlet-code" className="pnc-input pnc-mono" required placeholder="OUT-BLR-02" value={newCode} onChange={(e) => setNewCode(e.target.value)} />
            </div>
            <div className="pnc-field">
              <label className="pnc-label" htmlFor="new-outlet-name">Outlet Name</label>
              <input id="new-outlet-name" className="pnc-input" required placeholder="Koramangala Bistro" value={newName} onChange={(e) => setNewName(e.target.value)} />
            </div>
            <button type="submit" className="pnc-btn pnc-btn-secondary" disabled={busy}>
              Provision Branch Outlet
            </button>
          </form>
        </div>

        <section className="pnc-card">
          <h2 style={{ fontSize: 18 }}>
            Outlet Payment Configuration {detail ? `— ${detail.outletName}` : ""}
          </h2>
          {detail && (
            <>
              <div style={{ marginTop: 12, marginBottom: 16 }}>
                {detail.paymentProviders.length === 0 ? (
                  <div style={{ fontSize: 13.5, color: "var(--pnc-muted)" }}>
                    No payment terminal or online gateway configured on this outlet yet.
                  </div>
                ) : (
                  <div style={{ display: "flex", flexDirection: "column", gap: 8 }}>
                    {detail.paymentProviders.map((pp) => (
                      <div key={pp.providerId} style={{ padding: 10, borderRadius: 8, background: "var(--pnc-surface-low)", display: "flex", justifyContent: "space-between", alignItems: "center" }}>
                        <div>
                          <strong className="pnc-mono">{pp.providerId}</strong>
                          <div style={{ fontSize: 12, color: "var(--pnc-muted)" }}>
                            Mode: {pp.paymentMode} • Ref: {pp.merchantRefMasked}
                          </div>
                        </div>
                        <span className={`pnc-badge ${pp.isEnabled ? "pnc-badge-green" : "pnc-badge-slate"}`}>
                          {pp.isEnabled ? "Enabled" : "Disabled"}
                        </span>
                      </div>
                    ))}
                  </div>
                )}
              </div>

              <form onSubmit={handleSaveGateway} style={{ display: "flex", flexDirection: "column", gap: 12, paddingTop: 14, borderTop: "1px solid var(--pnc-border)" }}>
                <h3 style={{ fontSize: 15 }}>Bind Certified Payment Provider</h3>
                <div className="pnc-field">
                  <label className="pnc-label" htmlFor="gw-provider">Provider</label>
                  <select id="gw-provider" className="pnc-select" value={gwProvider} onChange={(e) => setGwProvider(e.target.value)}>
                    {providers.map((p) => (
                      <option key={p.providerId} value={p.providerId}>{p.displayName}</option>
                    ))}
                  </select>
                </div>
                <div className="pnc-field">
                  <label className="pnc-label" htmlFor="gw-mode">Settlement Mode</label>
                  <input id="gw-mode" className="pnc-input pnc-mono" value={gwMode} onChange={(e) => setGwMode(e.target.value)} />
                </div>
                <div className="pnc-field">
                  <label className="pnc-label" htmlFor="gw-ref">Masked Merchant Reference (Zero secrets/PANs)</label>
                  <input id="gw-ref" className="pnc-input pnc-mono" placeholder="MID-****8421" value={gwMerchantRef} onChange={(e) => setGwMerchantRef(e.target.value)} />
                </div>
                <button type="submit" className="pnc-btn pnc-btn-primary" disabled={busy}>
                  Save Outlet Gateway Binding
                </button>
              </form>
            </>
          )}
        </section>
      </div>
    </div>
  );
};
