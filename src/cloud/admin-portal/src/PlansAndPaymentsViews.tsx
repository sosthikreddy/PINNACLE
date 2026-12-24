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
import { CalendarPlus, CreditCard, RefreshCw } from "lucide-react";
import { errorMessage, type AdminFetch, type Notify } from "./api";
import type { AdminPaymentOrderItem, PublicPlansSnapshot } from "./opsTypes";
import { AdminLink } from "./router";
import type { PlatformSettingsSpec, TenantMetadata } from "./types";
import { Badge, EmptyState, PageHeader, SearchField, StatusBadge, formatDate } from "./ui";

export function PlansTrialsView({
  adminFetch,
  tenants,
  settings,
  notify,
  onRefresh
}: {
  adminFetch: AdminFetch;
  tenants: TenantMetadata[];
  settings: PlatformSettingsSpec | null;
  notify: Notify;
  onRefresh: () => Promise<void>;
}) {
  const [plans, setPlans] = useState<PublicPlansSnapshot | null>(null);
  const [targetTenantId, setTargetTenantId] = useState(tenants[0]?.tenantId ?? "");
  const [extraDays, setExtraDays] = useState(7);
  const [reason, setReason] = useState("Extended pilot onboarding verification");
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    fetch("/api/v1/public/plans")
      .then((r) => (r.ok ? r.json() : null))
      .then((d) => setPlans(d))
      .catch(() => setPlans(null));
  }, []);

  useEffect(() => {
    if (!targetTenantId && tenants.length > 0) {
      setTargetTenantId(tenants[0].tenantId);
    }
  }, [tenants, targetTenantId]);

  const handleExtendTrial = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!targetTenantId) return;
    setBusy(true);
    try {
      const res = await adminFetch(`/api/v1/admin/tenants/${targetTenantId}/extend-trial`, {
        method: "POST",
        body: { additionalDays: Number(extraDays), reason: reason.trim() }
      });
      if (!res.ok) {
        const t = await res.text();
        throw new Error(t || `Trial extension failed (${res.status})`);
      }
      notify("ok", `Extended tenant trial window by ${extraDays} days.`);
      await onRefresh();
    } catch (ex) {
      notify("danger", errorMessage(ex));
    } finally {
      setBusy(false);
    }
  };

  return (
    <div className="page">
      <PageHeader
        eyebrow="Commercial Catalog"
        title="Plans, Editions &amp; Trial Governance"
        description="Inspect authoritative catalog pricing served to customers and safely extend active trial windows with audit logging."
        actions={
          <AdminLink to="/settings" className="btn btn-secondary">
            Default Trial Settings ({settings?.defaultTrialDays ?? 14}d)
          </AdminLink>
        }
      />

      {!plans ? (
        <div className="ops-card">Loading POS editions catalog...</div>
      ) : (
        <div className="ops-kpi-grid" style={{ marginBottom: 20 }}>
          {plans.posVariants.map((v) => (
            <div key={v.id} className="ops-kpi-card">
              <div className="ops-kpi-head">
                <span>{v.id}</span>
                <Badge tone="info">Edition</Badge>
              </div>
              <div style={{ fontWeight: 700, fontSize: 16 }}>{v.displayName}</div>
              <div className="mono" style={{ fontSize: 15, fontWeight: 700 }}>
                INR {v.monthlyPriceInr.toLocaleString("en-IN")} / ${v.monthlyPriceUsd}
              </div>
              <div className="hint">{v.description}</div>
            </div>
          ))}
        </div>
      )}

      <div className="ops-split-grid">
        <form className="ops-card" onSubmit={handleExtendTrial} style={{ display: "flex", flexDirection: "column", gap: 12 }}>
          <h2 style={{ margin: 0, fontSize: 16 }}>
            <CalendarPlus size={16} /> Extend Tenant Trial Window
          </h2>
          <div className="hint">
            Synchronizes `expires_at_utc` across `license_requests` and re-signs Ed25519 entitlement bundles consistently.
          </div>
          <label className="field">
            <span>Tenant Organization</span>
            <select value={targetTenantId} onChange={(e) => setTargetTenantId(e.target.value)}>
              {tenants.map((t) => (
                <option key={t.tenantId} value={t.tenantId}>
                  {t.brandName} ({t.licenseStatus})
                </option>
              ))}
            </select>
          </label>
          <div className="field-row">
            <label className="field">
              <span>Additional Days</span>
              <input type="number" min={1} max={90} value={extraDays} onChange={(e) => setExtraDays(Number(e.target.value) || 7)} />
            </label>
            <label className="field">
              <span>Audit Reason</span>
              <input required value={reason} onChange={(e) => setReason(e.target.value)} />
            </label>
          </div>
          <div>
            <button type="submit" className="btn btn-primary" disabled={busy || !targetTenantId}>
              {busy ? "Applying Extension..." : "Apply Audited Trial Extension"}
            </button>
          </div>
        </form>

        <section className="ops-card">
          <h2 style={{ margin: "0 0 12px", fontSize: 16 }}>Catalog Add-On Modules ({plans?.addOnModules.length ?? 0})</h2>
          <div style={{ display: "flex", flexDirection: "column", gap: 8 }}>
            {(plans?.addOnModules ?? []).map((m) => (
              <div key={m.id} style={{ display: "flex", justifyContent: "space-between", alignItems: "center", padding: "8px 10px", borderRadius: 8, background: "var(--surface-2, #f1f5f9)" }}>
                <span><strong>{m.label}</strong></span>
                <span className="mono" style={{ fontSize: 12 }}>{m.id} {m.required ? "(Required)" : ""}</span>
              </div>
            ))}
          </div>
        </section>
      </div>
    </div>
  );
}

