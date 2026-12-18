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
import type { TenantMetadata, TenantUsageOutlet, TenantUsageReport } from "./types";

const ONLINE_WINDOW_MS = 24 * 60 * 60 * 1000;

export interface UsageIndex {
  days: string[];
  fleetActiveOutlets: number[];
  fleetHeartbeats: number[];
  byTenant: Map<string, { heartbeats: number[]; activeOutlets: number[]; outlets: TenantUsageOutlet[] }>;
  outlets: TenantUsageOutlet[];
}

function windowDays(count: number): string[] {
  const now = new Date();
  return Array.from({ length: count }, (_, i) =>
    new Date(Date.UTC(now.getUTCFullYear(), now.getUTCMonth(), now.getUTCDate() - (count - 1 - i))).toISOString().slice(0, 10)
  );
}

export function buildUsageIndex(report: TenantUsageReport | null): UsageIndex | null {
  if (!report) return null;
  const days = windowDays(report.windowDays || 14);
  const pos = new Map(days.map((d, i) => [d, i]));
  const blank = () => days.map(() => 0);
  const fleetActiveOutlets = blank();
  const fleetHeartbeats = blank();
  const byTenant: UsageIndex["byTenant"] = new Map();
  const entry = (id: string) => {
    let e = byTenant.get(id);
    if (!e) {
      e = { heartbeats: blank(), activeOutlets: blank(), outlets: [] };
      byTenant.set(id, e);
    }
    return e;
  };

  for (const row of report.daily) {
    const i = pos.get(row.day);
    if (i === undefined) continue;
    const e = entry(row.tenantId);
    e.heartbeats[i] += row.heartbeats;
    e.activeOutlets[i] += row.activeOutlets;
    fleetHeartbeats[i] += row.heartbeats;
    fleetActiveOutlets[i] += row.activeOutlets;
  }
  for (const o of report.outlets) entry(o.tenantId).outlets.push(o);

  return { days, fleetActiveOutlets, fleetHeartbeats, byTenant, outlets: report.outlets };
}

const isOnline = (o: TenantUsageOutlet) => Date.now() - new Date(o.lastSeenUtc).getTime() < ONLINE_WINDOW_MS;

function shortDay(day: string): string {
  return new Date(`${day}T00:00:00Z`).toLocaleDateString("en-IN", { day: "numeric", month: "short", timeZone: "UTC" });
}

export function relativeTime(iso: string): string {
  const mins = Math.round((Date.now() - new Date(iso).getTime()) / 60000);
  if (mins < 1) return "just now";
  if (mins < 60) return `${mins}m ago`;
  const hrs = Math.round(mins / 60);
  if (hrs < 48) return `${hrs}h ago`;
  return `${Math.round(hrs / 24)}d ago`;
}

function compareVersions(a: string, b: string): number {
  const pa = a.split(/[.-]/).map((n) => parseInt(n, 10) || 0);
  const pb = b.split(/[.-]/).map((n) => parseInt(n, 10) || 0);
  for (let i = 0; i < Math.max(pa.length, pb.length); i++) {
    const d = (pb[i] ?? 0) - (pa[i] ?? 0);
    if (d) return d;
  }
  return 0;
}

interface BarsProps {
  values: number[];
  days: string[];
  unit: string;
  height: number;
  className?: string;
}

function Bars({ values, days, unit, height, className }: BarsProps) {
  const max = Math.max(1, ...values);
  const step = 10;
  const barW = 7;
  return (
    <svg
      className={`bars ${className ?? ""}`}
      viewBox={`0 0 ${values.length * step} ${height}`}
      preserveAspectRatio="none"
      aria-hidden="true"
      focusable="false"
    >
      {values.map((v, i) => {
        const h = v === 0 ? 0 : Math.max(2, (v / max) * height);
        const isToday = i === values.length - 1;
        return (
          <g key={days[i]}>
            <title>{`${shortDay(days[i])}: ${v} ${unit}`}</title>
            <rect className="bar-track" x={i * step} y={0} width={barW} height={height} />
            {h > 0 && <rect className={`bar ${isToday ? "is-today" : ""}`} x={i * step} y={height - h} width={barW} height={h} />}
          </g>
        );
      })}
    </svg>
  );
}

