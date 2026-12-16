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
import type {
  BusinessProfilePresetDefinition,
  SoftwareReleaseCatalogItem,
  StoreProfileConfigSpec,
  TenantMetadata
} from "./types";

interface Props {
  adminToken: string;
  releases: SoftwareReleaseCatalogItem[];
  tenants: TenantMetadata[];
  businessProfiles: BusinessProfilePresetDefinition[];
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

export function ReleasesAndTenantsView({ adminToken, releases, tenants, businessProfiles, onRefresh }: Props) {
  const [editing, setEditing] = useState<Record<string, SoftwareReleaseCatalogItem>>({});
  const [editingModsFor, setEditingModsFor] = useState<string | null>(null);
  const [draftModules, setDraftModules] = useState<Record<string, string[]>>({});
  const [editingPresetFor, setEditingPresetFor] = useState<string | null>(null);
  const [draftPreset, setDraftPreset] = useState<StoreProfileConfigSpec | null>(null);
  const [applyRecMods, setApplyRecMods] = useState(true);
  const [presetReason, setPresetReason] = useState("Initial vertical profile assignment");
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

  async function openPresetEditor(t: TenantMetadata) {
    setErr("");
    setMsg("");
    if (editingPresetFor === t.tenantId) {
      setEditingPresetFor(null);
      return;
    }
    const resp = await fetch(`/api/v1/admin/outlets/${t.primaryOutletId}/store-profile`, { headers });
    if (resp.ok) {
      const data = (await resp.json()) as { config: StoreProfileConfigSpec };
      setDraftPreset(data.config);
      setEditingPresetFor(t.tenantId);
    } else {
      const def = businessProfiles[0]?.defaults;
      if (def) setDraftPreset(def);
      setEditingPresetFor(t.tenantId);
    }
  }

  function applyPresetChoice(profileId: string) {
    const found = businessProfiles.find((p) => p.id === profileId);
    if (found && draftPreset) {
      setDraftPreset({ ...found.defaults, configVersion: draftPreset.configVersion });
    }
  }

  async function saveStoreProfilePreset(t: TenantMetadata) {
    if (!draftPreset) return;
    setErr("");
    setMsg("");
    const reason = presetReason.trim();
    if (!reason) {
      setErr("Audit reason is required before saving store profile changes.");
      return;
    }
    const resp = await fetch(`/api/v1/admin/outlets/${t.primaryOutletId}/store-profile`, {
      method: "PUT",
      headers,
      body: JSON.stringify({
        businessProfile: draftPreset.businessProfile,
        applyPresetDefaults: false,
        applyRecommendedModules: applyRecMods,
        deploymentMode: draftPreset.deploymentMode,
        billingFlow: draftPreset.billingFlow,
        kotTrigger: draftPreset.kotTrigger,
        uiLayout: draftPreset.uiLayout,
        receiptPolicy: draftPreset.receiptPolicy,
        tokenDisplayEnabled: draftPreset.tokenDisplayEnabled,
        weighingScaleEnabled: draftPreset.weighingScaleEnabled,
        barcodeScanEnabled: draftPreset.barcodeScanEnabled,
        preordersEnabled: draftPreset.preordersEnabled,
        multiBrandEnabled: draftPreset.multiBrandEnabled,
        openTabsEnabled: draftPreset.openTabsEnabled,
        liquorMlInventoryEnabled: draftPreset.liquorMlInventoryEnabled,
        vendorSplitEnabled: draftPreset.vendorSplitEnabled,
        mealSubscriptionsEnabled: draftPreset.mealSubscriptionsEnabled,
        reason
      })
    });
    const data = (await resp.json()) as { config?: StoreProfileConfigSpec; message?: string; error?: string };
    if (!resp.ok) {
      setErr(data.message || data.error || "Failed updating store profile configuration.");
      return;
    }
    setMsg(`Saved ${data.config?.businessProfile} (v${data.config?.configVersion}) for ${t.brandName}.`);
    setEditingPresetFor(null);
    await onRefresh();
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
                <th>Vertical / Config</th>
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
                    <td>
                      <code>{t.businessProfile || "FULL_DINING"}</code>{" "}
                      <span className="pill ok" style={{ fontSize: 11 }}>v{t.configVersion || 1}</span>
                      <div className="subtitle" style={{ fontSize: 11 }}>{t.posProfile || "FULL_DINE_IN_TABLE"}</div>
                    </td>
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
                          onClick={() => void openPresetEditor(t)}
                        >
                          {editingPresetFor === t.tenantId ? "Hide Preset" : "Vertical Preset"}
                        </button>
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
                  {editingPresetFor === t.tenantId && draftPreset && (
                    <tr key={`${t.tenantId}-preset`}>
                      <td colSpan={5} style={{ padding: 14, background: "rgba(99, 102, 241, 0.08)" }}>
                        <div style={{ display: "grid", gap: 10 }}>
                          <div style={{ display: "flex", gap: 10, flexWrap: "wrap", alignItems: "center" }}>
                            <label style={{ fontSize: 12, fontWeight: 700 }}>
                              Business Preset (11 Verticals):
                              <select
                                style={{ marginLeft: 8 }}
                                value={draftPreset.businessProfile}
                                onChange={(e) => applyPresetChoice(e.target.value)}
                              >
                                {businessProfiles.map((bp) => (
                                  <option key={bp.id} value={bp.id}>
                                    {bp.id} — {bp.displayName}
                                  </option>
                                ))}
                              </select>
                            </label>
                            <span className="subtitle" style={{ fontSize: 12 }}>
                              {businessProfiles.find((b) => b.id === draftPreset.businessProfile)?.description}
                            </span>
                          </div>

                          <div style={{ display: "grid", gridTemplateColumns: "repeat(auto-fit, minmax(175px, 1fr))", gap: 8 }}>
                            <label style={{ fontSize: 12 }}>
                              Deployment Mode
                              <select value={draftPreset.deploymentMode} onChange={(e) => setDraftPreset({ ...draftPreset, deploymentMode: e.target.value })}>
                                <option value="STORE_HUB_LAN">STORE_HUB_LAN</option>
                                <option value="STANDALONE_MOBILE">STANDALONE_MOBILE</option>
                              </select>
                            </label>
                            <label style={{ fontSize: 12 }}>
                              Billing Flow
                              <select value={draftPreset.billingFlow} onChange={(e) => setDraftPreset({ ...draftPreset, billingFlow: e.target.value })}>
                                <option value="PAY_LATER">PAY_LATER</option>
                                <option value="PAY_FIRST">PAY_FIRST</option>
                                <option value="HYBRID">HYBRID</option>
                              </select>
                            </label>
                            <label style={{ fontSize: 12 }}>
                              KOT Trigger
                              <select value={draftPreset.kotTrigger} onChange={(e) => setDraftPreset({ ...draftPreset, kotTrigger: e.target.value })}>
                                <option value="WAITER_CONFIRM">WAITER_CONFIRM</option>
                                <option value="AUTO_ON_PAID">AUTO_ON_PAID</option>
                                <option value="AUTO_ON_ORDER">AUTO_ON_ORDER</option>
                                <option value="NONE">NONE</option>
                              </select>
                            </label>
                            <label style={{ fontSize: 12 }}>
                              UI Layout
                              <select value={draftPreset.uiLayout} onChange={(e) => setDraftPreset({ ...draftPreset, uiLayout: e.target.value })}>
                                <option value="TABLE_FLOOR">TABLE_FLOOR</option>
                                <option value="COUNTER_TOKEN">COUNTER_TOKEN</option>
                                <option value="EXPRESS_ONE_TAP">EXPRESS_ONE_TAP</option>
                                <option value="DISPATCH_ONLY">DISPATCH_ONLY</option>
                              </select>
                            </label>
                            <label style={{ fontSize: 12 }}>
                              Receipt Policy
                              <select value={draftPreset.receiptPolicy} onChange={(e) => setDraftPreset({ ...draftPreset, receiptPolicy: e.target.value })}>
                                <option value="ALWAYS_PRINT">ALWAYS_PRINT</option>
                                <option value="ON_DEMAND">ON_DEMAND</option>
                                <option value="WHATSAPP_DIGITAL_ONLY">WHATSAPP_DIGITAL_ONLY</option>
                              </select>
                            </label>
                          </div>

                          <div style={{ display: "flex", flexWrap: "wrap", gap: 10 }}>
                            {(
                              [
                                ["tokenDisplayEnabled", "Token Display"],
                                ["weighingScaleEnabled", "Weighing Scale"],
                                ["barcodeScanEnabled", "Barcode Scan"],
                                ["preordersEnabled", "Pre-Orders"],
                                ["multiBrandEnabled", "Multi-Brand Kitchen"],
                                ["openTabsEnabled", "Open Bar Tabs"],
                                ["liquorMlInventoryEnabled", "Liquor ml Stock"],
                                ["vendorSplitEnabled", "Vendor Split"],
                                ["mealSubscriptionsEnabled", "Meal Subscriptions"]
                              ] as Array<[keyof StoreProfileConfigSpec, string]>
                            ).map(([k, label]) => (
                              <label key={k} style={{ display: "inline-flex", alignItems: "center", gap: 6, fontSize: 12, padding: "4px 8px", borderRadius: 8, border: "1px solid rgba(128,128,128,0.3)" }}>
                                <input
                                  type="checkbox"
                                  checked={Boolean(draftPreset[k])}
                                  onChange={(e) => setDraftPreset({ ...draftPreset, [k]: e.target.checked })}
                                />
                                {label}
                              </label>
                            ))}
                          </div>

                          <div style={{ display: "flex", gap: 10, flexWrap: "wrap", alignItems: "center" }}>
                            <label style={{ display: "inline-flex", alignItems: "center", gap: 6, fontSize: 12 }}>
                              <input type="checkbox" checked={applyRecMods} onChange={(e) => setApplyRecMods(e.target.checked)} />
                              Apply Recommended Preset Modules &amp; Re-sign Bundle
                            </label>
                            <input
                              style={{ flex: 1, minWidth: 220 }}
                              value={presetReason}
                              onChange={(e) => setPresetReason(e.target.value)}
                              placeholder="Mandatory audit reason"
                            />
                            <button type="button" className="btn btn-primary" onClick={() => void saveStoreProfilePreset(t)}>
                              Save Vertical Config (v{draftPreset.configVersion + 1})
                            </button>
                          </div>
                        </div>
                      </td>
                    </tr>
                  )}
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
