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
import { FileClock, HeartPulse, LifeBuoy, RefreshCw, ShieldAlert, Users } from "lucide-react";
import { errorMessage, type AdminFetch, type Notify } from "./api";
import type {
  AdminAuditLogItem,
  AdminOperatorItem,
  AdminSupportTicketItem,
  SystemHealthReport
} from "./opsTypes";
import { Badge, EmptyState, PageHeader, SearchField, StatusBadge, formatDate } from "./ui";

export function AuditLogsView({
  adminFetch,
  notify
}: {
  adminFetch: AdminFetch;
  notify: Notify;
}) {
  const [logs, setLogs] = useState<AdminAuditLogItem[]>([]);
  const [loading, setLoading] = useState(true);
  const [query, setQuery] = useState("");

  const load = async () => {
    setLoading(true);
    try {
      const res = await adminFetch("/api/v1/admin/audit-logs");
      if (!res.ok) throw new Error(`Audit log fetch failed (${res.status})`);
      const data = await res.json();
      setLogs(Array.isArray(data) ? data : data.items || []);
    } catch (ex) {
      notify("danger", errorMessage(ex));
    } finally {
      setLoading(false);
    }
  };

  useEffect(() => {
    void load();
  }, []);

  const filtered = logs.filter((l) => {
    if (!query.trim()) return true;
    const q = query.toLowerCase();
    return (
      l.action.toLowerCase().includes(q) ||
      l.adminUsername.toLowerCase().includes(q) ||
      (l.targetTenantId || "").toLowerCase().includes(q)
    );
  });

  return (
    <div className="page">
      <PageHeader
        eyebrow="Security Governance"
        title="Platform Immutable Audit Logs"
        description="Chronological operator action ledger (`control_admin.admin_audit_logs`) tracking approvals, revocations, profile edits, and settings changes."
        actions={
          <button type="button" className="btn btn-secondary" onClick={() => void load()}>
            <RefreshCw size={15} /> Refresh Logs
          </button>
        }
      />

      <div className="toolbar" style={{ marginBottom: 16 }}>
        <Badge tone="neutral">{filtered.length} Events Shown</Badge>
        <SearchField
          label="Search Audit Logs"
          value={query}
          onChange={setQuery}
          placeholder="Filter action, operator, tenant..."
        />
      </div>

      {loading ? (
        <div className="ops-card">Loading immutable audit ledger...</div>
      ) : filtered.length === 0 ? (
        <EmptyState title="No audit log events match the filter">
          Every state-mutating Control Plane operation records an immutable audit event.
        </EmptyState>
      ) : (
        <div className="ops-card">
          <div className="ops-table-wrap">
            <table className="ops-table">
              <thead>
                <tr>
                  <th>Action</th>
                  <th>Operator</th>
                  <th>Target Tenant</th>
                  <th>Metadata</th>
                  <th>Source IP</th>
                  <th>Occurred UTC</th>
                </tr>
              </thead>
              <tbody>
                {filtered.map((item) => (
                  <tr key={item.auditId}>
                    <td>
                      <FileClock size={13} style={{ verticalAlign: "middle", marginRight: 6 }} />
                      <strong className="mono">{item.action}</strong>
                    </td>
                    <td className="mono">{item.adminUsername}</td>
                    <td className="mono">{item.targetTenantId ? item.targetTenantId.slice(0, 8) : "PLATFORM"}</td>
                    <td className="mono" style={{ fontSize: 11.5, maxWidth: 280, overflowWrap: "anywhere" }}>
                      {item.metadataJson}
                    </td>
                    <td className="mono">{item.sourceIp || "—"}</td>
                    <td style={{ fontSize: 12 }}>{formatDate(item.occurredAtUtc)}</td>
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

export function AdminUsersRolesView({
  adminFetch,
  notify
}: {
  adminFetch: AdminFetch;
  notify: Notify;
}) {
  const [operators, setOperators] = useState<AdminOperatorItem[]>([]);
  const [loading, setLoading] = useState(true);

  useEffect(() => {
    adminFetch("/api/v1/admin/operators")
      .then((res) => (res.ok ? res.json() : Promise.reject(new Error(`HTTP ${res.status}`))))
      .then((data) => setOperators(Array.isArray(data) ? data : data.items || []))
      .catch((ex) => notify("danger", errorMessage(ex)))
      .finally(() => setLoading(false));
  }, []);

  return (
    <div className="page">
      <PageHeader
        eyebrow="Access Governance"
        title="Platform Operators &amp; RBAC Roles"
        description="View active platform administrator identities (`control_admin.platform_admins`) authenticated with hardware/TOTP MFA."
      />

      <section className="ops-card">
        <div className="ops-card-head">
          <h2 style={{ margin: 0, fontSize: 16 }}>
            <Users size={16} /> Provisioned Platform Operators ({operators.length})
          </h2>
          <Badge tone="info">MFA Enforced</Badge>
        </div>

        {loading ? (
          <div className="hint">Loading operator accounts...</div>
        ) : (
          <div className="ops-table-wrap">
            <table className="ops-table">
              <thead>
                <tr>
                  <th>Username</th>
                  <th>Display Name</th>
                  <th>Role</th>
                  <th>TOTP MFA</th>
                  <th>Status</th>
                  <th>Created UTC</th>
                </tr>
              </thead>
              <tbody>
                {operators.map((op) => (
                  <tr key={op.adminId}>
                    <td className="mono"><strong>{op.username}</strong></td>
                    <td>{op.displayName}</td>
                    <td><Badge tone="neutral">{op.role}</Badge></td>
                    <td><Badge tone={op.mfaEnabled ? "ok" : "warn"}>{op.mfaEnabled ? "RFC-6238 ACTIVE" : "DISABLED"}</Badge></td>
                    <td><StatusBadge status={op.isActive ? "ACTIVE" : "SUSPENDED"} /></td>
                    <td style={{ fontSize: 12 }}>{formatDate(op.createdAtUtc)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </section>

      <section className="ops-card">
        <div className="ops-card-head">
          <h2 style={{ margin: 0, fontSize: 16 }}>
            <ShieldAlert size={16} /> Role Permission Boundaries
          </h2>
          <Badge tone="warn">Multi-Role CRUD Requires Backend RBAC Extension</Badge>
        </div>
        <div className="hint" style={{ marginBottom: 12 }}>
          Current Control Plane authorization defines a single isolated `PlatformAdmin` super-operator tier
          with strict TOTP MFA, CIDR IP allowlisting, and zero customer-data access. Granular secondary sub-roles
          are flagged as requiring additive multi-role schema governance before inviting delegated staff.
        </div>
        <div className="ops-table-wrap">
          <table className="ops-table">
            <thead>
              <tr>
                <th>Role Key</th>
                <th>Licensing &amp; Kill-Switch</th>
                <th>Release Signing</th>
                <th>Tenant Operational PII (Bills/Menus)</th>
              </tr>
            </thead>
            <tbody>
              <tr>
                <td className="mono">PLATFORM_SUPER_ADMIN</td>
                <td>Full Read / Mutate (Audited)</td>
                <td>Ed25519 Manifest Signing</td>
                <td><strong>BLOCKED (403/404 Zero Knowledge)</strong></td>
              </tr>
            </tbody>
          </table>
        </div>
      </section>
    </div>
  );
}

export function SupportAndHealthView({
  adminFetch,
  notify
}: {
  adminFetch: AdminFetch;
  notify: Notify;
}) {
  const [tickets, setTickets] = useState<AdminSupportTicketItem[]>([]);
  const [health, setHealth] = useState<SystemHealthReport | null>(null);
  const [loading, setLoading] = useState(true);
  const [busyId, setBusyId] = useState("");

  const load = async () => {
    setLoading(true);
    try {
      const [tRes, hRes] = await Promise.all([
        adminFetch("/api/v1/admin/support-tickets"),
        adminFetch("/api/v1/admin/system-health")
      ]);
      if (tRes.ok) {
        const td = await tRes.json();
        setTickets(Array.isArray(td) ? td : td.items || []);
      }
      if (hRes.ok) {
        setHealth(await hRes.json());
      }
    } catch (ex) {
      notify("danger", errorMessage(ex));
    } finally {
      setLoading(false);
    }
  };

  useEffect(() => {
    void load();
  }, []);

  const updateTicketStatus = async (ticketId: string, status: string) => {
    setBusyId(ticketId);
    try {
      const res = await adminFetch(`/api/v1/admin/support-tickets/${ticketId}`, {
        method: "PATCH",
        body: { status }
      });
      if (!res.ok) throw new Error(`Ticket update failed (${res.status})`);
      notify("ok", `Marked support ticket ${status}`);
      await load();
    } catch (ex) {
      notify("danger", errorMessage(ex));
    } finally {
      setBusyId("");
    }
  };

  return (
    <div className="page">
      <PageHeader
        eyebrow="Reliability &amp; Support"
        title="System Health &amp; Zero-PII Support Queue"
        description="Real-time Control Plane database health, cryptographic signing readiness, and metadata-only tenant support tickets."
        actions={
          <button type="button" className="btn btn-secondary" onClick={() => void load()}>
            <RefreshCw size={15} /> Re-Run Health Check
          </button>
        }
      />

      {health && (
        <div className="ops-kpi-grid">
          <div className="ops-kpi-card">
            <div className="ops-kpi-head">
              <span>PostgreSQL RLS</span>
              <HeartPulse size={16} />
            </div>
            <div className="ops-kpi-num">{health.databaseStatus}</div>
            <div className="hint">{health.databaseLatencyMs}ms ping • {health.migrationsApplied} migrations</div>
          </div>

          <div className="ops-kpi-card">
            <div className="ops-kpi-head">
              <span>Ed25519 Key Authority</span>
              <Badge tone={health.ed25519KeyConfigured ? "ok" : "warn"}>
                {health.ed25519KeyConfigured ? "READY" : "EPHEMERAL"}
              </Badge>
            </div>
            <div className="ops-kpi-num" style={{ fontSize: 20 }}>
              {health.ed25519KeyConfigured ? "Signing Configured" : "Dev Ephemeral"}
            </div>
            <div className="hint">Offline license signature capability</div>
          </div>

          <div className="ops-kpi-card">
            <div className="ops-kpi-head">
              <span>Download HMAC Vault</span>
              <Badge tone={health.downloadSigningConfigured ? "ok" : "warn"}>
                {health.downloadSigningConfigured ? "LOCKED" : "CHECK"}
              </Badge>
            </div>
            <div className="ops-kpi-num" style={{ fontSize: 20 }}>
              {health.downloadSigningConfigured ? "HMAC Enabled" : "Pending Config"}
            </div>
            <div className="hint">Time-bound installer authorization</div>
          </div>

          <div className="ops-kpi-card">
            <div className="ops-kpi-head">
              <span>Gateway Webhooks</span>
            </div>
            <div style={{ display: "flex", gap: 6, flexWrap: "wrap", marginTop: 6 }}>
              {Object.entries(health.paymentGatewaysConfigured || {}).map(([gw, configured]) => (
                <Badge key={gw} tone={configured ? "ok" : "warn"}>
                  {gw}: {configured ? "Secret Set" : "Unconfigured"}
                </Badge>
              ))}
            </div>
            <div className="hint">Fail-closed when gateway secret unset</div>
          </div>
        </div>
      )}

      <section className="ops-card">
        <div className="ops-card-head">
          <h2 style={{ margin: 0, fontSize: 16 }}>
            <LifeBuoy size={16} /> Tenant Support Tickets ({tickets.length})
          </h2>
          <Badge tone="neutral">Metadata-Only Headers</Badge>
        </div>

        {loading ? (
          <div className="hint">Loading support queue...</div>
        ) : tickets.length === 0 ? (
          <EmptyState title="No support tickets open">
            Tenant-logged diagnostics headers from `/portal/support` appear here.
          </EmptyState>
        ) : (
          <div className="ops-table-wrap">
            <table className="ops-table">
              <thead>
                <tr>
                  <th>Brand / Outlet</th>
                  <th>Severity</th>
                  <th>Subject</th>
                  <th>Status</th>
                  <th>Created UTC</th>
                  <th>Triage</th>
                </tr>
              </thead>
              <tbody>
                {tickets.map((t) => (
                  <tr key={t.ticketId}>
                    <td>
                      <strong>{t.brandName}</strong>
                      <div className="hint">{t.outletName}</div>
                    </td>
                    <td><Badge tone={t.severity === "CRITICAL" ? "danger" : "warn"}>{t.severity}</Badge></td>
                    <td>{t.subject}</td>
                    <td><StatusBadge status={t.status} /></td>
                    <td style={{ fontSize: 12 }}>{formatDate(t.createdAtUtc)}</td>
                    <td>
                      <div style={{ display: "flex", gap: 6 }}>
                        {t.status !== "IN_PROGRESS" && (
                          <button
                            type="button"
                            className="btn btn-secondary btn-sm"
                            disabled={busyId === t.ticketId}
                            onClick={() => void updateTicketStatus(t.ticketId, "IN_PROGRESS")}
                          >
                            Assign
                          </button>
                        )}
                        {t.status !== "RESOLVED" && (
                          <button
                            type="button"
                            className="btn btn-primary btn-sm"
                            disabled={busyId === t.ticketId}
                            onClick={() => void updateTicketStatus(t.ticketId, "RESOLVED")}
                          >
                            Resolve
                          </button>
                        )}
                      </div>
                    </td>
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
