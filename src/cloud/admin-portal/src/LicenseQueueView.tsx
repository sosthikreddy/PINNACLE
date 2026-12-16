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
import type { AdminLicenseRequestItem, PlatformSettingsSpec, PosProfileDefinition } from "./types";

interface Props {
  adminToken: string;
  settings: PlatformSettingsSpec;
  requests: AdminLicenseRequestItem[];
  posProfiles: PosProfileDefinition[];
  onRefresh: () => Promise<void>;
}

export function LicenseQueueView({ adminToken, settings, requests, posProfiles, onRefresh }: Props) {
  const [filterStatus, setFilterStatus] = useState<string>("ALL");
  const [localSettings, setLocalSettings] = useState<PlatformSettingsSpec>(settings);
  const [rejectDraft, setRejectDraft] = useState<Record<string, string>>({});
  const [overridePos, setOverridePos] = useState<Record<string, string>>({});
  const [msg, setMsg] = useState("");
  const [err, setErr] = useState("");

  const headers = {
    "Content-Type": "application/json",
    Authorization: `Bearer ${adminToken}`
  };

  async function saveApprovalSettings(next: PlatformSettingsSpec) {
    setErr("");
    setMsg("");
    try {
      const resp = await fetch("/api/v1/admin/settings", {
        method: "PUT",
        headers,
        body: JSON.stringify(next)
      });
      if (!resp.ok) throw new Error("Failed updating approval settings.");
      setLocalSettings(next);
      setMsg(`Approval Mode updated to ${next.approvalMode}.`);
      await onRefresh();
    } catch (ex) {
      setErr(ex instanceof Error ? ex.message : String(ex));
    }
  }

  async function handleAction(requestId: string, action: "approve" | "reject" | "suspend" | "restore") {
    setErr("");
    setMsg("");
    try {
      let body: unknown = {};
      if (action === "approve") {
        body = { overridePosProfile: overridePos[requestId] || null, reviewNotes: "Approved via Isolated Ops Console" };
      } else if (action === "reject") {
        const reason = (rejectDraft[requestId] || "").trim();
        if (!reason) throw new Error("Enter a rejection reason before rejecting.");
        body = { reason };
      } else if (action === "suspend") {
        body = { reason: "Suspended by Platform SUPER_ADMIN" };
      }

      const resp = await fetch(`/api/v1/admin/license-requests/${requestId}/${action}`, {
        method: "POST",
        headers,
        body: JSON.stringify(body)
      });
      const json = (await resp.json()) as { status?: string; licenseKey?: string; error?: string };
      if (!resp.ok) throw new Error(json.error || `Action '${action}' failed.`);
      setMsg(
        action === "approve"
          ? `Approved! License Key generated: ${json.licenseKey}`
          : `Request updated to status ${json.status}.`
      );
      await onRefresh();
    } catch (ex) {
      setErr(ex instanceof Error ? ex.message : String(ex));
    }
  }

  const visibleRequests = requests.filter((r) => filterStatus === "ALL" || r.status === filterStatus);
  const pendingCount = requests.filter((r) => r.status === "PENDING_APPROVAL").length;
  const activeCount = requests.filter((r) => r.status === "ACTIVE").length;

  return (
    <div style={{ display: "grid", gap: 18 }}>
      {msg && <div className="alert ok">{msg}</div>}
      {err && <div className="alert error">{err}</div>}

      <div className="glass-card glass-card-strong">
        <div className="split-header">
          <div>
            <span className="eyebrow">Stage 5 — Approval Engine Control</span>
            <h2 className="section-title">Manual vs Automated Approval &amp; Security Policy</h2>
          </div>
          <div className="nav-pills">
            <button
              type="button"
              className={`nav-pill ${localSettings.approvalMode === "MANUAL" ? "active" : ""}`}
              onClick={() => void saveApprovalSettings({ ...localSettings, approvalMode: "MANUAL" })}
            >
              Manual Verification Mode
            </button>
            <button
              type="button"
              className={`nav-pill ${localSettings.approvalMode === "AUTO" ? "active" : ""}`}
              onClick={() => void saveApprovalSettings({ ...localSettings, approvalMode: "AUTO" })}
            >
              Automated Approval Mode
            </button>
          </div>
        </div>

        <div className="grid-3" style={{ marginTop: 14 }}>
          <label className="glass-card" style={{ padding: 12, display: "flex", alignItems: "center", gap: 10, cursor: "pointer" }}>
            <input
              type="checkbox"
              checked={localSettings.autoApprovePaid}
              onChange={(e) => void saveApprovalSettings({ ...localSettings, autoApprovePaid: e.target.checked })}
            />
            <span style={{ fontSize: 13 }}>Auto-approve Verified Paid Requests (in AUTO mode)</span>
          </label>
          <label className="glass-card" style={{ padding: 12, display: "flex", alignItems: "center", gap: 10, cursor: "pointer" }}>
            <input
              type="checkbox"
              checked={localSettings.autoApproveTrial}
              onChange={(e) => void saveApprovalSettings({ ...localSettings, autoApproveTrial: e.target.checked })}
            />
            <span style={{ fontSize: 13 }}>Auto-approve Free Trials (in AUTO mode)</span>
          </label>
          <div className="glass-card" style={{ padding: 12, display: "flex", alignItems: "center", gap: 10 }}>
            <span style={{ fontSize: 13 }}>Trial Days:</span>
            <input
              type="number"
              min={1}
              max={90}
              value={localSettings.defaultTrialDays}
              onChange={(e) => setLocalSettings((p) => ({ ...p, defaultTrialDays: Number(e.target.value) || 14 }))}
              style={{ width: 70 }}
            />
            <button type="button" className="btn btn-secondary" onClick={() => void saveApprovalSettings(localSettings)}>
              Save
            </button>
          </div>
        </div>
      </div>

      <div className="glass-card">
        <div className="split-header" style={{ marginBottom: 12 }}>
          <div>
            <span className="eyebrow">Incoming Client Onboarding Pipeline</span>
            <h2 className="section-title">License Requests ({pendingCount} awaiting review • {activeCount} active)</h2>
          </div>
          <div className="nav-pills">
            {["ALL", "PENDING_APPROVAL", "APPROVED_AWAITING_ACTIVATION", "ACTIVE", "REJECTED", "SUSPENDED"].map((st) => (
              <button
                key={st}
                type="button"
                className={`nav-pill ${filterStatus === st ? "active" : ""}`}
                onClick={() => setFilterStatus(st)}
              >
                {st.replaceAll("_", " ")}
              </button>
            ))}
          </div>
        </div>

        {visibleRequests.length === 0 ? (
          <p className="subtitle">No license requests in this filter.</p>
        ) : (
          <div style={{ display: "grid", gap: 14 }}>
            {visibleRequests.map((req) => (
              <div key={req.requestId} className="glass-card" style={{ padding: 16 }}>
                <div className="split-header">
                  <div>
                    <div className="badge-row" style={{ marginBottom: 6 }}>
                      <span className={`pill ${req.status === "ACTIVE" ? "ok" : req.status === "PENDING_APPROVAL" ? "warn" : req.status === "REJECTED" || req.status === "SUSPENDED" ? "error" : "accent"}`}>
                        {req.status}
                      </span>
                      <span className="pill muted">{req.planType}</span>
                      <span className="pill muted">{req.paymentStatus} {req.paymentGateway ? `(${req.paymentGateway})` : ""}</span>
                      {req.refundStatus !== "NONE" && <span className="pill warn">{req.refundStatus}</span>}
                    </div>
                    <h3 style={{ margin: 0 }}>{req.brandName} — {req.outletName}</h3>
                    <div className="subtitle" style={{ fontSize: 13 }}>
                      Owner: <strong>{req.ownerFullName}</strong> ({req.ownerEmail} • {req.ownerPhone})
                    </div>
                  </div>
                  <div style={{ textAlign: "right" }}>
                    <div><strong>POS: {req.posProfile}</strong></div>
                    {req.licenseKey && (
                      <div style={{ fontFamily: "ui-monospace, monospace", fontSize: 13, fontWeight: 700, marginTop: 4 }}>
                        {req.licenseKey}
                      </div>
                    )}
                    {req.boundDeviceName && (
                      <div className="subtitle" style={{ fontSize: 12 }}>PC Bound: {req.boundDeviceName}</div>
                    )}
                  </div>
                </div>

                <div style={{ display: "flex", flexWrap: "wrap", gap: 6, margin: "10px 0" }}>
                  {req.requestedModules.map((m) => (
                    <span key={m} className="pill muted" style={{ fontSize: 11 }}>{m}</span>
                  ))}
                </div>

                {req.requirementsNotes && (
                  <p className="subtitle" style={{ fontSize: 12.5, margin: "4px 0 10px" }}>Notes: {req.requirementsNotes}</p>
                )}
                {req.rejectionReason && (
                  <p style={{ color: "var(--danger)", fontSize: 12.5, margin: "4px 0 10px" }}>Rejection/Suspend Reason: {req.rejectionReason}</p>
                )}

                {req.status === "PENDING_APPROVAL" && (
                  <div style={{ display: "flex", flexWrap: "wrap", gap: 10, alignItems: "center", marginTop: 8 }}>
                    <select
                      value={overridePos[req.requestId] ?? req.posProfile}
                      onChange={(e) => setOverridePos((p) => ({ ...p, [req.requestId]: e.target.value }))}
                      style={{ maxWidth: 240 }}
                    >
                      {posProfiles.map((p) => (
                        <option key={p.id} value={p.id}>{p.displayName}</option>
                      ))}
                    </select>
                    <button type="button" className="btn btn-primary" onClick={() => void handleAction(req.requestId, "approve")}>
                      Approve &amp; Issue License Key
                    </button>
                    <input
                      placeholder="Rejection reason..."
                      value={rejectDraft[req.requestId] ?? ""}
                      onChange={(e) => setRejectDraft((p) => ({ ...p, [req.requestId]: e.target.value }))}
                      style={{ maxWidth: 220 }}
                    />
                    <button type="button" className="btn btn-danger" onClick={() => void handleAction(req.requestId, "reject")}>
                      Reject
                    </button>
                  </div>
                )}

                {(req.status === "APPROVED_AWAITING_ACTIVATION" || req.status === "ACTIVE") && (
                  <div className="btn-row" style={{ marginTop: 8 }}>
                    <button type="button" className="btn btn-danger" onClick={() => void handleAction(req.requestId, "suspend")}>
                      Suspend / Revoke License (Kill-Switch)
                    </button>
                  </div>
                )}

                {req.status === "SUSPENDED" && (
                  <div className="btn-row" style={{ marginTop: 8 }}>
                    <button type="button" className="btn btn-primary" onClick={() => void handleAction(req.requestId, "restore")}>
                      Restore License Access
                    </button>
                  </div>
                )}
              </div>
            ))}
          </div>
        )}
      </div>
    </div>
  );
}
