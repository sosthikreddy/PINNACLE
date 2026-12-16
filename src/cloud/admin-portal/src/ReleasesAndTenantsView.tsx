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

import { Fragment, useState } from "react";
import type { SoftwareReleaseCatalogItem, TenantMetadata } from "./types";

interface Props {
  adminToken: string;
  releases: SoftwareReleaseCatalogItem[];
  tenants: TenantMetadata[];
  onRefresh: () => Promise<void>;
}

const CONTROLLABLE_MODULES: Array<{ id: string; label: string }> = [
  { id: "pos_core", label: "Core POS Billing" },
  { id: "kds", label: "Kitchen Display (KDS)" },
  { id: "menu_media", label: "Menu Studio" },
  { id: "qr_ordering", label: "Table QR Ordering" },
  { id: "ebill", label: "E-Bill Engine" },
  { id: "inventory_bom", label: "Stock & BOM" },
  { id: "khata", label: "Khata Credit" },
  { id: "payments_dynamic_qr_edc", label: "Dynamic UPI & EDC" },
  { id: "petty_cash_vouchers", label: "Petty Cash Payouts" },
  { id: "lan_multi_terminal_failover", label: "LAN Multi-Terminal" },
  { id: "staff_pin_nfc_switch", label: "PIN/NFC Staff Switch" },
  { id: "menu_pricing_depth", label: "Combos & Channel Pricing" },
  { id: "vendors_po_grn", label: "Suppliers, PO & GRN" },
  { id: "prep_sub_recipes", label: "Prep Batches" },
  { id: "inter_outlet_transfers", label: "Inter-Outlet Transfers" },
  { id: "gst_accounting_exports", label: "Tally/Zoho/GSTR-1" },
  { id: "owner_remote_approvals", label: "Owner Remote Approvals" },
  { id: "kds_expo_throttling", label: "KDS Expo & Throttling" },
  { id: "qr_pay_at_table", label: "QR Pay-at-Table" },
  { id: "whatsapp_automation", label: "WhatsApp Automation" },
  { id: "direct_ordering_logistics", label: "Direct Ordering & Riders" },
  { id: "waitlist_deposit_reservations", label: "Waitlist & Deposits" },
  { id: "gift_cards_meal_packs", label: "Gift Cards & Meal Packs" },
  { id: "staff_training_sandbox", label: "Training Sandbox Mode" },
  { id: "staff_attendance", label: "Attendance" },
  { id: "aggregator_gateway", label: "Aggregators" }
];

