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
import { ChevronDown } from "lucide-react";
import { TenantFeatureEditor, TenantPresetEditor } from "./TenantEditors";
import { FleetUsagePanel, TenantActivity, buildUsageIndex } from "./TenantUsage";
import { errorMessage, type AdminFetch, type Notify } from "./api";
import { EmptyState, PageHeader, SearchField, StatusBadge, formatDate, humanize } from "./ui";
import type { BusinessProfilePresetDefinition, TenantMetadata, TenantUsageReport } from "./types";

interface Props {
  adminFetch: AdminFetch;
  tenants: TenantMetadata[];
  usage: TenantUsageReport | null;
  businessProfiles: BusinessProfilePresetDefinition[];
  notify: Notify;
  onRefresh: () => Promise<void>;
}

type Panel = "preset" | "features";

export function TenantsView({ adminFetch, tenants, usage, businessProfiles, notify, onRefresh }: Props) {
  const usageIndex = useMemo(() => buildUsageIndex(usage), [usage]);
  const [query, setQuery] = useState("");
  const [open, setOpen] = useState<{ id: string; panel: Panel } | null>(null);
  const [confirmRevoke, setConfirmRevoke] = useState<string | null>(null);
  const [busyId, setBusyId] = useState<string | null>(null);

  const visible = useMemo(() => {
    const q = query.trim().toLowerCase();
    if (!q) return tenants;
    return tenants.filter((t) =>
      [t.brandName, t.legalName, t.tenantId, t.ownerUsername ?? "", t.stateOrRegion].some((v) => v.toLowerCase().includes(q))
    );
  }, [tenants, query]);

  async function toggleRevoke(t: TenantMetadata) {
    const isRevoked = t.licenseStatus === "REVOKED";
    setBusyId(t.tenantId);
    try {
      const resp = await adminFetch(`/api/v1/admin/tenants/${t.tenantId}/${isRevoked ? "restore" : "revoke"}`, {
        method: "POST",
        body: isRevoked ? undefined : { reason: "Revoked via Platform Operations Portal" }
      });
      if (!resp.ok) throw new Error("Tenant update failed.");
      notify("ok", `${t.brandName} ${isRevoked ? "restored" : "revoked"}.`);
      setConfirmRevoke(null);
      await onRefresh();
    } catch (ex) {
      notify("danger", errorMessage(ex));
    } finally {
      setBusyId(null);
    }
  }

  const togglePanel = (id: string, panel: Panel) =>
    setOpen((cur) => (cur?.id === id && cur.panel === panel ? null : { id, panel }));

  return (
    <div className="view">
      <PageHeader
        eyebrow="Isolation & kill-switch registry"
        title="Tenants"
        description={`${tenants.length} provisioned restaurant ${tenants.length === 1 ? "tenant" : "tenants"}. Config and feature changes re-sign the license bundle.`}
      />

      {tenants.length > 0 && <FleetUsagePanel usage={usageIndex} tenants={tenants} />}

      <div className="toolbar">
        <SearchField value={query} onChange={setQuery} label="Search tenants" placeholder="Search brand, legal name, ID…" />
      </div>

      {visible.length === 0 ? (
        <EmptyState title={query ? "No matching tenants" : "No tenants yet"}>
          {query ? "Try a different brand or tenant ID." : "Tenants appear here once a license request is approved."}
        </EmptyState>
      ) : (
        <ul className="tenant-list">
          {visible.map((t) => {
            const revoked = t.licenseStatus === "REVOKED";
            const panel = open?.id === t.tenantId ? open.panel : null;
            return (
              <li key={t.tenantId} className={`tenant ${revoked ? "is-revoked" : ""}`}>
                <div className="tenant-row">
                  <div className="tenant-id">
                    <h2 className="tenant-name">{t.brandName}</h2>
                    <p className="tenant-sub">
                      {t.legalName} · <code>{t.tenantId}</code>
                    </p>
                  </div>
                  <StatusBadge status={t.licenseStatus || "ACTIVE"} />
                </div>

                <dl className="tenant-facts">
                  <div>
                    <dt>Vertical</dt>
                    <dd>
                      {humanize(t.businessProfile || "FULL_DINING")} <span className="ver">v{t.configVersion || 1}</span>
                    </dd>
                  </div>
                  <div>
                    <dt>Region</dt>
                    <dd>
                      {t.stateOrRegion ? `${t.stateOrRegion}, ` : ""}
                      {t.countryCode} · {t.jurisdictionPackId}
                    </dd>
                  </div>
                  <div>
                    <dt>Outlets</dt>
                    <dd>{t.outletCount}</dd>
                  </div>
                  <div>
                    <dt>Valid until</dt>
                    <dd>{formatDate(t.validUntilUtc)}</dd>
                  </div>
                </dl>

                <TenantActivity usage={usageIndex} tenant={t} />

                {revoked && t.revocationReason && <p className="req-note req-note-danger">{t.revocationReason}</p>}

                <div className="tenant-actions">
                  <button
                    type="button"
                    className={`btn btn-ghost btn-sm ${panel === "preset" ? "is-open" : ""}`}
                    aria-expanded={panel === "preset"}
                    onClick={() => togglePanel(t.tenantId, "preset")}
                  >
                    Vertical config
                    <ChevronDown size={14} aria-hidden="true" className="chev" />
                  </button>
                  <button
                    type="button"
                    className={`btn btn-ghost btn-sm ${panel === "features" ? "is-open" : ""}`}
                    aria-expanded={panel === "features"}
                    onClick={() => togglePanel(t.tenantId, "features")}
                  >
                    Features · {(t.enabledModules ?? []).length}
                    <ChevronDown size={14} aria-hidden="true" className="chev" />
                  </button>
                  <span className="spacer" />
                  {revoked ? (
                    <button type="button" className="btn btn-primary btn-sm" disabled={busyId === t.tenantId} onClick={() => void toggleRevoke(t)}>
                      Restore tenant
                    </button>
                  ) : confirmRevoke === t.tenantId ? (
                    <span className="btn-group">
                      <button type="button" className="btn btn-quiet btn-sm" onClick={() => setConfirmRevoke(null)}>
                        Cancel
                      </button>
                      <button type="button" className="btn btn-danger btn-sm" disabled={busyId === t.tenantId} onClick={() => void toggleRevoke(t)}>
                        Confirm revoke
                      </button>
                    </span>
                  ) : (
                    <button type="button" className="btn btn-danger-ghost btn-sm" onClick={() => setConfirmRevoke(t.tenantId)}>
                      Revoke
                    </button>
                  )}
                </div>

                {panel === "preset" && (
                  <TenantPresetEditor
                    tenant={t}
                    adminFetch={adminFetch}
                    businessProfiles={businessProfiles}
                    notify={notify}
                    onDone={async () => {
                      setOpen(null);
                      await onRefresh();
                    }}
                  />
                )}
                {panel === "features" && (
                  <TenantFeatureEditor
                    tenant={t}
                    adminFetch={adminFetch}
                    notify={notify}
                    onDone={async () => {
                      setOpen(null);
                      await onRefresh();
                    }}
                  />
                )}
              </li>
            );
          })}
        </ul>
      )}
    </div>
  );
}
