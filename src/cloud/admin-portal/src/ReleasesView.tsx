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
import { Monitor, Smartphone } from "lucide-react";
import { errorMessage, type AdminFetch, type Notify } from "./api";
import { Badge, CopyButton, EmptyState, PageHeader, Switch, formatDate } from "./ui";
import type { SoftwareReleaseCatalogItem } from "./types";

interface Props {
  adminFetch: AdminFetch;
  releases: SoftwareReleaseCatalogItem[];
  notify: Notify;
  onRefresh: () => Promise<void>;
}

export function ReleasesView({ adminFetch, releases, notify, onRefresh }: Props) {
  return (
    <div className="view">
      <PageHeader
        eyebrow="Binary distribution"
        title="Release catalog"
        description="Owners in awaiting-activation or active status receive short-lived, HMAC-signed download links for active entries."
      />
      {releases.length === 0 ? (
        <EmptyState title="No release artifacts">The control plane has not registered any installers yet.</EmptyState>
      ) : (
        <ul className="release-grid">
          {releases.map((rel) => (
            <li key={`${rel.artifactId}-${rel.updatedAtUtc ?? ""}`}>
              <ReleaseCard release={rel} adminFetch={adminFetch} notify={notify} onRefresh={onRefresh} />
            </li>
          ))}
        </ul>
      )}
    </div>
  );
}

function ReleaseCard({
  release,
  adminFetch,
  notify,
  onRefresh
}: {
  release: SoftwareReleaseCatalogItem;
  adminFetch: AdminFetch;
  notify: Notify;
  onRefresh: () => Promise<void>;
}) {
  const [draft, setDraft] = useState(release);
  const [saving, setSaving] = useState(false);
  const dirty =
    draft.displayName !== release.displayName ||
    draft.version !== release.version ||
    draft.fileName !== release.fileName ||
    draft.isActive !== release.isActive;
  const isMobile = /android|apk|mobile/i.test(release.platform);
  const PlatformIcon = isMobile ? Smartphone : Monitor;
  const idBase = `rel-${release.artifactId}`;

  async function save() {
    setSaving(true);
    try {
      const resp = await adminFetch(`/api/v1/admin/software-releases/${encodeURIComponent(draft.artifactId)}`, {
        method: "PUT",
        body: draft
      });
      if (!resp.ok) throw new Error("Failed updating release artifact.");
      notify("ok", `Updated ${draft.displayName} to v${draft.version}.`);
      await onRefresh();
    } catch (ex) {
      notify("danger", errorMessage(ex));
    } finally {
      setSaving(false);
    }
  }

  return (
    <article className="card release" aria-labelledby={`${idBase}-title`}>
      <div className="release-head">
        <span className="release-icon" aria-hidden="true">
          <PlatformIcon size={18} />
        </span>
        <div className="release-head-text">
          <h2 className="card-title" id={`${idBase}-title`}>
            {release.displayName}
          </h2>
          <p className="release-meta">
            <code>{release.artifactId}</code> · {release.platform}
          </p>
        </div>
        <Badge tone={release.isActive ? "ok" : "neutral"}>{release.isActive ? "Live" : "Hidden"}</Badge>
      </div>

      <div className="form-stack">
        <div className="field">
          <label htmlFor={`${idBase}-name`}>Display name</label>
          <input id={`${idBase}-name`} value={draft.displayName} onChange={(e) => setDraft({ ...draft, displayName: e.target.value })} />
        </div>
        <div className="field-row field-row-version">
          <div className="field">
            <label htmlFor={`${idBase}-ver`}>Version</label>
            <input id={`${idBase}-ver`} className="mono" value={draft.version} onChange={(e) => setDraft({ ...draft, version: e.target.value })} />
          </div>
          <div className="field">
            <label htmlFor={`${idBase}-file`}>File name</label>
            <input id={`${idBase}-file`} className="mono" value={draft.fileName} onChange={(e) => setDraft({ ...draft, fileName: e.target.value })} />
          </div>
        </div>
      </div>

      {release.sha256Hex && (
        <div className="hash-row">
          <span className="hash-label">SHA-256</span>
          <code className="hash-value" title={release.sha256Hex}>
            {release.sha256Hex}
          </code>
          <CopyButton value={release.sha256Hex} label="Copy SHA-256 checksum" />
        </div>
      )}

      <Switch
        label="Available in owner downloads"
        checked={draft.isActive}
        onChange={(v) => setDraft({ ...draft, isActive: v })}
      />

      <div className="release-foot">
        <span className="muted">Updated {formatDate(release.updatedAtUtc)}</span>
        <div className="btn-group">
          {dirty && (
            <button type="button" className="btn btn-quiet" onClick={() => setDraft(release)} disabled={saving}>
              Discard
            </button>
          )}
          <button type="button" className="btn btn-primary" onClick={() => void save()} disabled={!dirty || saving}>
            {saving ? "Saving…" : "Save"}
          </button>
        </div>
      </div>
    </article>
  );
}
