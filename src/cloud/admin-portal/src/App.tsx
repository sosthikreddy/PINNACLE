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

import { useCallback, useEffect, useMemo, useState } from "react";
import { RefreshCw } from "lucide-react";
import { AdminAuthGate } from "./AdminAuthGate";
import { AdminDashboardView } from "./AdminDashboardView";
import { createAdminFetch, errorMessage, type Notify } from "./api";
import { LicenseQueueView } from "./LicenseQueueView";
import { AdminUsersRolesView, AuditLogsView, SupportAndHealthView } from "./OpsGovernanceViews";
import type { AdminHeartbeatItem } from "./opsTypes";
import { PaymentsOpsView, PlansTrialsView } from "./PlansAndPaymentsViews";
import { PolicyView } from "./PolicyView";
import { DevicesOpsView, ReleasesAndOtaView } from "./ReleasesAndDevicesView";
import { AdminLink, AdminRouterProvider, extractTenantIdFromPath, useAdminRouter } from "./router";
import { Sidebar } from "./Sidebar";
import { TenantDetailView } from "./TenantDetailView";
import { TenantsView } from "./TenantsView";
import { buildUsageIndex } from "./TenantUsage";
import type {
  AdminLicenseRequestItem,
  BusinessProfilePresetDefinition,
  PlatformSettingsSpec,
  PosProfileDefinition,
  SoftwareReleaseCatalogItem,
  TenantMetadata,
  TenantUsageReport,
  ThemeMode
} from "./types";
import { EmptyState, PageHeader } from "./ui";

const TOKEN_STORAGE_KEY = "pinnacle_admin_token";
const USER_STORAGE_KEY = "pinnacle_admin_user";
const THEME_STORAGE_KEY = "pinnacle_admin_theme";

function loadTheme(): ThemeMode {
  try {
    return localStorage.getItem(THEME_STORAGE_KEY) === "dark" ? "dark" : "light";
  } catch {
    return "light";
  }
}

