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

import { useMemo } from "react";
import { Activity, AlertTriangle, Building2, KeyRound, ShieldCheck } from "lucide-react";
import type { AdminHeartbeatItem } from "./opsTypes";
import { AdminLink } from "./router";
import type {
  AdminLicenseRequestItem,
  PlatformSettingsSpec,
  TenantMetadata,
  TenantUsageReport
} from "./types";
import { Badge, PageHeader, StatusBadge, formatDate } from "./ui";

interface Props {
  tenants: TenantMetadata[];
  requests: AdminLicenseRequestItem[];
  usage: TenantUsageReport | null;
  heartbeats: AdminHeartbeatItem[];
  settings: PlatformSettingsSpec | null;
  onQuickApprove: (requestId: string) => void;
  onQuickRejectPrompt: () => void;
}

export function AdminDashboardView({
  tenants,
  requests,
  usage,
  heartbeats,
  settings,
  onQuickApprove,
  onQuickRejectPrompt
}: Props) {
  const pending = useMemo(
    () => requests.filter((r) => r.status === "PENDING_APPROVAL"),
    [requests]
  );

  const activeTenants = useMemo(
    () => tenants.filter((t) => t.licenseStatus === "ACTIVE").length,
    [tenants]
  );
  const revokedTenants = useMemo(
    () => tenants.filter((t) => t.licenseStatus === "REVOKED" || t.licenseStatus === "SUSPENDED").length,
    [tenants]
  );
  const totalOutlets = useMemo(
    () => tenants.reduce((acc, t) => acc + (t.outletCount || 0), 0),
    [tenants]
  );

  const dailyBuckets = useMemo(() => {
    const byDay = new Map<string, number>();
    for (const d of usage?.daily ?? []) {
      byDay.set(d.day, (byDay.get(d.day) ?? 0) + (d.heartbeats || 0));
    }
    const sorted = Array.from(byDay.entries())
      .sort((a, b) => a[0].localeCompare(b[0]))
      .slice(-14);
    if (sorted.length === 0) return [];
    const maxVal = Math.max(1, ...sorted.map(([, v]) => v));
    return sorted.map(([day, val], idx) => ({
      label: day.slice(5, 10),
      value: val,
      pct: Math.max(8, Math.round((val / maxVal) * 100)),
      isToday: idx === sorted.length - 1
    }));
  }, [usage]);

  const versionBreakdown = useMemo(() => {
    const counts = new Map<string, number>();
    for (const hb of heartbeats) {
      const ver = hb.appVersion || "unknown";
      counts.set(ver, (counts.get(ver) || 0) + 1);
    }
    const total = Math.max(1, heartbeats.length);
    return Array.from(counts.entries())
      .sort((a, b) => b[1] - a[1])
      .slice(0, 5)
      .map(([version, count]) => ({
        version,
        count,
        pct: Math.round((count / total) * 100)
      }));
  }, [heartbeats]);

  return (
    <div className="page">
      <PageHeader
        eyebrow="Internal Control Plane"
        title="Platform Operations Overview"
        description="Zero-PII operational telemetry, license queue velocity, and Ed25519 trust state across provisioned tenants."
        actions={
          <span className="ops-zone-badge">
            Approval Mode: {settings?.approvalMode ?? "MANUAL"}
          </span>
        }
      />

      <div className="ops-kpi-grid">
        <div className="ops-kpi-card">
          <div className="ops-kpi-head">
            <span>Pending Approvals</span>
            <AlertTriangle size={16} />
          </div>
          <div className="ops-kpi-num">{pending.length}</div>
          <div className="hint">
            {settings?.approvalMode === "AUTO" ? "Auto-policy configured" : "Manual review gate active"}
          </div>
        </div>

        <div className="ops-kpi-card">
          <div className="ops-kpi-head">
            <span>Provisioned Tenants</span>
            <Building2 size={16} />
          </div>
          <div className="ops-kpi-num">{tenants.length}</div>
          <div className="hint">{totalOutlets} outlets registered across all groups</div>
        </div>

        <div className="ops-kpi-card">
          <div className="ops-kpi-head">
            <span>Active / Revoked</span>
            <ShieldCheck size={16} />
          </div>
          <div className="ops-kpi-num">
            {activeTenants} <span style={{ color: "var(--muted)", fontSize: 20 }}>/ {revokedTenants}</span>
          </div>
          <div className="hint">Strict tenant isolation enforced</div>
        </div>

        <div className="ops-kpi-card">
          <div className="ops-kpi-head">
            <span>Heartbeat Check-Ins</span>
            <Activity size={16} />
          </div>
          <div className="ops-kpi-num">{heartbeats.length}</div>
          <div className="hint">Recent anonymised outlet heartbeats</div>
        </div>
      </div>

      <div className="ops-split-grid">
        <section className="ops-card">
          <div className="ops-card-head">
            <div>
              <h2 style={{ margin: 0, fontSize: 16 }}>14-Day Anonymised Fleet Activity</h2>
              <div className="hint">Daily check-ins and sync volume without restaurant operational PII.</div>
            </div>
            <Badge tone="info">Zero Restaurant PII</Badge>
          </div>
          {dailyBuckets.length === 0 ? (
            <div className="hint" style={{ padding: "24px 0" }}>
              No fleet telemetry days recorded in the 14-day window yet.
            </div>
          ) : (
            <div className="ops-bars" aria-label="14-day fleet activity chart">
              {dailyBuckets.map((b) => (
                <div key={b.label} className="ops-bar-col" title={`${b.label}: ${b.value}`}>
                  <div
                    className={`ops-bar-fill ${b.isToday ? "is-today" : ""}`}
                    style={{ height: `${b.pct}%` }}
                  />
                  <span style={{ fontSize: 10, color: "var(--muted)" }}>{b.label}</span>
                </div>
              ))}
            </div>
          )}
        </section>

        <section className="ops-card">
          <div className="ops-card-head">
            <div>
              <h2 style={{ margin: 0, fontSize: 16 }}>App Versions in Field</h2>
              <div className="hint">Reported by active Local Outlet Hubs.</div>
            </div>
            <AdminLink to="/releases" className="btn btn-secondary btn-sm">
              Releases
            </AdminLink>
          </div>

          {versionBreakdown.length === 0 ? (
            <div className="hint">No hub heartbeat versions reported yet.</div>
          ) : (
            <div style={{ display: "flex", flexDirection: "column", gap: 10 }}>
              {versionBreakdown.map((v) => (
                <div key={v.version}>
                  <div style={{ display: "flex", justifyContent: "space-between", fontSize: 12.5, marginBottom: 4 }}>
                    <strong className="mono">{v.version}</strong>
                    <span className="mono">{v.pct}% ({v.count})</span>
                  </div>
                  <div style={{ height: 6, borderRadius: 999, background: "var(--line)", overflow: "hidden" }}>
                    <div style={{ width: `${v.pct}%`, height: "100%", background: "#131b2e" }} />
                  </div>
                </div>
              ))}
            </div>
          )}
        </section>
      </div>

      <section className="ops-card">
        <div className="ops-card-head">
          <div style={{ display: "flex", alignItems: "center", gap: 8 }}>
            <KeyRound size={17} />
            <h2 style={{ margin: 0, fontSize: 16 }}>Pending License Review Action Queue</h2>
          </div>
          <AdminLink to="/subscriptions" className="btn btn-secondary btn-sm">
            Open Full Queue →
          </AdminLink>
        </div>

        {pending.length === 0 ? (
          <div className="hint">All onboarding and commercial license requests have been processed.</div>
        ) : (
          <div className="ops-table-wrap">
            <table className="ops-table">
              <thead>
                <tr>
                  <th>Tenant / Outlet</th>
                  <th>Plan / Edition</th>
                  <th>Payment Status</th>
                  <th>Submitted UTC</th>
                  <th>Quick Actions</th>
                </tr>
              </thead>
              <tbody>
                {pending.slice(0, 6).map((r) => (
                  <tr key={r.requestId}>
                    <td>
                      <strong>{r.brandName}</strong>
                      <div className="hint">{r.outletName}</div>
                    </td>
                    <td>
                      <Badge tone="neutral">{r.planType}</Badge>{" "}
                      <span className="mono" style={{ fontSize: 12 }}>{r.posProfile}</span>
                    </td>
                    <td>
                      <StatusBadge status={r.paymentStatus} />
                    </td>
                    <td style={{ fontSize: 12 }}>{formatDate(r.createdAtUtc)}</td>
                    <td>
                      <div style={{ display: "flex", gap: 6, flexWrap: "wrap" }}>
                        <button
                          type="button"
                          className="btn btn-primary btn-sm"
                          onClick={() => onQuickApprove(r.requestId)}
                        >
                          Approve
                        </button>
                        <button
                          type="button"
                          className="btn btn-secondary btn-sm"
                          onClick={onQuickRejectPrompt}
                        >
                          Review in Queue
                        </button>
                      </div>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </section>
    </div>
  );
}
