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
import { errorMessage, type AdminFetch, type Notify } from "./api";
import { PageHeader, Switch, formatDate } from "./ui";
import type { PlatformSettingsSpec } from "./types";

interface Props {
  adminFetch: AdminFetch;
  settings: PlatformSettingsSpec;
  notify: Notify;
  onRefresh: () => Promise<void>;
}

const MODES: Array<{ id: "MANUAL" | "AUTO"; title: string; text: string }> = [
  { id: "MANUAL", title: "Manual review", text: "Every license request waits in the queue for an operator to approve or reject." },
  { id: "AUTO", title: "Automated", text: "Eligible requests are approved instantly using the rules below." }
];

export function PolicyView({ adminFetch, settings, notify, onRefresh }: Props) {
  const [local, setLocal] = useState<PlatformSettingsSpec>(settings);
  const [trialDays, setTrialDays] = useState(String(settings.defaultTrialDays));
  const [saving, setSaving] = useState(false);

  async function save(next: PlatformSettingsSpec, message: string) {
    const previous = local;
    setLocal(next);
    setSaving(true);
    try {
      const resp = await adminFetch("/api/v1/admin/settings", { method: "PUT", body: next });
      if (!resp.ok) throw new Error("Failed updating approval settings.");
      notify("ok", message);
      await onRefresh();
    } catch (ex) {
      setLocal(previous);
      notify("danger", errorMessage(ex));
    } finally {
      setSaving(false);
    }
  }

  const parsedTrial = Number(trialDays);
  const trialValid = Number.isInteger(parsedTrial) && parsedTrial >= 1 && parsedTrial <= 90;
  const trialDirty = trialValid && parsedTrial !== local.defaultTrialDays;
  const isAuto = local.approvalMode === "AUTO";

  return (
    <div className="view">
      <PageHeader
        eyebrow="Approval engine"
        title="Approval & security policy"
        description={settings.updatedAtUtc ? `Last changed ${formatDate(settings.updatedAtUtc)}.` : undefined}
      />

      <section className="card" aria-labelledby="mode-title">
        <h2 className="card-title" id="mode-title">
          Approval mode
        </h2>
        <div className="mode-grid" role="radiogroup" aria-labelledby="mode-title">
          {MODES.map((m) => (
            <label key={m.id} className={`mode-option ${local.approvalMode === m.id ? "is-selected" : ""}`}>
              <input
                type="radio"
                name="approval-mode"
                value={m.id}
                checked={local.approvalMode === m.id}
                disabled={saving}
                onChange={() => void save({ ...local, approvalMode: m.id }, `Approval mode set to ${m.title.toLowerCase()}.`)}
              />
              <span className="mode-title">{m.title}</span>
              <span className="mode-text">{m.text}</span>
            </label>
          ))}
        </div>
      </section>

      <section className="card" aria-labelledby="rules-title">
        <h2 className="card-title" id="rules-title">
          Auto-approval rules
        </h2>
        <p className="card-desc">{isAuto ? "Applied to every new request." : "Only used when automated mode is on."}</p>
        <div className="switch-list">
          <Switch
            label="Verified paid requests"
            description="Approve when the payment gateway confirms the charge."
            checked={local.autoApprovePaid}
            disabled={saving}
            onChange={(v) => void save({ ...local, autoApprovePaid: v }, `Paid auto-approval ${v ? "enabled" : "disabled"}.`)}
          />
          <Switch
            label="Free trials"
            description="Approve trial requests without payment."
            checked={local.autoApproveTrial}
            disabled={saving}
            onChange={(v) => void save({ ...local, autoApproveTrial: v }, `Trial auto-approval ${v ? "enabled" : "disabled"}.`)}
          />
        </div>

        <form
          className="trial-row"
          onSubmit={(e) => {
            e.preventDefault();
            if (trialDirty) void save({ ...local, defaultTrialDays: parsedTrial }, `Default trial set to ${parsedTrial} days.`);
          }}
        >
          <div className="field">
            <label htmlFor="trial-days">Default trial length</label>
            <div className="input-suffix">
              <input
                id="trial-days"
                type="number"
                min={1}
                max={90}
                value={trialDays}
                onChange={(e) => setTrialDays(e.target.value)}
                aria-invalid={!trialValid}
                aria-describedby="trial-hint"
              />
              <span>days</span>
            </div>
            <p className="field-hint" id="trial-hint">
              {trialValid ? "Between 1 and 90 days." : "Enter a whole number between 1 and 90."}
            </p>
          </div>
          <button type="submit" className="btn btn-primary" disabled={!trialDirty || saving}>
            Save
          </button>
        </form>
      </section>

      <section className="card" aria-labelledby="session-title">
        <h2 className="card-title" id="session-title">
          Session & network
        </h2>
        <dl className="kv">
          <div>
            <dt>Idle session timeout</dt>
            <dd>{local.sessionTimeoutMinutes} minutes</dd>
          </div>
          <div>
            <dt>Admin IP allowlist</dt>
            <dd>
              {local.adminIpAllowlist.length === 0 ? (
                <span className="muted">Not restricted</span>
              ) : (
                <span className="chips">
                  {local.adminIpAllowlist.map((ip) => (
                    <code key={ip} className="chip chip-mono">
                      {ip}
                    </code>
                  ))}
                </span>
              )}
            </dd>
          </div>
        </dl>
      </section>
    </div>
  );
}
