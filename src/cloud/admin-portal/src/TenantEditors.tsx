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

import { useEffect, useState } from "react";
import { errorMessage, readJson, type AdminFetch, type Notify } from "./api";
import { humanize } from "./ui";
import type { BusinessProfilePresetDefinition, StoreProfileConfigSpec, TenantMetadata } from "./types";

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

const SELECTS: Array<{ key: keyof StoreProfileConfigSpec; label: string; options: string[] }> = [
  { key: "deploymentMode", label: "Deployment mode", options: ["STORE_HUB_LAN", "STANDALONE_MOBILE"] },
  { key: "billingFlow", label: "Billing flow", options: ["PAY_LATER", "PAY_FIRST", "HYBRID"] },
  { key: "kotTrigger", label: "KOT trigger", options: ["WAITER_CONFIRM", "AUTO_ON_PAID", "AUTO_ON_ORDER", "NONE"] },
  { key: "uiLayout", label: "UI layout", options: ["TABLE_FLOOR", "COUNTER_TOKEN", "EXPRESS_ONE_TAP", "DISPATCH_ONLY"] },
  { key: "receiptPolicy", label: "Receipt policy", options: ["ALWAYS_PRINT", "ON_DEMAND", "WHATSAPP_DIGITAL_ONLY"] }
];

const FLAGS: Array<[keyof StoreProfileConfigSpec, string]> = [
  ["tokenDisplayEnabled", "Token display"],
  ["weighingScaleEnabled", "Weighing scale"],
  ["barcodeScanEnabled", "Barcode scan"],
  ["preordersEnabled", "Pre-orders"],
  ["multiBrandEnabled", "Multi-brand kitchen"],
  ["openTabsEnabled", "Open bar tabs"],
  ["liquorMlInventoryEnabled", "Liquor ml stock"],
  ["vendorSplitEnabled", "Vendor split"],
  ["mealSubscriptionsEnabled", "Meal subscriptions"]
];

interface EditorProps {
  tenant: TenantMetadata;
  adminFetch: AdminFetch;
  notify: Notify;
  onDone: () => Promise<void>;
}

