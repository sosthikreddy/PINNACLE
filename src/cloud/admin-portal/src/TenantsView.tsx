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

import { useMemo, useState } from "react";
import { ArrowRight } from "lucide-react";
import type { AdminFetch, Notify } from "./api";
import { AdminLink } from "./router";
import { FleetUsagePanel, type UsageIndex } from "./TenantUsage";
import type { BusinessProfilePresetDefinition, TenantMetadata } from "./types";
import { Badge, EmptyState, PageHeader, SearchField, StatusBadge, formatDate } from "./ui";

interface Props {
  adminFetch: AdminFetch;
  tenants: TenantMetadata[];
  usage: UsageIndex | null;
  businessProfiles: BusinessProfilePresetDefinition[];
  notify: Notify;
  onRefresh: () => Promise<void>;
}

export function TenantsView({ tenants, usage }: Props) {
  const [search, setSearch] = useState("");
  const [statusFilter, setStatusFilter] = useState("ALL");
  const [packFilter, setPackFilter] = useState("ALL");

  const packs = useMemo(
    () => Array.from(new Set(tenants.map((t) => t.jurisdictionPackId))).sort(),
    [tenants]
  );

  const filtered = useMemo(() => {
    return tenants.filter((t) => {
      if (statusFilter !== "ALL" && t.licenseStatus !== statusFilter) return false;
      if (packFilter !== "ALL" && t.jurisdictionPackId !== packFilter) return false;
      if (!search.trim()) return true;
      const q = search.toLowerCase();
      return (
        t.brandName.toLowerCase().includes(q) ||
        (t.legalName || "").toLowerCase().includes(q) ||
        t.tenantId.toLowerCase().includes(q)
      );
    });
  }, [tenants, statusFilter, packFilter, search]);

  const activeCount = tenants.filter((t) => t.licenseStatus === "ACTIVE").length;
  const revokedCount = tenants.filter(
    (t) => t.licenseStatus === "REVOKED" || t.licenseStatus === "SUSPENDED"
  ).length;

  return (
    <div className="page">
      <PageHeader
        eyebrow="Control Plane / Tenants"
        title="Tenants &amp; Isolation Registry"
        description="Search provisioned hospitality organizations, verify RLS boundaries, and inspect store presets or entitlements."
        actions={<Badge tone="info">Zero Restaurant Bills / Menus / Guest PII Exposed</Badge>}
      />

      <div className="ops-kpi-grid">
        <div className="ops-kpi-card">
          <div className="ops-kpi-head"><span>Total Tenants</span></div>
          <div className="ops-kpi-num">{tenants.length}</div>
          <div className="hint">{packs.length} statutory tax packs</div>
        </div>
        <div className="ops-kpi-card">
          <div className="ops-kpi-head"><span>Active Licenses</span></div>
          <div className="ops-kpi-num">{activeCount}</div>
          <div className="hint">Verified operational groups</div>
        </div>
        <div className="ops-kpi-card">
          <div className="ops-kpi-head"><span>Pending / Trial</span></div>
          <div className="ops-kpi-num">
            {tenants.length - activeCount - revokedCount}
          </div>
          <div className="hint">Onboarding or trial setup</div>
        </div>
        <div className="ops-kpi-card">
          <div className="ops-kpi-head"><span>Revoked / Suspended</span></div>
          <div className="ops-kpi-num">{revokedCount}</div>
          <div className="hint">Isolated by kill-switch</div>
        </div>
      </div>

      <div className="toolbar" style={{ marginBottom: 14 }}>
        <div style={{ display: "flex", gap: 6, flexWrap: "wrap" }}>
          {["ALL", "ACTIVE", "TRIAL_ACTIVE", "REVOKED", "SUSPENDED"].map((st) => (
            <button
              key={st}
              type="button"
              className={`btn btn-sm ${statusFilter === st ? "btn-primary" : "btn-secondary"}`}
              onClick={() => setStatusFilter(st)}
            >
              {st}
            </button>
          ))}
        </div>
        <SearchField
          label="Search Tenants"
          value={search}
          onChange={setSearch}
          placeholder="Search brand, legal name, tenant ID..."
        />
      </div>

      {packs.length > 0 && (
        <div style={{ display: "flex", gap: 6, flexWrap: "wrap", marginBottom: 16 }}>
          <button
            type="button"
            className={`btn btn-sm ${packFilter === "ALL" ? "btn-primary" : "btn-secondary"}`}
            onClick={() => setPackFilter("ALL")}
          >
            All Packs
          </button>
          {packs.map((pack) => (
            <button
              key={pack}
              type="button"
              className={`btn btn-sm mono ${packFilter === pack ? "btn-primary" : "btn-secondary"}`}
              onClick={() => setPackFilter(pack)}
            >
              {pack}
            </button>
          ))}
        </div>
      )}

      {filtered.length === 0 ? (
        <EmptyState title="No tenants match your search criteria">
          Clear status or jurisdiction filters to inspect all provisioned organizations.
        </EmptyState>
      ) : (
        <div className="ops-card">
          <div className="ops-table-wrap">
            <table className="ops-table">
              <thead>
                <tr>
                  <th>Brand &amp; Legal Name</th>
                  <th>Tenant ID</th>
                  <th>POS Edition</th>
                  <th>Jurisdiction Pack</th>
                  <th>Outlets</th>
                  <th>License Status</th>
                  <th>Created UTC</th>
                  <th>Action</th>
                </tr>
              </thead>
              <tbody>
                {filtered.map((t) => (
                  <tr key={t.tenantId}>
                    <td>
                      <strong>{t.brandName}</strong>
                      <div className="hint">{t.legalName || "—"}</div>
                    </td>
                    <td className="mono" style={{ fontSize: 12 }}>{t.tenantId.slice(0, 12)}…</td>
                    <td className="mono">{t.posProfile || "FullService"}</td>
                    <td className="mono">{t.jurisdictionPackId}</td>
                    <td className="mono">{t.outletCount}</td>
                    <td><StatusBadge status={t.licenseStatus || "ACTIVE"} /></td>
                    <td style={{ fontSize: 12 }}>{formatDate(t.createdAtUtc)}</td>
                    <td>
                      <AdminLink to={`/tenants/${t.tenantId}`} className="btn btn-secondary btn-sm">
                        Inspect <ArrowRight size={13} />
                      </AdminLink>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </div>
      )}

      <div style={{ marginTop: 18 }}>
        <FleetUsagePanel usage={usage} tenants={tenants} />
      </div>
    </div>
  );
}
