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

import { useState } from "react";
import {
  formatMoney,
  type OwnerCloudDashboardPayload,
  type OwnerCloudPulsePayload,
  type SoftwareDownloadsPayload
} from "../types";

interface Props {
  downloads: SoftwareDownloadsPayload | null;
  cloudDashboard: OwnerCloudDashboardPayload | null;
  cloudPulse?: OwnerCloudPulsePayload | null;
  accessToken?: string;
  onRefresh: () => Promise<void>;
}

export function SoftwareDownloadsView({ downloads, cloudDashboard, cloudPulse, accessToken, onRefresh }: Props) {
  const [copied, setCopied] = useState(false);

  async function resolveCloudApproval(approvalId: string, approve: boolean) {
    if (!accessToken) return;
    await fetch(`/api/v1/owner/cloud/remote-approvals/${approvalId}/resolve`, {
      method: "POST",
      headers: { "Content-Type": "application/json", Authorization: `Bearer ${accessToken}` },
      body: JSON.stringify({ approve })
    });
    await onRefresh();
  }

  async function copyLicenseKey(key: string) {
    await navigator.clipboard.writeText(key);
    setCopied(true);
    setTimeout(() => setCopied(false), 2000);
  }

  const desktopArtifact = downloads?.artifacts.find((a) => a.platform === "windows-desktop");
  const androidArtifacts = downloads?.artifacts.filter((a) => a.platform === "android-apk") ?? [];

  return (
    <div style={{ display: "grid", gap: 18 }}>
      <div className="glass-card glass-card-strong">
        <div className="split-header">
          <div>
            <span className="eyebrow">Stage 6 — Licensed Software Distribution</span>
            <h2 className="section-title">Software Installers &amp; License Activation Key</h2>
          </div>
          <button type="button" className="btn btn-secondary" onClick={() => void onRefresh()}>
            Refresh Approval Status
          </button>
        </div>

        {!downloads?.unlocked ? (
          <div className="alert warn" style={{ marginTop: 14 }}>
            <strong>Downloads Locked ({downloads?.status ?? "UNSUBMITTED"}):</strong>{" "}
            {downloads?.message || "Submit your POS configuration and await approval before installers unlock."}
          </div>
        ) : (
          <div style={{ display: "grid", gap: 16, marginTop: 14 }}>
            <div className="alert ok">
              <strong>License Status: {downloads.status}</strong> — Approved POS Tier:{" "}
              <code>{downloads.posProfile}</code>{" "}
              {downloads.activatedAtUtc
                ? `(Activated on ${new Date(downloads.activatedAtUtc).toLocaleDateString()})`
                : "(Waiting for first Master PC Application login to go live)"}
            </div>

            {downloads.licenseKey && (
              <div className="glass-card" style={{ display: "flex", justifyContent: "space-between", alignItems: "center", flexWrap: "wrap", gap: 12 }}>
                <div>
                  <span className="eyebrow">Your Restaurant Master License Key</span>
                  <div style={{ fontSize: 22, fontWeight: 800, fontFamily: "ui-monospace, monospace", letterSpacing: 1 }}>
                    {downloads.licenseKey}
                  </div>
                  <div className="subtitle" style={{ fontSize: 13 }}>
                    Signed download links expire automatically every 15 minutes for security. Click Refresh anytime for new links.
                  </div>
                </div>
                <button type="button" className="btn btn-primary" onClick={() => void copyLicenseKey(downloads.licenseKey!)}>
                  {copied ? "Copied!" : "Copy License Key"}
                </button>
              </div>
            )}

            {desktopArtifact && (
              <div className="glass-card">
                <div className="split-header">
                  <div>
                    <span className="pill accent">1. Restaurant Counter Computer</span>
                    <h3 style={{ margin: "6px 0 4px" }}>{desktopArtifact.displayName}</h3>
                    <p className="subtitle" style={{ margin: 0, fontSize: 13.5 }}>{desktopArtifact.description}</p>
                  </div>
                  <a className="btn btn-primary" href={desktopArtifact.signedDownloadUrl} download={desktopArtifact.fileName}>
                    Download Windows Master Setup (.zip)
                  </a>
                </div>
              </div>
            )}

            <div className="glass-card">
              <span className="pill accent">2. Paired Android Applications (Signed Release APKs)</span>
              <h3 style={{ margin: "8px 0 12px" }}>Install onto Staff Phones, Kitchen Screens &amp; Owner Tablets</h3>
              <div className="grid-3">
                {androidArtifacts.map((apk) => (
                  <div key={apk.artifactId} className="glass-card kpi-card" style={{ padding: 14 }}>
                    <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center" }}>
                      <strong>{apk.displayName}</strong>
                      <span className="pill muted">v{apk.version}</span>
                    </div>
                    <span className="subtitle" style={{ fontSize: 12.5 }}>{apk.description}</span>
                    <a className="btn btn-secondary" href={apk.signedDownloadUrl} download={apk.fileName} style={{ textAlign: "center", marginTop: 6 }}>
                      Download APK
                    </a>
                  </div>
                ))}
              </div>
            </div>

            <div className="glass-card">
              <span className="eyebrow">Stage 7 — How To Go Live</span>
              <ol className="subtitle" style={{ lineHeight: 1.75, paddingLeft: 20, margin: "8px 0 0" }}>
                <li>Extract <code>PINNACLE-Restaurant-Client-Setup.zip</code> on your counter Windows computer and run <code>1-INSTALL-RESTAURANT-CLIENT.bat</code> (set your own Local Staff PIN).</li>
                <li>Open <strong>Local Master App</strong> (<code>http://127.0.0.1:5000/local-pos/</code> or Desktop shortcut).</li>
                <li>Enter your <strong>Owner Email</strong>, <strong>Password</strong>, and <strong>License Key</strong> above, then click <strong>Activate &amp; Go Live</strong>.</li>
                <li>Your service immediately transitions to <strong>ACTIVE</strong>, paired Android apps authorize on Wi-Fi, and live orders sync to your remote dashboard below.</li>
              </ol>
            </div>
          </div>
        )}
      </div>

      {cloudDashboard && (
        <div className="glass-card">
          <span className="eyebrow">Remote Cloud Outlet Monitor</span>
          <h2 className="section-title">Live Synced Multi-Outlet Overview</h2>
          <div className="grid-3" style={{ margin: "12px 0 16px" }}>
            <div className="glass-card kpi-card">
              <span className="eyebrow">Active Outlets</span>
              <div className="kpi-value">{cloudDashboard.totals.outletCount}</div>
            </div>
            <div className="glass-card kpi-card">
              <span className="eyebrow">Synced Orders Today</span>
              <div className="kpi-value">{cloudDashboard.totals.totalOrdersToday}</div>
            </div>
            <div className="glass-card kpi-card">
              <span className="eyebrow">Gross Revenue Synced</span>
              <div className="kpi-value">
                {formatMoney(cloudDashboard.totals.totalGrossSalesMinorToday, cloudDashboard.tenant.jurisdictionPackId)}
              </div>
            </div>
          </div>

          {cloudDashboard.outlets.length > 0 && (
            <div style={{ overflowX: "auto" }}>
              <table>
                <thead>
                  <tr>
                    <th>Outlet</th>
                    <th>POS Edition</th>
                    <th>Orders</th>
                    <th>Gross Sales</th>
                    <th>Local Outbox Lag</th>
                    <th>Status</th>
                  </tr>
                </thead>
                <tbody>
                  {cloudDashboard.outlets.map((o) => (
                    <tr key={o.outletId}>
                      <td><strong>{o.displayName}</strong> <span className="subtitle">({o.outletCode})</span></td>
                      <td><code>{o.posProfile}</code></td>
                      <td>{o.todayOrdersCount}</td>
                      <td>{formatMoney(o.todayGrossSalesMinor, cloudDashboard.tenant.jurisdictionPackId)}</td>
                      <td>{o.pendingOutboxCount} pending</td>
                      <td><span className={`pill ${o.status === "ACTIVE" ? "ok" : "warn"}`}>{o.status}</span></td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </div>
      )}

      {cloudPulse && (cloudPulse.metrics.length > 0 || cloudPulse.approvals.length > 0) && (
        <div className="glass-card">
          <span className="eyebrow">Owner Mobile Pulse &amp; One-Tap Remote Approvals</span>
          <h2 className="section-title">Live Floor Alerts &amp; Override Requests</h2>
          {cloudPulse.metrics.map((m) => (
            <div key={m.outletId} className="glass-card" style={{ padding: 12, marginBottom: 10 }}>
              <strong>{m.outletName}</strong> &bull; Cash Variance:{" "}
              <code>{formatMoney(m.cashVarianceMinor, cloudDashboard?.tenant.jurisdictionPackId)}</code> &bull; Voids:{" "}
              <strong>{m.voidCountToday}</strong> &bull; Refunds: <strong>{m.refundCountToday}</strong> &bull; Margin Alerts:{" "}
              <strong>{m.unacknowledgedMarginAlerts}</strong>
            </div>
          ))}
          {cloudPulse.approvals.map((a) => (
            <div key={a.approvalId} className="glass-card" style={{ display: "flex", justifyContent: "space-between", alignItems: "center", flexWrap: "wrap", gap: 10, padding: 12, marginTop: 8 }}>
              <div>
                <strong>{a.requestType}</strong> by {a.requestedByName} ({a.outletName}) &mdash; {a.reason}
                {a.signedOverrideToken && <div style={{ fontSize: 12 }}>Ticket: <code>{a.signedOverrideToken}</code></div>}
              </div>
              {a.status === "PENDING" ? (
                <div style={{ display: "flex", gap: 8 }}>
                  <button type="button" className="btn btn-primary" onClick={() => void resolveCloudApproval(a.approvalId, true)}>One-Tap Approve</button>
                  <button type="button" className="btn btn-secondary" onClick={() => void resolveCloudApproval(a.approvalId, false)}>Reject</button>
                </div>
              ) : (
                <span className="pill muted">{a.status}</span>
              )}
            </div>
          ))}
        </div>
      )}
    </div>
  );
}
