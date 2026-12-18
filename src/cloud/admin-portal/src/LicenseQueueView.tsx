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
import { LicenseRequestCard, type RequestAction } from "./LicenseRequestCard";
import { errorMessage, readJson, type AdminFetch, type Notify } from "./api";
import { EmptyState, PageHeader, SearchField } from "./ui";
import type { AdminLicenseRequestItem, PosProfileDefinition } from "./types";

interface Props {
  adminFetch: AdminFetch;
  requests: AdminLicenseRequestItem[];
  posProfiles: PosProfileDefinition[];
  approvalMode: "MANUAL" | "AUTO";
  onOpenPolicy: () => void;
  notify: Notify;
  onRefresh: () => Promise<void>;
}

const FILTERS: Array<{ id: string; label: string }> = [
  { id: "PENDING_APPROVAL", label: "Pending" },
  { id: "APPROVED_AWAITING_ACTIVATION", label: "Awaiting activation" },
  { id: "ACTIVE", label: "Active" },
  { id: "SUSPENDED", label: "Suspended" },
  { id: "REJECTED", label: "Rejected" },
  { id: "ALL", label: "All" }
];

export function LicenseQueueView({ adminFetch, requests, posProfiles, approvalMode, onOpenPolicy, notify, onRefresh }: Props) {
  const [filterStatus, setFilterStatus] = useState("PENDING_APPROVAL");
  const [query, setQuery] = useState("");
  const [busyId, setBusyId] = useState<string | null>(null);

  const counts = useMemo(() => {
    const c: Record<string, number> = { ALL: requests.length };
    for (const r of requests) c[r.status] = (c[r.status] ?? 0) + 1;
    return c;
  }, [requests]);

  const visible = useMemo(() => {
    const q = query.trim().toLowerCase();
    return requests
      .filter((r) => filterStatus === "ALL" || r.status === filterStatus)
      .filter(
        (r) =>
          !q ||
          [r.brandName, r.outletName, r.ownerFullName, r.ownerEmail, r.requestId, r.licenseKey ?? ""].some((v) =>
            v.toLowerCase().includes(q)
          )
      )
      .sort((a, b) => b.createdAtUtc.localeCompare(a.createdAtUtc));
  }, [requests, filterStatus, query]);

  async function handleAction(requestId: string, action: RequestAction, payload: { posProfile?: string; reason?: string }) {
    setBusyId(requestId);
    try {
      let body: unknown = {};
      if (action === "approve") {
        body = { overridePosProfile: payload.posProfile || null, reviewNotes: "Approved via Isolated Ops Console" };
      } else if (action === "reject") {
        const reason = (payload.reason ?? "").trim();
        if (!reason) throw new Error("Enter a rejection reason before rejecting.");
        body = { reason };
      } else if (action === "suspend") {
        body = { reason: payload.reason?.trim() || "Suspended by Platform SUPER_ADMIN" };
      }

      const resp = await adminFetch(`/api/v1/admin/license-requests/${requestId}/${action}`, { method: "POST", body });
      const json = await readJson<{ status?: string; licenseKey?: string; error?: string }>(resp);
      if (!resp.ok) throw new Error(json.error || `Action '${action}' failed.`);
      notify(
        "ok",
        action === "approve"
          ? `Approved. License key issued: ${json.licenseKey ?? "—"}`
          : `Request moved to ${(json.status ?? action).replaceAll("_", " ").toLowerCase()}.`
      );
      await onRefresh();
    } catch (ex) {
      notify("danger", errorMessage(ex));
    } finally {
      setBusyId(null);
    }
  }

  return (
    <div className="view">
      <PageHeader
        eyebrow="Onboarding pipeline"
        title="License approvals"
        description={
          <>
            {approvalMode === "AUTO"
              ? "Automated approval is on — eligible requests are approved without review."
              : "Manual review is on — every request waits for an operator decision."}{" "}
            <button type="button" className="link-btn" onClick={onOpenPolicy}>
              Change policy
            </button>
          </>
        }
      />

      <div className="toolbar">
        <div className="segmented" role="tablist" aria-label="Filter by status">
          {FILTERS.map((f) => (
            <button
              key={f.id}
              type="button"
              role="tab"
              aria-selected={filterStatus === f.id}
              className={`seg ${filterStatus === f.id ? "is-active" : ""}`}
              onClick={() => setFilterStatus(f.id)}
            >
              {f.label}
              <span className="seg-count">{counts[f.id] ?? 0}</span>
            </button>
          ))}
        </div>
        <SearchField value={query} onChange={setQuery} label="Search requests" placeholder="Search brand, owner, key…" />
      </div>

      {visible.length === 0 ? (
        <EmptyState title={query ? "No matching requests" : "Nothing here"}>
          {query
            ? "Try a different brand, owner email, or license key."
            : filterStatus === "PENDING_APPROVAL"
              ? "The review queue is clear. New onboarding requests will appear here."
              : "No license requests in this status."}
        </EmptyState>
      ) : (
        <ul className="req-list">
          {visible.map((req) => (
            <li key={req.requestId}>
              <LicenseRequestCard
                request={req}
                posProfiles={posProfiles}
                busy={busyId === req.requestId}
                onAction={(action, payload) => void handleAction(req.requestId, action, payload)}
              />
            </li>
          ))}
        </ul>
      )}
    </div>
  );
}