export function ReleasesAndTenantsView({ adminToken, releases, tenants, onRefresh }: Props) {
  const [editing, setEditing] = useState<Record<string, SoftwareReleaseCatalogItem>>({});
  const [editingModsFor, setEditingModsFor] = useState<string | null>(null);
  const [draftModules, setDraftModules] = useState<Record<string, string[]>>({});
  const [msg, setMsg] = useState("");
  const [err, setErr] = useState("");

  const headers = {
    "Content-Type": "application/json",
    Authorization: `Bearer ${adminToken}`
  };

  async function saveRelease(item: SoftwareReleaseCatalogItem) {
    setErr("");
    setMsg("");
    try {
      const resp = await fetch(`/api/v1/admin/software-releases/${encodeURIComponent(item.artifactId)}`, {
        method: "PUT",
        headers,
        body: JSON.stringify(item)
      });
      if (!resp.ok) throw new Error("Failed updating release artifact.");
      setMsg(`Updated release '${item.displayName}' v${item.version}.`);
      await onRefresh();
    } catch (ex) {
      setErr(ex instanceof Error ? ex.message : String(ex));
    }
  }

  async function toggleTenantRevoke(tenant: TenantMetadata) {
    setErr("");
    setMsg("");
    const isRevoked = tenant.licenseStatus === "REVOKED";
    try {
      const endpoint = isRevoked
        ? `/api/v1/admin/tenants/${tenant.tenantId}/restore`
        : `/api/v1/admin/tenants/${tenant.tenantId}/revoke`;
      const resp = await fetch(endpoint, {
        method: "POST",
        headers,
        body: isRevoked ? undefined : JSON.stringify({ reason: "Revoked via Platform Operations Portal" })
      });
      if (!resp.ok) throw new Error("Tenant update failed.");
      setMsg(`${tenant.brandName} status updated.`);
      await onRefresh();
    } catch (ex) {
      setErr(ex instanceof Error ? ex.message : String(ex));
    }
  }

  async function saveTenantModules(tenant: TenantMetadata) {
    setErr("");
    setMsg("");
    const selected = draftModules[tenant.tenantId] ?? tenant.enabledModules ?? ["pos_core"];
    try {
      const resp = await fetch(`/api/v1/admin/tenants/${tenant.tenantId}/modules`, {
        method: "PUT",
        headers,
        body: JSON.stringify({ enabledModules: selected })
      });
      if (!resp.ok) throw new Error("Failed updating tenant feature toggles.");
      setMsg(`Updated ${selected.length} feature toggles for ${tenant.brandName}.`);
      setEditingModsFor(null);
      await onRefresh();
    } catch (ex) {
      setErr(ex instanceof Error ? ex.message : String(ex));
    }
  }

  return (
    <div style={{ display: "grid", gap: 18 }}>
      {msg && <div className="alert ok">{msg}</div>}
      {err && <div className="alert error">{err}</div>}

      <div className="glass-card">
        <span className="eyebrow">Managed Binary Distribution</span>
        <h2 className="section-title">Desktop Master &amp; Android APK Release Catalog</h2>
        <p className="subtitle" style={{ marginBottom: 14 }}>
          Only owners whose status is APPROVED_AWAITING_ACTIVATION or ACTIVE can fetch temporary HMAC-signed links for these installers.
        </p>

        <div style={{ display: "grid", gap: 12 }}>
          {releases.map((rel) => {
            const cur = editing[rel.artifactId] ?? rel;
            return (
              <div key={rel.artifactId} className="glass-card" style={{ padding: 14 }}>
                <div className="form-grid-2">
                  <div className="field">
                    <label>{rel.artifactId} ({rel.platform}) — Display Name</label>
                    <input
                      value={cur.displayName}
                      onChange={(e) =>
                        setEditing((p) => ({ ...p, [rel.artifactId]: { ...cur, displayName: e.target.value } }))
                      }
                    />
                  </div>
                  <div className="field">
                    <label>Version &amp; File Name</label>
                    <div style={{ display: "flex", gap: 8 }}>
                      <input
                        value={cur.version}
                        style={{ maxWidth: 110 }}
                        onChange={(e) =>
                          setEditing((p) => ({ ...p, [rel.artifactId]: { ...cur, version: e.target.value } }))
                        }
                      />
                      <input
                        value={cur.fileName}
                        onChange={(e) =>
                          setEditing((p) => ({ ...p, [rel.artifactId]: { ...cur, fileName: e.target.value } }))
                        }
                      />
                    </div>
                  </div>
                </div>
                <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", gap: 12, marginTop: 6 }}>
                  <label style={{ display: "flex", alignItems: "center", gap: 8, fontSize: 13 }}>
                    <input
                      type="checkbox"
                      checked={cur.isActive}
                      onChange={(e) =>
                        setEditing((p) => ({ ...p, [rel.artifactId]: { ...cur, isActive: e.target.checked } }))
                      }
                    />
                    Active in Owner Downloads
                  </label>
                  <button type="button" className="btn btn-secondary" onClick={() => void saveRelease(cur)}>
                    Save Release Entry
                  </button>
                </div>
              </div>
            );
          })}
        </div>
      </div>

      <div className="glass-card">
        <span className="eyebrow">Tenant Isolation &amp; Kill-Switch Registry</span>
        <h2 className="section-title">All Provisioned Restaurant Tenants ({tenants.length})</h2>
        <div style={{ overflowX: "auto", marginTop: 12 }}>
          <table>
            <thead>
              <tr>
                <th>Brand</th>
                <th>POS Profile</th>
                <th>Pack / Region</th>
                <th>Status</th>
                <th>Control</th>
              </tr>
            </thead>
            <tbody>
              {tenants.map((t) => (
                <Fragment key={t.tenantId}>
                  <tr>
                    <td><strong>{t.brandName}</strong><br /><span className="subtitle" style={{ fontSize: 12 }}>{t.tenantId}</span></td>
                    <td><code>{t.posProfile || "FULL_DINE_IN_TABLE"}</code></td>
                    <td>{t.jurisdictionPackId} ({t.countryCode})</td>
                    <td>
                      <span className={`pill ${t.licenseStatus === "REVOKED" ? "error" : "ok"}`}>
                        {t.licenseStatus || "ACTIVE"}
                      </span>
                    </td>
                    <td>
                      <div style={{ display: "flex", gap: 8, flexWrap: "wrap" }}>
                        <button
                          type="button"
                          className="btn btn-secondary"
                          onClick={() => {
                            if (editingModsFor === t.tenantId) {
                              setEditingModsFor(null);
                            } else {
                              setDraftModules((prev) => ({
                                ...prev,
                                [t.tenantId]: t.enabledModules ?? ["pos_core"]
                              }));
                              setEditingModsFor(t.tenantId);
                            }
                          }}
                        >
                          {editingModsFor === t.tenantId ? "Hide Features" : `Features (${(t.enabledModules ?? []).length})`}
                        </button>
                        <button
                          type="button"
                          className={`btn ${t.licenseStatus === "REVOKED" ? "btn-primary" : "btn-danger"}`}
                          onClick={() => void toggleTenantRevoke(t)}
                        >
                          {t.licenseStatus === "REVOKED" ? "Restore" : "Revoke"}
                        </button>
                      </div>
                    </td>
                  </tr>
                  {editingModsFor === t.tenantId && (
                    <tr key={`${t.tenantId}-mods`}>
                      <td colSpan={5} style={{ padding: 12, background: "rgba(128,128,128,0.08)" }}>
                        <div style={{ display: "flex", flexWrap: "wrap", gap: 8, marginBottom: 10 }}>
                          {CONTROLLABLE_MODULES.map((m) => {
                            const current = draftModules[t.tenantId] ?? t.enabledModules ?? ["pos_core"];
                            const checked = current.includes(m.id) || m.id === "pos_core";
                            return (
                              <label key={m.id} style={{ display: "inline-flex", alignItems: "center", gap: 6, fontSize: 12, padding: "4px 8px", borderRadius: 8, border: "1px solid rgba(128,128,128,0.3)" }}>
                                <input
                                  type="checkbox"
                                  disabled={m.id === "pos_core"}
                                  checked={checked}
                                  onChange={(e) => {
                                    const next = e.target.checked
                                      ? Array.from(new Set([...current, m.id]))
                                      : current.filter((x) => x !== m.id);
                                    setDraftModules((prev) => ({ ...prev, [t.tenantId]: next }));
                                  }}
                                />
                                {m.label}
                              </label>
                            );
                          })}
                        </div>
                        <button type="button" className="btn btn-primary" onClick={() => void saveTenantModules(t)}>
                          Save Feature Toggles &amp; Re-sign Bundle
                        </button>
                      </td>
                    </tr>
                  )}
                </Fragment>
              ))}
            </tbody>
          </table>
        </div>
      </div>
    </div>
  );
}
