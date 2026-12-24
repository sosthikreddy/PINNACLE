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
import { Cpu, KeyRound, RefreshCw, ShieldOff } from "lucide-react";
import { errorMessage, type AdminFetch, type Notify } from "./api";
import type { AdminDeviceItem, AdminHeartbeatItem, OtaReleaseItem } from "./opsTypes";
import { ReleasesView } from "./ReleasesView";
import type { SoftwareReleaseCatalogItem } from "./types";
import { Badge, EmptyState, PageHeader, SearchField, StatusBadge, formatDate } from "./ui";

export function ReleasesAndOtaView({
  adminFetch,
  releases,
  notify,
  onRefresh
}: {
  adminFetch: AdminFetch;
  releases: SoftwareReleaseCatalogItem[];
  notify: Notify;
  onRefresh: () => Promise<void>;
}) {
  const [otaList, setOtaList] = useState<OtaReleaseItem[]>([]);
  const [version, setVersion] = useState("");
  const [channel, setChannel] = useState("stable");
  const [platform, setPlatform] = useState("Windows");
  const [sha256Hex, setSha256Hex] = useState("");
  const [busy, setBusy] = useState(false);

  const loadOta = async () => {
    try {
      const res = await adminFetch("/api/v1/admin/releases");
      if (res.ok) {
        const data = await res.json();
        setOtaList(Array.isArray(data) ? data : []);
      }
    } catch {
      // handled gracefully
    }
  };

  useEffect(() => {
    void loadOta();
  }, []);

  const handlePublishOta = async (e: React.FormEvent) => {
    e.preventDefault();
    setBusy(true);
    try {
      const res = await adminFetch("/api/v1/admin/releases", {
        method: "POST",
        body: {
          version: version.trim(),
          channel,
          platform,
          sha256Hex: sha256Hex.trim()
        }
      });
      if (!res.ok) {
        const text = await res.text();
        throw new Error(text || `Publish failed (${res.status})`);
      }
      notify("ok", `Signed Ed25519 OTA manifest ${version} (${platform})`);
      setVersion("");
      setSha256Hex("");
      await loadOta();
    } catch (ex) {
      notify("danger", errorMessage(ex));
    } finally {
      setBusy(false);
    }
  };

  return (
    <div>
      <ReleasesView adminFetch={adminFetch} releases={releases} notify={notify} onRefresh={onRefresh} />

      <div className="page" style={{ paddingTop: 0 }}>
        <div className="ops-split-grid">
          <form className="ops-card" onSubmit={handlePublishOta} style={{ display: "flex", flexDirection: "column", gap: 12 }}>
            <h2 style={{ margin: 0, fontSize: 16 }}>
              <KeyRound size={16} /> Publish Signed Ed25519 OTA Manifest
            </h2>
            <div className="field-row">
              <label className="field">
                <span>Channel</span>
                <select value={channel} onChange={(e) => setChannel(e.target.value)}>
                  <option value="stable">stable</option>
                  <option value="beta">beta</option>
                  <option value="canary">canary</option>
                </select>
              </label>
              <label className="field">
                <span>Platform</span>
                <select value={platform} onChange={(e) => setPlatform(e.target.value)}>
                  <option value="Windows">Windows</option>
                  <option value="Android">Android</option>
                </select>
              </label>
            </div>
            <label className="field">
              <span>Semantic Version</span>
              <input required placeholder="4.12.0-lts" value={version} onChange={(e) => setVersion(e.target.value)} />
            </label>
            <label className="field">
              <span>Artifact SHA-256 Digest (64 hex chars)</span>
              <input className="mono" required minLength={64} maxLength={64} value={sha256Hex} onChange={(e) => setSha256Hex(e.target.value)} />
            </label>
            <div>
              <button type="submit" className="btn btn-primary" disabled={busy}>
                {busy ? "Signing Manifest..." : "Sign & Publish Ed25519 Manifest"}
              </button>
            </div>
          </form>

          <section className="ops-card">
            <h2 style={{ margin: "0 0 12px", fontSize: 16 }}>Published OTA Signatures Ledger ({otaList.length})</h2>
            {otaList.length === 0 ? (
              <div className="hint">No Ed25519 OTA manifests published yet.</div>
            ) : (
              <div className="ops-table-wrap">
                <table className="ops-table">
                  <thead>
                    <tr>
                      <th>Version</th>
                      <th>Channel / Platform</th>
                      <th>SHA-256</th>
                    </tr>
                  </thead>
                  <tbody>
                    {otaList.slice(0, 8).map((r) => (
                      <tr key={r.releaseId}>
                        <td className="mono">{r.version}</td>
                        <td>{r.channel} • {r.platform}</td>
                        <td className="mono" style={{ fontSize: 11 }}>{r.sha256Hex.slice(0, 16)}…</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
          </section>
        </div>
      </div>
    </div>
  );
}

export function DevicesOpsView({
  adminFetch,
  heartbeats,
  notify
}: {
  adminFetch: AdminFetch;
  heartbeats: AdminHeartbeatItem[];
  notify: Notify;
}) {
  const [devices, setDevices] = useState<AdminDeviceItem[]>([]);
  const [loading, setLoading] = useState(true);
  const [query, setQuery] = useState("");
  const [busyId, setBusyId] = useState("");

  const loadDevices = async () => {
    setLoading(true);
    try {
      const res = await adminFetch("/api/v1/admin/devices");
      if (!res.ok) throw new Error(`Devices list failed (${res.status})`);
      const data = await res.json();
      setDevices(Array.isArray(data) ? data : data.items || []);
    } catch (ex) {
      notify("danger", errorMessage(ex));
    } finally {
      setLoading(false);
    }
  };

  useEffect(() => {
    void loadDevices();
  }, []);

  const handleRevokeDevice = async (deviceId: string) => {
    setBusyId(deviceId);
    try {
      const res = await adminFetch(`/api/v1/admin/devices/${deviceId}/revoke`, {
        method: "POST",
        body: { reason: "Platform admin security revocation" }
      });
      if (!res.ok) throw new Error(`Device revoke failed (${res.status})`);
      notify("ok", `Revoked device certificate ${deviceId}`);
      await loadDevices();
    } catch (ex) {
      notify("danger", errorMessage(ex));
    } finally {
      setBusyId("");
    }
  };

  const filtered = devices.filter((d) => {
    if (!query.trim()) return true;
    const q = query.toLowerCase();
    return (
      d.brandName.toLowerCase().includes(q) ||
      d.outletName.toLowerCase().includes(q) ||
      d.certFingerprint.toLowerCase().includes(q)
    );
  });

  return (
    <div className="page">
      <PageHeader
        eyebrow="Fleet Hardware Trust"
        title="Paired Devices &amp; Heartbeats Monitor"
        description="Inspect hardware-bound device certificates (`device_certificates_meta`), revoke compromised terminals, and verify hub check-ins."
        actions={
          <button type="button" className="btn btn-secondary" onClick={() => void loadDevices()}>
            <RefreshCw size={15} /> Refresh Fleet
          </button>
        }
      />

      <div className="toolbar" style={{ marginBottom: 16 }}>
        <Badge tone="info">{devices.length} Paired Certificates</Badge>
        <SearchField
          label="Search Devices"
          value={query}
          onChange={setQuery}
          placeholder="Search brand, outlet, fingerprint..."
        />
      </div>

      {loading ? (
        <div className="ops-card">Loading paired device certificates...</div>
      ) : filtered.length === 0 ? (
        <EmptyState title="No paired devices enrolled yet">
          Devices enroll automatically once Local Hub activation runs against an approved tenant.
        </EmptyState>
      ) : (
        <div className="ops-card">
          <div className="ops-table-wrap">
            <table className="ops-table">
              <thead>
                <tr>
                  <th>Brand / Outlet</th>
                  <th>Role</th>
                  <th>Fingerprint</th>
                  <th>Trust Status</th>
                  <th>Action</th>
                </tr>
              </thead>
              <tbody>
                {filtered.map((d) => (
                  <tr key={d.deviceId}>
                    <td>
                      <strong>{d.brandName}</strong>
                      <div className="hint">{d.outletName}</div>
                    </td>
                    <td className="mono">{d.deviceRole}</td>
                    <td className="mono" style={{ fontSize: 12 }}>{d.certFingerprint}</td>
                    <td>
                      <StatusBadge status={d.trustStatus} />
                    </td>
                    <td>
                      {d.trustStatus === "TRUSTED" ? (
                        <button
                          type="button"
                          className="btn btn-danger btn-sm"
                          disabled={busyId === d.deviceId}
                          onClick={() => void handleRevokeDevice(d.deviceId)}
                        >
                          <ShieldOff size={13} /> Revoke
                        </button>
                      ) : (
                        <span className="hint">Revoked {formatDate(d.revokedAtUtc)}</span>
                      )}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </div>
      )}

      <section className="ops-card">
        <div className="ops-card-head">
          <h2 style={{ margin: 0, fontSize: 16 }}>
            <Cpu size={16} /> Recent Hub Heartbeats ({heartbeats.length})
          </h2>
        </div>
        {heartbeats.length === 0 ? (
          <div className="hint">No heartbeats posted yet.</div>
        ) : (
          <div className="ops-table-wrap">
            <table className="ops-table">
              <thead>
                <tr>
                  <th>Tenant</th>
                  <th>Outlet</th>
                  <th>App Version</th>
                  <th>Boundary Mode</th>
                  <th>Last Seen UTC</th>
                </tr>
              </thead>
              <tbody>
                {heartbeats.slice(0, 20).map((hb, idx) => (
                  <tr key={`${hb.outletId}-${idx}`}>
                    <td className="mono">{hb.tenantId.slice(0, 8)}</td>
                    <td className="mono">{hb.outletId.slice(0, 8)}</td>
                    <td className="mono">{hb.appVersion}</td>
                    <td>{hb.dataBoundaryMode}</td>
                    <td style={{ fontSize: 12 }}>{formatDate(hb.receivedAtUtc)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </section>
    </div>
  );
}
