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
import { MODULE_LABELS, type CloudOwnerDashboardResponse } from "./types";

const OWNER_TOKEN_KEY = "pinnacle_owner_cloud_jwt";

export function OwnerCloudDashboardView() {
  const [ownerJwt, setOwnerJwt] = useState<string>(() => sessionStorage.getItem(OWNER_TOKEN_KEY) ?? "");
  const [username, setUsername] = useState("");
  const [password, setPassword] = useState("");
  const [dashboard, setDashboard] = useState<CloudOwnerDashboardResponse | null>(null);
  const [statusMsg, setStatusMsg] = useState("");
  const [errorMsg, setErrorMsg] = useState("");
  const [loading, setLoading] = useState(false);

  async function loadDashboard(tok = ownerJwt) {
    if (!tok) return;
    setLoading(true);
    setErrorMsg("");
    try {
      const resp = await fetch("/api/v1/owner/cloud/dashboard", {
        headers: { Authorization: `Bearer ${tok}` }
      });
      if (!resp.ok) {
        if (resp.status === 401) {
          sessionStorage.removeItem(OWNER_TOKEN_KEY);
          setOwnerJwt("");
        }
        throw new Error(`HTTP ${resp.status}`);
      }
      const data = (await resp.json()) as CloudOwnerDashboardResponse;
      setDashboard(data);
    } catch (err) {
      setErrorMsg(err instanceof Error ? err.message : "Could not load remote outlet telemetry.");
    } finally {
      setLoading(false);
    }
  }

  useEffect(() => {
    if (ownerJwt) {
      void loadDashboard(ownerJwt);
    }
  }, [ownerJwt]);

  async function handleOwnerLogin(e: FormEvent) {
    e.preventDefault();
    setErrorMsg("");
    setStatusMsg("");
    try {
      const resp = await fetch("/api/v1/owner/auth/login", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ username, password })
      });
      if (!resp.ok) throw new Error("Invalid restaurant owner username or password.");
      const json = (await resp.json()) as { accessToken: string; brandName: string };
      sessionStorage.setItem(OWNER_TOKEN_KEY, json.accessToken);
      setOwnerJwt(json.accessToken);
      setStatusMsg(`Signed into Cloud Owner Portal for ${json.brandName}.`);
    } catch (err) {
      setErrorMsg(err instanceof Error ? err.message : "Login failed.");
    }
  }

  async function handleDownloadLicenseKit() {
    try {
      const resp = await fetch("/api/v1/owner/cloud/activation-kit", {
        headers: { Authorization: `Bearer ${ownerJwt}` }
      });
      if (!resp.ok) throw new Error("Unable to generate activation license.");
      const data = await resp.json();
      const blob = new Blob([JSON.stringify(data, null, 2)], { type: "application/json" });
      const url = URL.createObjectURL(blob);
      const a = document.createElement("a");
      a.href = url;
      a.download = "pinnacle-license.json";
      document.body.appendChild(a);
      a.click();
      a.remove();
      URL.revokeObjectURL(url);
      setStatusMsg("Downloaded your signed pinnacle-license.json activation key.");
    } catch (err) {
      setErrorMsg(err instanceof Error ? err.message : "License download failed.");
    }
  }

  if (!ownerJwt) {
    return (
      <section className="pnc-card pnc-animate-in" style={{ maxWidth: 460, margin: "40px auto" }}>
        <span className="pnc-badge pnc-badge-accent">CLOUD HOSTED REMOTE OWNER CONSOLE</span>
        <h1 style={{ marginTop: 12, marginBottom: 6, fontSize: 24 }}>Restaurant Owner Sign-In</h1>
        <p style={{ marginTop: 0, fontSize: 13.5, color: "var(--pnc-text-muted)", lineHeight: 1.55 }}>
          Track live synced sales, order volumes, local outbox sync health, and license status remotely across all your outlets.
        </p>
        {errorMsg && <div className="pnc-toast pnc-toast-danger">{errorMsg}</div>}
        <form onSubmit={handleOwnerLogin} style={{ display: "grid", gap: 12 }}>
          <input
            className="pnc-input"
            placeholder="Owner Username"
            value={username}
            onChange={(e) => setUsername(e.target.value)}
            required
          />
          <input
            className="pnc-input"
            type="password"
            placeholder="Password"
            value={password}
            onChange={(e) => setPassword(e.target.value)}
            required
          />
          <button type="submit" className="pnc-btn pnc-btn-accent">
            Open Multi-Outlet Remote Dashboard
          </button>
        </form>
      </section>
    );
  }

  const licRevoked = dashboard?.tenant.licenseStatus === "REVOKED";

  return (
    <div className="pnc-animate-in">
      {statusMsg && <div className="pnc-toast">{statusMsg}</div>}
      {errorMsg && <div className="pnc-toast pnc-toast-danger">{errorMsg}</div>}

      {dashboard && (
        <>
          {licRevoked && (
            <div className="pnc-toast pnc-toast-danger" style={{ display: "flex", justifyContent: "space-between", alignItems: "center", flexWrap: "wrap", gap: 10 }}>
              <div>
                <strong>LICENSE REVOKED BY PINNACLE ADMIN:</strong>{" "}
                {dashboard.tenant.revocationReason || "Access suspended. Local POS & Menu edits are locked."}
              </div>
              <span className="pnc-badge pnc-badge-revoked">REVOKED</span>
            </div>
          )}

          {/* Header Summary Bar */}
          <section className="pnc-card pnc-stagger-1" style={{ display: "flex", justifyContent: "space-between", alignItems: "center", flexWrap: "wrap", gap: 14 }}>
            <div>
              <div style={{ display: "flex", alignItems: "center", gap: 10, flexWrap: "wrap" }}>
                <h1 style={{ margin: 0, fontSize: 22 }}>{dashboard.tenant.brandName}</h1>
                <span className={`pnc-badge ${licRevoked ? "pnc-badge-revoked" : "pnc-badge-active"}`}>
                  <span className="pnc-dot-pulse" />
                  LICENSE {dashboard.tenant.licenseStatus}
                </span>
              </div>
              <p style={{ margin: "6px 0 0 0", fontSize: 13, color: "var(--pnc-text-muted)" }}>
                {dashboard.tenant.legalName} &bull; Pack: {dashboard.tenant.jurisdictionPackId} &bull; Shared Cloud RLS Isolated View
              </p>
            </div>
            <div style={{ display: "flex", gap: 8, flexWrap: "wrap" }}>
              <button type="button" className="pnc-btn" onClick={() => void loadDashboard()}>
                {loading ? "Syncing..." : "Refresh Remote Live Feed"}
              </button>
              <button type="button" className="pnc-btn pnc-btn-accent" onClick={() => void handleDownloadLicenseKit()}>
                Download License (.json)
              </button>
              <a href="/downloads/PINNACLE-Restaurant-Client-Setup.zip" download className="pnc-btn">
                Download Computer App
              </a>
              <button
                type="button"
                className="pnc-btn pnc-btn-danger"
                onClick={() => {
                  sessionStorage.removeItem(OWNER_TOKEN_KEY);
                  setOwnerJwt("");
                  setDashboard(null);
                }}
              >
                Sign Out
              </button>
            </div>
          </section>

          {/* KPI Strip */}
          <div className="pnc-kpi-grid pnc-stagger-2">
            <div className="pnc-kpi">
              <div className="pnc-kpi-label">Active Outlets</div>
              <div className="pnc-kpi-value">{dashboard.totals.outletCount}</div>
            </div>
            <div className="pnc-kpi">
              <div className="pnc-kpi-label">Today Synced Orders</div>
              <div className="pnc-kpi-value">{dashboard.totals.totalOrdersToday}</div>
            </div>
            <div className="pnc-kpi">
              <div className="pnc-kpi-label">Today Gross Sales</div>
              <div className="pnc-kpi-value" style={{ color: "var(--pnc-emerald)" }}>
                INR {(dashboard.totals.totalGrossSalesMinorToday / 100).toFixed(2)}
              </div>
            </div>
            <div className="pnc-kpi">
              <div className="pnc-kpi-label">Today Tax Collected</div>
              <div className="pnc-kpi-value">
                INR {(dashboard.totals.totalTaxMinorToday / 100).toFixed(2)}
              </div>
            </div>
          </div>

          {/* Per-Outlet Remote Live Cards */}
          <h2 style={{ fontSize: 17, margin: "8px 0 12px" }}>Remote Outlet Monitors (All Branches)</h2>
          <div style={{ display: "grid", gridTemplateColumns: "repeat(auto-fit, minmax(310px, 1fr))", gap: 16, marginBottom: 22 }}>
            {dashboard.outlets.map((o) => (
              <div key={o.outletId} className="pnc-card pnc-card-interactive" style={{ marginBottom: 0 }}>
                <div style={{ display: "flex", justifyContent: "space-between", alignItems: "flex-start", gap: 8 }}>
                  <div>
                    <div style={{ fontWeight: 700, fontSize: 16 }}>{o.displayName}</div>
                    <div style={{ fontSize: 12, color: "var(--pnc-text-muted)" }}>
                      Code: {o.outletCode} &bull; POS: <strong>{o.posProfile}</strong>
                    </div>
                  </div>
                  <span className="pnc-badge pnc-badge-accent">{o.status}</span>
                </div>

                <div style={{ display: "grid", gridTemplateColumns: "1fr 1fr", gap: 10, margin: "14px 0", padding: 12, borderRadius: 12, background: "var(--pnc-surface-muted)" }}>
                  <div>
                    <div style={{ fontSize: 11, color: "var(--pnc-text-muted)" }}>SALES TODAY</div>
                    <div style={{ fontSize: 17, fontWeight: 800 }}>INR {(o.todayGrossSalesMinor / 100).toFixed(2)}</div>
                  </div>
                  <div>
                    <div style={{ fontSize: 11, color: "var(--pnc-text-muted)" }}>ORDERS / MENU</div>
                    <div style={{ fontSize: 17, fontWeight: 800 }}>{o.todayOrdersCount} / {o.menuItemCount}</div>
                  </div>
                  <div>
                    <div style={{ fontSize: 11, color: "var(--pnc-text-muted)" }}>LOCAL OUTBOX</div>
                    <div style={{ fontSize: 13, fontWeight: 700 }}>{o.pendingOutboxCount} pending</div>
                  </div>
                  <div>
                    <div style={{ fontSize: 11, color: "var(--pnc-text-muted)" }}>LAST CLOUD SYNC</div>
                    <div style={{ fontSize: 12, fontWeight: 600 }}>
                      {o.lastSyncUtc ? new Date(o.lastSyncUtc).toLocaleTimeString() : "Waiting"}
                    </div>
                  </div>
                </div>

                <div style={{ display: "flex", flexWrap: "wrap", gap: 6 }}>
                  {o.enabledModules.map((mod) => (
                    <span key={mod} className="pnc-badge" style={{ background: "var(--pnc-surface-muted)", color: "var(--pnc-text-secondary)", fontSize: 11 }}>
                      {MODULE_LABELS[mod] ?? mod}
                    </span>
                  ))}
                </div>
              </div>
            ))}
          </div>

          {/* Synced Order Ledger */}
          <section className="pnc-card pnc-stagger-3">
            <h2 style={{ marginTop: 0, fontSize: 17 }}>Recent Orders Synced From Local Compact Outboxes</h2>
            {dashboard.recentSyncedOrders.length === 0 ? (
              <p style={{ color: "var(--pnc-text-muted)", fontSize: 13 }}>
                No orders synced from local restaurant terminals yet. Create an order in the Local Client POS or Guest QR Menu to watch live cloud sync!
              </p>
            ) : (
              <div style={{ overflowX: "auto" }}>
                <table className="pnc-table">
                  <thead>
                    <tr>
                      <th>Order Ref</th>
                      <th>Outlet</th>
                      <th>Channel</th>
                      <th>Items</th>
                      <th>Total (INR)</th>
                      <th>Occurred</th>
                      <th>Synced To Cloud</th>
                    </tr>
                  </thead>
                  <tbody>
                    {dashboard.recentSyncedOrders.map((ord) => (
                      <tr key={ord.syncRecordId}>
                        <td style={{ fontFamily: "monospace", fontWeight: 700 }}>{ord.localOrderRef}</td>
                        <td>{ord.outletName}</td>
                        <td><span className="pnc-badge pnc-badge-accent">{ord.channel}</span></td>
                        <td>{ord.itemCount}</td>
                        <td style={{ fontWeight: 700 }}>{(ord.orderTotalMinor / 100).toFixed(2)}</td>
                        <td>{new Date(ord.occurredAtUtc).toLocaleString()}</td>
                        <td>{new Date(ord.syncedAtUtc).toLocaleString()}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
          </section>
        </>
      )}
    </div>
  );
}