export function FleetUsagePanel({ usage, tenants }: { usage: UsageIndex | null; tenants: TenantMetadata[] }) {
  const stats = useMemo(() => {
    if (!usage) return null;
    const online = usage.outlets.filter(isOnline).length;
    const provisioned = tenants.reduce((sum, t) => sum + (t.outletCount || 0), 0);
    const total = usage.fleetHeartbeats.reduce((a, b) => a + b, 0);
    const peak = Math.max(...usage.fleetActiveOutlets);
    const peakDay = usage.days[usage.fleetActiveOutlets.indexOf(peak)];
    const versions = new Map<string, number>();
    for (const o of usage.outlets) versions.set(o.appVersion, (versions.get(o.appVersion) ?? 0) + 1);
    const versionRows = [...versions.entries()].sort((a, b) => compareVersions(a[0], b[0]));
    return { online, provisioned, total, peak, peakDay, versionRows };
  }, [usage, tenants]);

  if (!usage || !stats) {
    return (
      <section className="usage card" aria-labelledby="usage-title">
        <h2 id="usage-title" className="card-title">Fleet activity</h2>
        <p className="usage-empty">Usage data is unavailable. The control plane may not expose heartbeat aggregates yet.</p>
      </section>
    );
  }

  const today = usage.fleetActiveOutlets[usage.fleetActiveOutlets.length - 1];
  const latest = stats.versionRows[0]?.[0];
  const chartLabel = `Daily reporting outlets over the last ${usage.days.length} days. Today ${today}, peak ${stats.peak} on ${shortDay(stats.peakDay)}.`;

  return (
    <section className="usage card" aria-labelledby="usage-title">
      <div className="usage-head">
        <div>
          <h2 id="usage-title" className="card-title">Fleet activity</h2>
          <p className="usage-sub">Anonymized license heartbeats · last {usage.days.length} days (UTC)</p>
        </div>
        <dl className="usage-stats">
          <div>
            <dt>Online now</dt>
            <dd>
              {stats.online}
              <span className="usage-of"> / {stats.provisioned || usage.outlets.length}</span>
            </dd>
          </div>
          <div>
            <dt>Heartbeats</dt>
            <dd>{stats.total.toLocaleString("en-IN")}</dd>
          </div>
        </dl>
      </div>

      <div className="usage-body">
        <figure className="usage-chart">
          <figcaption className="usage-label">Reporting outlets per day</figcaption>
          <div className="usage-plot" role="img" aria-label={chartLabel}>
            <span className="usage-axis" aria-hidden="true">{Math.max(1, stats.peak)}</span>
            <Bars values={usage.fleetActiveOutlets} days={usage.days} unit="outlets" height={100} />
          </div>
          <div className="usage-ticks" aria-hidden="true">
            <span>{shortDay(usage.days[0])}</span>
            <span>Today</span>
          </div>
        </figure>

        <div className="usage-versions">
          <h3 className="usage-label">App versions in the field</h3>
          {stats.versionRows.length === 0 ? (
            <p className="usage-empty">No outlets have reported yet.</p>
          ) : (
            <ul>
              {stats.versionRows.map(([version, count]) => (
                <li key={version} className={version === latest ? "is-latest" : ""}>
                  <span className="usage-ver">
                    v{version}
                    {version === latest && <span className="usage-tag">Latest</span>}
                  </span>
                  <span className="usage-meter" aria-hidden="true">
                    <span style={{ width: `${(count / usage.outlets.length) * 100}%` }} />
                  </span>
                  <span className="usage-count">
                    {count}
                    <span className="sr-only"> {count === 1 ? "outlet" : "outlets"}</span>
                  </span>
                </li>
              ))}
            </ul>
          )}
        </div>
      </div>
    </section>
  );
}

export function TenantActivity({ usage, tenant }: { usage: UsageIndex | null; tenant: TenantMetadata }) {
  if (!usage) return null;
  const data = usage.byTenant.get(tenant.tenantId);
  const heartbeats = data?.heartbeats ?? usage.days.map(() => 0);
  const outlets = data?.outlets ?? [];
  const online = outlets.filter(isOnline).length;
  const lastSeen = outlets.reduce<string | null>((acc, o) => (!acc || o.lastSeenUtc > acc ? o.lastSeenUtc : acc), null);
  const activeDays = heartbeats.filter((v) => v > 0).length;
  const silent = !lastSeen || Date.now() - new Date(lastSeen).getTime() > 3 * ONLINE_WINDOW_MS;

  return (
    <div className="activity">
      <div
        className="activity-plot"
        role="img"
        aria-label={`${tenant.brandName}: active on ${activeDays} of the last ${usage.days.length} days.`}
      >
        <Bars values={heartbeats} days={usage.days} unit="heartbeats" height={28} className="bars-sm" />
      </div>
      <p className="activity-meta">
        <span className={`activity-dot ${silent ? "is-silent" : online > 0 ? "is-online" : ""}`} aria-hidden="true" />
        {lastSeen ? (
          <>
            <span>
              {online}/{tenant.outletCount || outlets.length} outlets online
            </span>
            <span>Last seen {relativeTime(lastSeen)}</span>
            <span>{activeDays}/{usage.days.length} days active</span>
          </>
        ) : (
          <span>No heartbeats received yet</span>
        )}
      </p>
    </div>
  );
}