export function PaymentsOpsView({
  adminFetch,
  notify
}: {
  adminFetch: AdminFetch;
  notify: Notify;
}) {
  const [orders, setOrders] = useState<AdminPaymentOrderItem[]>([]);
  const [loading, setLoading] = useState(true);
  const [query, setQuery] = useState("");
  const [statusFilter, setStatusFilter] = useState("ALL");

  const load = async () => {
    setLoading(true);
    try {
      const res = await adminFetch("/api/v1/admin/payments");
      if (!res.ok) throw new Error(`Payments ledger returned ${res.status}`);
      const data = await res.json();
      setOrders(Array.isArray(data) ? data : data.items || []);
    } catch (ex) {
      notify("danger", errorMessage(ex));
    } finally {
      setLoading(false);
    }
  };

  useEffect(() => {
    void load();
  }, []);

  const filtered = orders.filter((o) => {
    if (statusFilter !== "ALL" && o.status !== statusFilter) return false;
    if (!query.trim()) return true;
    const q = query.toLowerCase();
    return (
      o.brandName.toLowerCase().includes(q) ||
      o.gatewayOrderRef.toLowerCase().includes(q) ||
      o.gateway.toLowerCase().includes(q)
    );
  });

  return (
    <div className="page">
      <PageHeader
        eyebrow="Financial Operations"
        title="Payment Orders &amp; Webhook Settlements"
        description="Server-computed commercial orders and cryptographically verified payment gateway webhook logs. Client-forged PAID claims are rejected."
        actions={
          <button type="button" className="btn btn-secondary" onClick={() => void load()}>
            <RefreshCw size={15} /> Refresh Ledger
          </button>
        }
      />

      <div className="toolbar" style={{ marginBottom: 16 }}>
        <div style={{ display: "flex", gap: 6, flexWrap: "wrap" }}>
          {["ALL", "CREATED", "PAID", "FAILED"].map((s) => (
            <button
              key={s}
              type="button"
              className={`btn btn-sm ${statusFilter === s ? "btn-primary" : "btn-secondary"}`}
              onClick={() => setStatusFilter(s)}
            >
              {s}
            </button>
          ))}
        </div>
        <SearchField
          label="Search Payments"
          value={query}
          onChange={setQuery}
          placeholder="Search brand, gateway ref..."
        />
      </div>

      {loading ? (
        <div className="ops-card">Loading payment orders ledger...</div>
      ) : filtered.length === 0 ? (
        <EmptyState title="No payment orders match the filter">
          Verified gateway transactions appear here once tenants initiate commercial checkout.
        </EmptyState>
      ) : (
        <div className="ops-card">
          <div className="ops-table-wrap">
            <table className="ops-table">
              <thead>
                <tr>
                  <th>Brand</th>
                  <th>Gateway Order Ref</th>
                  <th>Gateway / Cycle</th>
                  <th>Amount</th>
                  <th>Status</th>
                  <th>Verified UTC</th>
                </tr>
              </thead>
              <tbody>
                {filtered.map((o) => (
                  <tr key={o.orderId}>
                    <td>
                      <strong>{o.brandName}</strong>
                      <div className="hint mono">{o.tenantId.slice(0, 8)}</div>
                    </td>
                    <td className="mono">{o.gatewayOrderRef}</td>
                    <td>
                      <CreditCard size={13} style={{ verticalAlign: "middle", marginRight: 6 }} />
                      {o.gateway} • {o.billingCycle}
                    </td>
                    <td className="mono">
                      {o.currencyCode} {(o.amountMinor / 100).toFixed(2)}
                    </td>
                    <td>
                      <StatusBadge status={o.status} />
                    </td>
                    <td style={{ fontSize: 12 }}>{formatDate(o.webhookVerifiedAtUtc || o.createdAtUtc)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </div>
      )}
    </div>
  );
}
