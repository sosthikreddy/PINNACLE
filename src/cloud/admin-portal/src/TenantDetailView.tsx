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
import { ArrowLeft, Download, KeyRound, Plus, RotateCcw, ShieldOff, UserPlus } from "lucide-react";
import { errorMessage, type AdminFetch, type Notify } from "./api";
import { AdminLink } from "./router";
import { TenantFeatureEditor, TenantPresetEditor } from "./TenantEditors";
import { TenantActivity, type UsageIndex } from "./TenantUsage";
import type { BusinessProfilePresetDefinition, TenantMetadata } from "./types";
import { EmptyState, PageHeader, StatusBadge, formatDate } from "./ui";

interface Props {
  tenantId: string;
  tenants: TenantMetadata[];
  usage: UsageIndex | null;
  businessProfiles: BusinessProfilePresetDefinition[];
  adminFetch: AdminFetch;
  notify: Notify;
  onRefresh: () => Promise<void>;
}

export function TenantDetailView({
  tenantId,
  tenants,
  usage,
  businessProfiles,
  adminFetch,
  notify,
  onRefresh
}: Props) {
  const tenant = tenants.find((t) => t.tenantId === tenantId);
  const [busy, setBusy] = useState(false);
  const [revokeReason, setRevokeReason] = useState("Compliance / non-payment hold");
  const [outletCode, setOutletCode] = useState("");
  const [outletName, setOutletName] = useState("");
  const [ownerUser, setOwnerUser] = useState("");
  const [ownerPass, setOwnerPass] = useState("");
  const [ownerDisplay, setOwnerDisplay] = useState("");

  if (!tenant) {
    return (
      <div className="page">
        <PageHeader
          eyebrow="Tenant Registry"
          title="Tenant Not Found"
          actions={
            <AdminLink to="/tenants" className="btn btn-secondary">
              <ArrowLeft size={15} /> Back to Tenants
            </AdminLink>
          }
        />
        <EmptyState title={`No tenant matches ${tenantId}`}>
          Verify the tenant UUID or return to the registry list.
        </EmptyState>
      </div>
    );
  }

  const runAction = async (label: string, fn: () => Promise<void>) => {
    setBusy(true);
    try {
      await fn();
      notify("ok", label);
      await onRefresh();
    } catch (ex) {
      notify("danger", errorMessage(ex));
    } finally {
      setBusy(false);
    }
  };

  const handleRevoke = () =>
    void runAction(`License revoked for ${tenant.brandName}`, async () => {
      const res = await adminFetch(`/api/v1/admin/tenants/${tenant.tenantId}/revoke`, {
        method: "POST",
        body: { reason: revokeReason.trim() || "Operator revocation" }
      });
      if (!res.ok) throw new Error(`Revoke failed (${res.status})`);
    });

  const handleRestore = () =>
    void runAction(`License restored for ${tenant.brandName}`, async () => {
      const res = await adminFetch(`/api/v1/admin/tenants/${tenant.tenantId}/restore`, {
        method: "POST"
      });
      if (!res.ok) throw new Error(`Restore failed (${res.status})`);
    });

  const handleDownloadKit = () =>
    void runAction(`Exported Activation Kit for ${tenant.brandName}`, async () => {
      const res = await adminFetch(`/api/v1/admin/tenants/${tenant.tenantId}/activation-kit`);
      if (!res.ok) throw new Error(`Kit export failed (${res.status})`);
      const data = await res.json();
      const blob = new Blob([JSON.stringify(data, null, 2)], { type: "application/json" });
      const url = URL.createObjectURL(blob);
      const a = document.createElement("a");
      a.href = url;
      a.download = `activation-kit-${tenant.tenantId.slice(0, 8)}.json`;
      a.click();
      URL.revokeObjectURL(url);
    });

  const handleAddOutlet = (e: React.FormEvent) => {
    e.preventDefault();
    void runAction(`Added outlet ${outletCode.toUpperCase()}`, async () => {
      const res = await adminFetch(`/api/v1/admin/tenants/${tenant.tenantId}/outlets`, {
        method: "POST",
        body: {
          outletCode: outletCode.trim().toUpperCase(),
          outletName: outletName.trim(),
          posProfile: tenant.posProfile || "FullService"
        }
      });
      if (!res.ok) {
        const text = await res.text();
        throw new Error(text || `Add outlet failed (${res.status})`);
      }
      setOutletCode("");
      setOutletName("");
    });
  };

  const handleProvisionOwner = (e: React.FormEvent) => {
    e.preventDefault();
    void runAction(`Updated Owner account (${ownerUser})`, async () => {
      const res = await adminFetch(`/api/v1/admin/tenants/${tenant.tenantId}/owner-account`, {
        method: "POST",
        body: {
          username: ownerUser.trim(),
          password: ownerPass,
          displayName: ownerDisplay.trim() || ownerUser.trim()
        }
      });
      if (!res.ok) throw new Error(`Owner provision failed (${res.status})`);
      setOwnerPass("");
    });
  };

  return (
    <div className="page">
      <PageHeader
        eyebrow={`Tenants / ${tenant.tenantId}`}
        title={tenant.brandName}
        description={`${tenant.legalName} • Tax Pack: ${tenant.jurisdictionPackId} • POS Edition: ${tenant.posProfile}`}
        actions={
          <div style={{ display: "flex", gap: 8, flexWrap: "wrap" }}>
            <AdminLink to="/tenants" className="btn btn-secondary">
              <ArrowLeft size={15} /> All Tenants
            </AdminLink>
            <button type="button" className="btn btn-primary" disabled={busy} onClick={handleDownloadKit}>
              <Download size={15} /> Download Activation Kit
            </button>
          </div>
        }
      />

      <div className="ops-card">
        <div className="ops-card-head">
          <div>
            <h2 style={{ margin: 0, fontSize: 16 }}>Zero-Knowledge Isolation &amp; Kill-Switch Controls</h2>
            <div className="hint">
              Platform operators manage tenant entitlements and outlet setup without viewing bills, menus, or guest PII.
            </div>
          </div>
          <StatusBadge status={tenant.licenseStatus || "ACTIVE"} />
        </div>

        <div className="tenant-facts" style={{ marginBottom: 16 }}>
          <div>
            <span className="fact-k">Tenant ID</span>
            <code className="fact-v mono">{tenant.tenantId}</code>
          </div>
          <div>
            <span className="fact-k">Jurisdiction Pack</span>
            <span className="fact-v mono">{tenant.jurisdictionPackId}</span>
          </div>
          <div>
            <span className="fact-k">Outlets</span>
            <span className="fact-v">{tenant.outletCount}</span>
          </div>
          <div>
            <span className="fact-k">Provisioned</span>
            <span className="fact-v">{formatDate(tenant.createdAtUtc)}</span>
          </div>
        </div>

        <TenantActivity usage={usage} tenant={tenant} />

        <div style={{ display: "flex", gap: 10, flexWrap: "wrap", alignItems: "flex-end", marginTop: 16, paddingTop: 14, borderTop: "1px solid var(--line)" }}>
          <label className="field" style={{ flex: "1 1 260px", margin: 0 }}>
            <span>Revocation Reason</span>
            <input value={revokeReason} onChange={(e) => setRevokeReason(e.target.value)} />
          </label>
          <button type="button" className="btn btn-danger" disabled={busy} onClick={handleRevoke}>
            <ShieldOff size={15} /> Revoke License
          </button>
          <button type="button" className="btn btn-secondary" disabled={busy} onClick={handleRestore}>
            <RotateCcw size={15} /> Restore Access
          </button>
        </div>
      </div>

      <div className="ops-split-grid">
        <form className="ops-card" onSubmit={handleAddOutlet} style={{ display: "flex", flexDirection: "column", gap: 10 }}>
          <h3 style={{ margin: 0, fontSize: 15 }}>
            <Plus size={15} /> Add Branch Outlet
          </h3>
          <div className="hint">
            Provisioning branch outlet inherits <code className="mono">{tenant.posProfile || "FullService"}</code>.
          </div>
          <label className="field">
            <span>Outlet Code</span>
            <input className="mono" required placeholder="OUT-002" value={outletCode} onChange={(e) => setOutletCode(e.target.value)} />
          </label>
          <label className="field">
            <span>Outlet Name</span>
            <input required placeholder="Airport Terminal 2" value={outletName} onChange={(e) => setOutletName(e.target.value)} />
          </label>
          <button type="submit" className="btn btn-secondary" disabled={busy}>
            Provision Branch Outlet
          </button>
        </form>

        <form className="ops-card" onSubmit={handleProvisionOwner} style={{ display: "flex", flexDirection: "column", gap: 10 }}>
          <h3 style={{ margin: 0, fontSize: 15 }}>
            <UserPlus size={15} /> Create / Reset Owner Portal Account
          </h3>
          <label className="field">
            <span>Owner Username</span>
            <input required placeholder="owner_bistro" value={ownerUser} onChange={(e) => setOwnerUser(e.target.value)} />
          </label>
          <label className="field">
            <span>Display Name</span>
            <input placeholder="Owner Name" value={ownerDisplay} onChange={(e) => setOwnerDisplay(e.target.value)} />
          </label>
          <label className="field">
            <span>Temporary Password</span>
            <input type="password" required minLength={8} value={ownerPass} onChange={(e) => setOwnerPass(e.target.value)} />
          </label>
          <button type="submit" className="btn btn-secondary" disabled={busy}>
            <KeyRound size={15} /> Provision Owner Login
          </button>
        </form>
      </div>

      <div className="ops-card">
        <TenantPresetEditor
          tenant={tenant}
          businessProfiles={businessProfiles}
          adminFetch={adminFetch}
          notify={notify}
          onDone={onRefresh}
        />
      </div>

      <div className="ops-card">
        <TenantFeatureEditor
          tenant={tenant}
          adminFetch={adminFetch}
          notify={notify}
          onDone={onRefresh}
        />
      </div>
    </div>
  );
}
