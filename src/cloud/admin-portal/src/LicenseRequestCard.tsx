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
import { Mail, Monitor, Phone } from "lucide-react";
import { Badge, CopyButton, StatusBadge, formatDate, formatInr, humanize } from "./ui";
import type { AdminLicenseRequestItem, PosProfileDefinition } from "./types";

export type RequestAction = "approve" | "reject" | "suspend" | "restore";

interface Props {
  request: AdminLicenseRequestItem;
  posProfiles: PosProfileDefinition[];
  busy: boolean;
  onAction: (action: RequestAction, payload: { posProfile?: string; reason?: string }) => void;
}

const MODULE_PREVIEW = 6;

export function LicenseRequestCard({ request: req, posProfiles, busy, onAction }: Props) {
  const [posProfile, setPosProfile] = useState(req.posProfile);
  const [mode, setMode] = useState<"idle" | "rejecting" | "suspending">("idle");
  const [reason, setReason] = useState("");
  const [showAllModules, setShowAllModules] = useState(false);

  const modules = showAllModules ? req.requestedModules : req.requestedModules.slice(0, MODULE_PREVIEW);
  const hiddenModules = req.requestedModules.length - MODULE_PREVIEW;
  const terminals = Object.entries(req.terminalCounts ?? {}).filter(([, n]) => n > 0);

  return (
    <article className={`req req-${req.status.toLowerCase()}`} aria-labelledby={`req-${req.requestId}`}>
      <div className="req-head">
        <div className="req-badges">
          <StatusBadge status={req.status} />
          <Badge>{humanize(req.planType)} plan</Badge>
          <Badge tone={req.paymentStatus === "PAID" || req.paymentStatus === "VERIFIED" ? "ok" : "neutral"}>
            {humanize(req.paymentStatus)}
            {req.paymentGateway ? ` · ${req.paymentGateway}` : ""}
          </Badge>
          {req.refundStatus !== "NONE" && <Badge tone="warn">Refund {humanize(req.refundStatus).toLowerCase()}</Badge>}
        </div>
        <time className="req-date" dateTime={req.createdAtUtc}>
          {formatDate(req.createdAtUtc)}
        </time>
      </div>

      <h3 className="req-title" id={`req-${req.requestId}`}>
        {req.brandName}
        <span className="req-outlet">{req.outletName}</span>
      </h3>

      <div className="req-owner">
        <span className="req-owner-name">{req.ownerFullName}</span>
        <a href={`mailto:${req.ownerEmail}`} className="req-contact">
          <Mail size={13} aria-hidden="true" />
          {req.ownerEmail}
        </a>
        <a href={`tel:${req.ownerPhone}`} className="req-contact">
          <Phone size={13} aria-hidden="true" />
          {req.ownerPhone}
        </a>
      </div>

      <dl className="req-facts">
        <div>
          <dt>POS profile</dt>
          <dd>{humanize(req.posProfile)}</dd>
        </div>
        <div>
          <dt>Billing</dt>
          <dd>
            {req.paymentAmountMinor > 0 ? formatInr(req.paymentAmountMinor) : "Free"} · {humanize(req.billingCycle)}
          </dd>
        </div>
        <div>
          <dt>Jurisdiction</dt>
          <dd>{req.jurisdictionPackId}</dd>
        </div>
        <div>
          <dt>{req.expiresAtUtc ? "Expires" : "Trial"}</dt>
          <dd>{req.expiresAtUtc ? formatDate(req.expiresAtUtc) : req.trialDays > 0 ? `${req.trialDays} days` : "None"}</dd>
        </div>
        {terminals.length > 0 && (
          <div className="req-facts-wide">
            <dt>Terminals</dt>
            <dd>{terminals.map(([k, n]) => `${n} × ${humanize(k).toLowerCase()}`).join(", ")}</dd>
          </div>
        )}
      </dl>

      {req.requestedModules.length > 0 && (
        <div className="chips" aria-label="Requested modules">
          {modules.map((m) => (
            <span key={m} className="chip">
              {m}
            </span>
          ))}
          {hiddenModules > 0 && (
            <button type="button" className="chip chip-btn" onClick={() => setShowAllModules((v) => !v)}>
              {showAllModules ? "Show less" : `+${hiddenModules} more`}
            </button>
          )}
        </div>
      )}

      {req.requirementsNotes && <p className="req-note">{req.requirementsNotes}</p>}
      {req.rejectionReason && (
        <p className="req-note req-note-danger">
          <strong>Reason: </strong>
          {req.rejectionReason}
        </p>
      )}

      {req.licenseKey && (
        <div className="keyslip">
          <span className="keyslip-label">License key</span>
          <code className="keyslip-value">{req.licenseKey}</code>
          <CopyButton value={req.licenseKey} label="Copy license key" />
          {req.boundDeviceName && (
            <span className="keyslip-device">
              <Monitor size={13} aria-hidden="true" />
              Bound to {req.boundDeviceName}
            </span>
          )}
        </div>
      )}

      <div className="req-actions">
        {req.status === "PENDING_APPROVAL" && mode === "idle" && (
          <>
            <label className="inline-select">
              <span className="sr-only">POS profile to issue</span>
              <select value={posProfile} onChange={(e) => setPosProfile(e.target.value)} disabled={busy}>
                {posProfiles.length === 0 && <option value={req.posProfile}>{humanize(req.posProfile)}</option>}
                {posProfiles.map((p) => (
                  <option key={p.id} value={p.id}>
                    {p.displayName}
                  </option>
                ))}
              </select>
            </label>
            <button type="button" className="btn btn-primary" disabled={busy} onClick={() => onAction("approve", { posProfile })}>
              {busy ? "Issuing…" : "Approve & issue key"}
            </button>
            <button type="button" className="btn btn-ghost" disabled={busy} onClick={() => setMode("rejecting")}>
              Reject
            </button>
          </>
        )}

        {(req.status === "APPROVED_AWAITING_ACTIVATION" || req.status === "ACTIVE") && mode === "idle" && (
          <button type="button" className="btn btn-danger-ghost" disabled={busy} onClick={() => setMode("suspending")}>
            Suspend license
          </button>
        )}

        {req.status === "SUSPENDED" && (
          <button type="button" className="btn btn-primary" disabled={busy} onClick={() => onAction("restore", {})}>
            {busy ? "Restoring…" : "Restore access"}
          </button>
        )}

        {mode !== "idle" && (
          <form
            className="confirm-row"
            onSubmit={(e) => {
              e.preventDefault();
              onAction(mode === "rejecting" ? "reject" : "suspend", { reason });
              setMode("idle");
              setReason("");
            }}
          >
            <label className="confirm-field">
              <span className="sr-only">{mode === "rejecting" ? "Rejection reason" : "Suspension reason"}</span>
              <input
                autoFocus
                value={reason}
                onChange={(e) => setReason(e.target.value)}
                required={mode === "rejecting"}
                placeholder={mode === "rejecting" ? "Reason shown to the owner" : "Reason (optional) — kill-switch is immediate"}
              />
            </label>
            <button type="submit" className="btn btn-danger" disabled={busy}>
              {mode === "rejecting" ? "Confirm reject" : "Confirm suspend"}
            </button>
            <button
              type="button"
              className="btn btn-quiet"
              onClick={() => {
                setMode("idle");
                setReason("");
              }}
            >
              Cancel
            </button>
          </form>
        )}
      </div>
    </article>
  );
}
