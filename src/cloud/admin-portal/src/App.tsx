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
import { RefreshCw, X } from "lucide-react";
import { AdminAuthGate } from "./AdminAuthGate";
import { LicenseQueueView } from "./LicenseQueueView";
import { PolicyView } from "./PolicyView";
import { ReleasesView } from "./ReleasesView";
import { Sidebar, type OpsTab } from "./Sidebar";
import { TenantsView } from "./TenantsView";
import { createAdminFetch, readJson, type Notify } from "./api";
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

const THEME_KEY = "pinnacle_ops_theme_mode";

const DEFAULT_SETTINGS: PlatformSettingsSpec = {
  approvalMode: "MANUAL",
  autoApprovePaid: true,
  autoApproveTrial: true,
  defaultTrialDays: 14,
  sessionTimeoutMinutes: 20,
  adminIpAllowlist: []
};

interface Toast {
  id: number;
  tone: "ok" | "danger";
  text: string;
}

export function App() {
  const [theme, setTheme] = useState<ThemeMode>(() =>
    localStorage.getItem(THEME_KEY) === "dark" ? "dark" : "light"
  );
  const [adminToken, setAdminToken] = useState("");
  const [adminUser, setAdminUser] = useState("");
  const [sessionTimeoutMinutes, setSessionTimeoutMinutes] = useState(20);
  const [tab, setTab] = useState<OpsTab>("queue");
  const [syncing, setSyncing] = useState(false);
  const [lastSyncedAt, setLastSyncedAt] = useState<Date | null>(null);
  const [toast, setToast] = useState<Toast | null>(null);

  const [settings, setSettings] = useState<PlatformSettingsSpec>(DEFAULT_SETTINGS);
  const [requests, setRequests] = useState<AdminLicenseRequestItem[]>([]);
  const [releases, setReleases] = useState<SoftwareReleaseCatalogItem[]>([]);
  const [tenants, setTenants] = useState<TenantMetadata[]>([]);
  const [usage, setUsage] = useState<TenantUsageReport | null>(null);
  const [posProfiles, setPosProfiles] = useState<PosProfileDefinition[]>([]);
  const [businessProfiles, setBusinessProfiles] = useState<BusinessProfilePresetDefinition[]>([]);

  useEffect(() => {
    document.documentElement.setAttribute("data-theme", theme);
    localStorage.setItem(THEME_KEY, theme);
  }, [theme]);

  const signOut = useCallback(() => {
    setAdminToken("");
    setAdminUser("");
    setRequests([]);
    setTenants([]);
    setUsage(null);
    setReleases([]);
    setSettings(DEFAULT_SETTINGS);
    setLastSyncedAt(null);
  }, []);

  useEffect(() => {
    if (!adminToken) return;
    const ms = Math.max(5, sessionTimeoutMinutes) * 60 * 1000;
    const timer = setTimeout(signOut, ms);
    return () => clearTimeout(timer);
  }, [adminToken, sessionTimeoutMinutes, signOut]);

  useEffect(() => {
    if (!toast) return;
    const timer = setTimeout(() => setToast(null), toast.tone === "danger" ? 7000 : 4500);
    return () => clearTimeout(timer);
  }, [toast]);

  const notify: Notify = useCallback((tone, text) => setToast({ id: Date.now(), tone, text }), []);

  const adminFetch = useMemo(() => createAdminFetch(adminToken, signOut), [adminToken, signOut]);

  const loadOpsWorkspace = useCallback(async () => {
    if (!adminToken) return;
    setSyncing(true);
    try {
      const [setR, reqR, relR, tenR, useR, posR, bpR] = await Promise.all([
        adminFetch("/api/v1/admin/settings"),
        adminFetch("/api/v1/admin/license-requests"),
        adminFetch("/api/v1/admin/software-releases"),
        adminFetch("/api/v1/admin/tenants"),
        adminFetch("/api/v1/admin/tenant-usage?days=14"),
        fetch("/api/v1/catalog/pos-profiles"),
        fetch("/api/v1/catalog/business-profiles")
      ]);
      if (setR.status === 401 || reqR.status === 401) return;
      if (setR.ok) setSettings(await readJson<PlatformSettingsSpec>(setR));
      if (reqR.ok) setRequests(await readJson<AdminLicenseRequestItem[]>(reqR));
      if (relR.ok) setReleases(await readJson<SoftwareReleaseCatalogItem[]>(relR));
      if (tenR.ok) setTenants(await readJson<TenantMetadata[]>(tenR));
      if (useR.ok) {
        const report = await readJson<TenantUsageReport>(useR);
        setUsage(Array.isArray(report.daily) && Array.isArray(report.outlets) ? report : null);
      }
      if (posR.ok) setPosProfiles(await readJson<PosProfileDefinition[]>(posR));
      if (bpR.ok) setBusinessProfiles(await readJson<BusinessProfilePresetDefinition[]>(bpR));
      setLastSyncedAt(new Date());
    } catch {
      notify("danger", "Could not reach the control plane. Check that the API is running.");
    } finally {
      setSyncing(false);
    }
  }, [adminToken, adminFetch, notify]);

  useEffect(() => {
    void loadOpsWorkspace();
  }, [loadOpsWorkspace]);

  const toggleTheme = () => setTheme((p) => (p === "light" ? "dark" : "light"));

  if (!adminToken) {
    return (
      <AdminAuthGate
        theme={theme}
        onToggleTheme={toggleTheme}
        onAuthenticated={(tok, uname, timeoutMin) => {
          setAdminToken(tok);
          setAdminUser(uname);
          setSessionTimeoutMinutes(timeoutMin);
        }}
      />
    );
  }

  const counts = {
    pending: requests.filter((r) => r.status === "PENDING_APPROVAL").length,
    tenants: tenants.length,
    revoked: tenants.filter((t) => t.licenseStatus === "REVOKED").length,
    releases: releases.filter((r) => r.isActive).length
  };

  return (
    <div className="shell">
      <Sidebar
        tab={tab}
        onTab={setTab}
        counts={counts}
        adminUser={adminUser}
        theme={theme}
        onToggleTheme={toggleTheme}
        onSignOut={signOut}
        approvalMode={settings.approvalMode}
      />

      <main className="main" id="main">
        <div className="sync-bar">
          <span className="sync-status">
            <span className={`sync-dot ${syncing ? "is-syncing" : ""}`} aria-hidden="true" />
            {syncing
              ? "Syncing with control plane…"
              : lastSyncedAt
                ? `Synced ${lastSyncedAt.toLocaleTimeString("en-IN", { hour: "2-digit", minute: "2-digit" })}`
                : "Not synced yet"}
          </span>
          <button type="button" className="btn btn-quiet btn-sm" onClick={() => void loadOpsWorkspace()} disabled={syncing}>
            <RefreshCw size={14} aria-hidden="true" className={syncing ? "spin" : ""} />
            Refresh
          </button>
        </div>

        <div className="page">
          {tab === "queue" && (
            <LicenseQueueView
              adminFetch={adminFetch}
              requests={requests}
              posProfiles={posProfiles}
              approvalMode={settings.approvalMode}
              onOpenPolicy={() => setTab("policy")}
              notify={notify}
              onRefresh={loadOpsWorkspace}
            />
          )}
          {tab === "tenants" && (
            <TenantsView
              adminFetch={adminFetch}
              tenants={tenants}
              usage={usage}
              businessProfiles={businessProfiles}
              notify={notify}
              onRefresh={loadOpsWorkspace}
            />
          )}
          {tab === "releases" && (
            <ReleasesView adminFetch={adminFetch} releases={releases} notify={notify} onRefresh={loadOpsWorkspace} />
          )}
          {tab === "policy" && (
            <PolicyView
              key={settings.updatedAtUtc ?? "initial"}
              adminFetch={adminFetch}
              settings={settings}
              notify={notify}
              onRefresh={loadOpsWorkspace}
            />
          )}
        </div>
      </main>

      <div className="toast-region" role="status" aria-live="polite">
        {toast && (
          <div key={toast.id} className={`toast toast-${toast.tone}`}>
            <p>{toast.text}</p>
            <button type="button" className="icon-btn" aria-label="Dismiss notification" onClick={() => setToast(null)}>
              <X size={15} aria-hidden="true" />
            </button>
          </div>
        )}
      </div>
    </div>
  );
}