export function TenantPresetEditor({
  tenant,
  adminFetch,
  businessProfiles,
  notify,
  onDone
}: EditorProps & { businessProfiles: BusinessProfilePresetDefinition[] }) {
  const [draft, setDraft] = useState<StoreProfileConfigSpec | null>(null);
  const [loadFailed, setLoadFailed] = useState(false);
  const [applyRecMods, setApplyRecMods] = useState(true);
  const [reason, setReason] = useState("");
  const [saving, setSaving] = useState(false);

  useEffect(() => {
    let cancelled = false;
    void adminFetch(`/api/v1/admin/outlets/${tenant.primaryOutletId}/store-profile`)
      .then(async (resp) => {
        if (cancelled) return;
        if (resp.ok) {
          setDraft((await readJson<{ config: StoreProfileConfigSpec }>(resp)).config);
        } else if (businessProfiles[0]) {
          setDraft(businessProfiles[0].defaults);
        } else {
          setLoadFailed(true);
        }
      })
      .catch(() => !cancelled && setLoadFailed(true));
    return () => {
      cancelled = true;
    };
  }, [adminFetch, tenant.primaryOutletId, businessProfiles]);

  if (loadFailed) return <div className="panel"><p className="muted">Could not load the store profile for this outlet.</p></div>;
  if (!draft) return <div className="panel"><p className="muted" role="status">Loading store profile…</p></div>;

  const preset = businessProfiles.find((b) => b.id === draft.businessProfile);

  async function save() {
    if (!draft) return;
    const trimmed = reason.trim();
    if (!trimmed) {
      notify("danger", "An audit reason is required before saving store profile changes.");
      return;
    }
    setSaving(true);
    try {
      const resp = await adminFetch(`/api/v1/admin/outlets/${tenant.primaryOutletId}/store-profile`, {
        method: "PUT",
        body: {
          businessProfile: draft.businessProfile,
          applyPresetDefaults: false,
          applyRecommendedModules: applyRecMods,
          deploymentMode: draft.deploymentMode,
          billingFlow: draft.billingFlow,
          kotTrigger: draft.kotTrigger,
          uiLayout: draft.uiLayout,
          receiptPolicy: draft.receiptPolicy,
          tokenDisplayEnabled: draft.tokenDisplayEnabled,
          weighingScaleEnabled: draft.weighingScaleEnabled,
          barcodeScanEnabled: draft.barcodeScanEnabled,
          preordersEnabled: draft.preordersEnabled,
          multiBrandEnabled: draft.multiBrandEnabled,
          openTabsEnabled: draft.openTabsEnabled,
          liquorMlInventoryEnabled: draft.liquorMlInventoryEnabled,
          vendorSplitEnabled: draft.vendorSplitEnabled,
          mealSubscriptionsEnabled: draft.mealSubscriptionsEnabled,
          reason: trimmed
        }
      });
      const data = await readJson<{ config?: StoreProfileConfigSpec; message?: string; error?: string }>(resp);
      if (!resp.ok) throw new Error(data.message || data.error || "Failed updating store profile configuration.");
      notify("ok", `Saved ${humanize(data.config?.businessProfile ?? draft.businessProfile)} (v${data.config?.configVersion}) for ${tenant.brandName}.`);
      await onDone();
    } catch (ex) {
      notify("danger", errorMessage(ex));
    } finally {
      setSaving(false);
    }
  }

  const idBase = `preset-${tenant.tenantId}`;

  return (
    <div className="panel">
      <div className="field">
        <label htmlFor={`${idBase}-bp`}>Business preset</label>
        <select
          id={`${idBase}-bp`}
          value={draft.businessProfile}
          onChange={(e) => {
            const found = businessProfiles.find((p) => p.id === e.target.value);
            if (found) setDraft({ ...found.defaults, configVersion: draft.configVersion });
          }}
        >
          {businessProfiles.map((bp) => (
            <option key={bp.id} value={bp.id}>
              {bp.displayName}
            </option>
          ))}
        </select>
        {preset?.description && <p className="field-hint">{preset.description}</p>}
      </div>

      <div className="panel-grid">
        {SELECTS.map(({ key, label, options }) => (
          <div className="field" key={key}>
            <label htmlFor={`${idBase}-${key}`}>{label}</label>
            <select
              id={`${idBase}-${key}`}
              value={String(draft[key])}
              onChange={(e) => setDraft({ ...draft, [key]: e.target.value })}
            >
              {options.map((o) => (
                <option key={o} value={o}>
                  {humanize(o)}
                </option>
              ))}
            </select>
          </div>
        ))}
      </div>

      <fieldset className="check-grid">
        <legend>Capabilities</legend>
        {FLAGS.map(([k, label]) => (
          <label key={k} className="check">
            <input type="checkbox" checked={Boolean(draft[k])} onChange={(e) => setDraft({ ...draft, [k]: e.target.checked })} />
            {label}
          </label>
        ))}
      </fieldset>

      <label className="check check-plain">
        <input type="checkbox" checked={applyRecMods} onChange={(e) => setApplyRecMods(e.target.checked)} />
        Apply recommended preset modules and re-sign bundle
      </label>

      <div className="panel-foot">
        <div className="field panel-reason">
          <label htmlFor={`${idBase}-reason`}>Audit reason</label>
          <input id={`${idBase}-reason`} value={reason} onChange={(e) => setReason(e.target.value)} placeholder="Why is this changing?" />
        </div>
        <button type="button" className="btn btn-primary" onClick={() => void save()} disabled={saving || !reason.trim()}>
          {saving ? "Saving…" : `Save as v${draft.configVersion + 1}`}
        </button>
      </div>
    </div>
  );
}

export function TenantFeatureEditor({ tenant, adminFetch, notify, onDone }: EditorProps) {
  const [selected, setSelected] = useState<string[]>(() => Array.from(new Set(["pos_core", ...(tenant.enabledModules ?? [])])));
  const [saving, setSaving] = useState(false);

  async function save() {
    setSaving(true);
    try {
      const resp = await adminFetch(`/api/v1/admin/tenants/${tenant.tenantId}/modules`, {
        method: "PUT",
        body: { enabledModules: selected }
      });
      if (!resp.ok) throw new Error("Failed updating tenant feature toggles.");
      notify("ok", `Updated ${selected.length} feature toggles for ${tenant.brandName}.`);
      await onDone();
    } catch (ex) {
      notify("danger", errorMessage(ex));
    } finally {
      setSaving(false);
    }
  }

  return (
    <div className="panel">
      <fieldset className="check-grid">
        <legend>
          Enabled modules <span className="muted">({selected.length} of {CONTROLLABLE_MODULES.length})</span>
        </legend>
        {CONTROLLABLE_MODULES.map((m) => {
          const locked = m.id === "pos_core";
          return (
            <label key={m.id} className={`check ${locked ? "is-locked" : ""}`}>
              <input
                type="checkbox"
                disabled={locked}
                checked={locked || selected.includes(m.id)}
                onChange={(e) =>
                  setSelected((cur) => (e.target.checked ? Array.from(new Set([...cur, m.id])) : cur.filter((x) => x !== m.id)))
                }
              />
              {m.label}
            </label>
          );
        })}
      </fieldset>
      <div className="panel-foot panel-foot-end">
        <button type="button" className="btn btn-primary" onClick={() => void save()} disabled={saving}>
          {saving ? "Saving…" : "Save & re-sign bundle"}
        </button>
      </div>
    </div>
  );
}