function AdminAppRoutes() {
  const { pathname, navigate } = useAdminRouter();
  const [token, setToken] = useState<string>(() => localStorage.getItem(TOKEN_STORAGE_KEY) || "");
  const [adminUser, setAdminUser] = useState<string>(() => localStorage.getItem(USER_STORAGE_KEY) || "op_admin");
  const [theme, setTheme] = useState<ThemeMode>(loadTheme);
  const [syncing, setSyncing] = useState(false);
  const [lastSyncIso, setLastSyncIso] = useState<string>("");
  const [toast, setToast] = useState<{ tone: "ok" | "danger"; text: string } | null>(null);

  const [requests, setRequests] = useState<AdminLicenseRequestItem[]>([]);
  const [posProfiles, setPosProfiles] = useState<PosProfileDefinition[]>([]);
  const [businessProfiles, setBusinessProfiles] = useState<BusinessProfilePresetDefinition[]>([]);
  const [tenants, setTenants] = useState<TenantMetadata[]>([]);
  const [releases, setReleases] = useState<SoftwareReleaseCatalogItem[]>([]);
  const [settings, setSettings] = useState<PlatformSettingsSpec | null>(null);
  const [usageReport, setUsageReport] = useState<TenantUsageReport | null>(null);
  const [heartbeats, setHeartbeats] = useState<AdminHeartbeatItem[]>([]);

  useEffect(() => {
    document.documentElement.dataset.theme = theme;
    try {
      localStorage.setItem(THEME_STORAGE_KEY, theme);
    } catch {
      // ignore storage quota
    }
  }, [theme]);

  const notify: Notify = useCallback((tone, text) => {
    setToast({ tone, text });
  }, []);

  useEffect(() => {
    if (!toast) return;
    const t = setTimeout(() => setToast(null), 5000);
    return () => clearTimeout(t);
  }, [toast]);

  const signOut = useCallback(() => {
    localStorage.removeItem(TOKEN_STORAGE_KEY);
    localStorage.removeItem(USER_STORAGE_KEY);
    setToken("");
    navigate("/login", { replace: true });
  }, [navigate]);

  const adminFetch = useMemo(
    () => createAdminFetch(token, signOut),
    [token, signOut]
  );

  const refreshAll = useCallback(async () => {
    if (!token) return;
    setSyncing(true);
    try {
      const [reqR, posR, bizR, tenR, relR, setR, usgR, hbR] = await Promise.all([
        adminFetch("/api/v1/admin/license-requests"),
        adminFetch("/api/v1/catalog/pos-profiles"),
        adminFetch("/api/v1/catalog/business-profiles"),
        adminFetch("/api/v1/admin/tenants"),
        adminFetch("/api/v1/admin/software-releases"),
        adminFetch("/api/v1/admin/settings"),
        adminFetch("/api/v1/admin/tenant-usage?days=14"),
        adminFetch("/api/v1/admin/heartbeats")
      ]);

      if (reqR.ok) setRequests(await reqR.json());
      if (posR.ok) setPosProfiles(await posR.json());
      if (bizR.ok) setBusinessProfiles(await bizR.json());
      if (tenR.ok) setTenants(await tenR.json());
      if (relR.ok) setReleases(await relR.json());
      if (setR.ok) setSettings(await setR.json());
      if (usgR.ok) setUsageReport(await usgR.json());
      if (hbR.ok) {
        const hb = await hbR.json();
        setHeartbeats(Array.isArray(hb) ? hb : []);
      }
      setLastSyncIso(new Date().toISOString());
    } catch (ex) {
      notify("danger", errorMessage(ex));
    } finally {
      setSyncing(false);
    }
  }, [adminFetch, notify, token]);

  useEffect(() => {
    if (token) {
      void refreshAll();
    }
  }, [token, refreshAll]);

  const usageIndex = useMemo(() => buildUsageIndex(usageReport), [usageReport]);

  if (!token || pathname === "/login" || pathname === "/mfa") {
    return (
      <AdminAuthGate
        theme={theme}
        onToggleTheme={() => setTheme((prev) => (prev === "dark" ? "light" : "dark"))}
        onAuthenticated={(newToken, user) => {
          localStorage.setItem(TOKEN_STORAGE_KEY, newToken);
          localStorage.setItem(USER_STORAGE_KEY, user);
          setToken(newToken);
          setAdminUser(user);
        }}
      />
    );
  }

  const handleQuickApprove = async (requestId: string) => {
    try {
      const res = await adminFetch(`/api/v1/admin/license-requests/${requestId}/approve`, {
        method: "POST",
        body: {}
      });
      if (!res.ok) throw new Error(`Approve failed (${res.status})`);
      notify("ok", "License request approved & Ed25519 key issued.");
      await refreshAll();
    } catch (ex) {
      notify("danger", errorMessage(ex));
    }
  };

  const pendingCount = requests.filter((r) => r.status === "PENDING_APPROVAL").length;
  const tenantDetailId = extractTenantIdFromPath(pathname);

  const renderPage = () => {
    if (pathname === "/" || pathname === "/dashboard") {
      return (
        <AdminDashboardView
          tenants={tenants}
          requests={requests}
          usage={usageReport}
          heartbeats={heartbeats}
          settings={settings}
          onQuickApprove={(id) => void handleQuickApprove(id)}
          onQuickRejectPrompt={() => navigate("/subscriptions")}
        />
      );
    }
    if (pathname === "/tenants") {
      return (
        <TenantsView
          adminFetch={adminFetch}
          tenants={tenants}
          usage={usageIndex}
          businessProfiles={businessProfiles}
          notify={notify}
          onRefresh={refreshAll}
        />
      );
    }
    if (tenantDetailId) {
      return (
        <TenantDetailView
          tenantId={tenantDetailId}
          tenants={tenants}
          usage={usageIndex}
          businessProfiles={businessProfiles}
          adminFetch={adminFetch}
          notify={notify}
          onRefresh={refreshAll}
        />
      );
    }
    if (pathname === "/subscriptions" || pathname === "/licenses") {
      return (
        <LicenseQueueView
          adminFetch={adminFetch}
          requests={requests}
          posProfiles={posProfiles}
          approvalMode={settings?.approvalMode ?? "MANUAL"}
          onOpenPolicy={() => navigate("/settings")}
          notify={notify}
          onRefresh={refreshAll}
        />
      );
    }
    if (pathname === "/plans") {
      return (
        <PlansTrialsView
          adminFetch={adminFetch}
          tenants={tenants}
          settings={settings}
          notify={notify}
          onRefresh={refreshAll}
        />
      );
    }
    if (pathname === "/payments") {
      return <PaymentsOpsView adminFetch={adminFetch} notify={notify} />;
    }
    if (pathname === "/releases") {
      return (
        <ReleasesAndOtaView
          adminFetch={adminFetch}
          releases={releases}
          notify={notify}
          onRefresh={refreshAll}
        />
      );
    }
    if (pathname === "/devices") {
      return <DevicesOpsView adminFetch={adminFetch} heartbeats={heartbeats} notify={notify} />;
    }
    if (pathname === "/audit-logs") {
      return <AuditLogsView adminFetch={adminFetch} notify={notify} />;
    }
    if (pathname === "/admin-users" || pathname === "/roles") {
      return <AdminUsersRolesView adminFetch={adminFetch} notify={notify} />;
    }
    if (pathname === "/support" || pathname === "/system-health") {
      return <SupportAndHealthView adminFetch={adminFetch} notify={notify} />;
    }
    if (pathname === "/settings") {
      if (!settings) {
        return <div className="page"><div className="ops-card">Loading platform policy settings...</div></div>;
      }
      return (
        <PolicyView
          adminFetch={adminFetch}
          settings={settings}
          notify={notify}
          onRefresh={refreshAll}
        />
      );
    }
    return (
      <div className="page">
        <PageHeader
          eyebrow="404 • Route Not Found"
          title="Operations Route Unavailable"
          actions={
            <AdminLink to="/dashboard" className="btn btn-primary">
              Back to Overview
            </AdminLink>
          }
        />
        <EmptyState title={`No Admin Console route matched ${pathname}`}>
          Only approved Platform Control Plane administration routes exist in this console.
        </EmptyState>
      </div>
    );
  };

  return (
    <div className="shell">
      <Sidebar
        counts={{
          pending: pendingCount,
          tenants: tenants.length,
          releases: releases.length
        }}
        adminUser={adminUser}
        theme={theme}
        onToggleTheme={() => setTheme((prev) => (prev === "dark" ? "light" : "dark"))}
        onSignOut={signOut}
        approvalMode={settings?.approvalMode ?? "MANUAL"}
      />

      <main className="main">
        <div className="sync-bar">
          <div className="sync-status">
            <span className={`sync-dot ${syncing ? "is-syncing" : ""}`} />
            <span>
              {syncing
                ? "Syncing Control Plane telemetry..."
                : `Isolated Control Plane • Synced ${lastSyncIso ? new Date(lastSyncIso).toLocaleTimeString() : ""}`}
            </span>
          </div>
          <div style={{ display: "flex", alignItems: "center", gap: 8 }}>
            <span className="ops-zone-badge">X-Pinnacle-Zone: isolated-admin</span>
            <button type="button" className="btn btn-secondary btn-sm" onClick={() => void refreshAll()}>
              <RefreshCw size={13} /> Refresh
            </button>
          </div>
        </div>

        {renderPage()}
      </main>

      {toast && (
        <div className="toast-region" role="status">
          <div className={`toast is-${toast.tone}`}>
            <span>{toast.text}</span>
          </div>
        </div>
      )}
    </div>
  );
}

export function App() {
  return (
    <AdminRouterProvider>
      <AdminAppRoutes />
    </AdminRouterProvider>
  );
}

export default App;
