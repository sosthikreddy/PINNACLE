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
import { AdminAuthGate } from "./AdminAuthGate";
import { LicenseQueueView } from "./LicenseQueueView";
import { ReleasesAndTenantsView } from "./ReleasesAndTenantsView";
import type {
  AdminLicenseRequestItem,
  BusinessProfilePresetDefinition,
  PlatformSettingsSpec,
  PosProfileDefinition,
  SoftwareReleaseCatalogItem,
  TenantMetadata,
  ThemeMode
} from "./types";

type OpsTab = "queue" | "releases";
const THEME_KEY = "pinnacle_ops_theme_mode";

export function App() {
  const [theme, setTheme] = useState<ThemeMode>(() =>
    localStorage.getItem(THEME_KEY) === "dark" ? "dark" : "light"
  );
  const [adminToken, setAdminToken] = useState<string>("");
  const [adminUser, setAdminUser] = useState<string>("");
  const [sessionTimeoutMinutes, setSessionTimeoutMinutes] = useState<number>(20);
  const [tab, setTab] = useState<OpsTab>("queue");

  const [settings, setSettings] = useState<PlatformSettingsSpec>({
    approvalMode: "MANUAL",
    autoApprovePaid: true,
    autoApproveTrial: true,
    defaultTrialDays: 14,
    sessionTimeoutMinutes: 20,
    adminIpAllowlist: []
  });
  const [requests, setRequests] = useState<AdminLicenseRequestItem[]>([]);
  const [releases, setReleases] = useState<SoftwareReleaseCatalogItem[]>([]);
  const [tenants, setTenants] = useState<TenantMetadata[]>([]);
  const [posProfiles, setPosProfiles] = useState<PosProfileDefinition[]>([]);
  const [businessProfiles, setBusinessProfiles] = useState<BusinessProfilePresetDefinition[]>([]);

  useEffect(() => {
    document.documentElement.setAttribute("data-theme", theme);
    localStorage.setItem(THEME_KEY, theme);
  }, [theme]);

  useEffect(() => {
    if (!adminToken) return;
    const ms = Math.max(5, sessionTimeoutMinutes) * 60 * 1000;
    const timer = setTimeout(() => {
      setAdminToken("");
      setAdminUser("");
    }, ms);
    return () => clearTimeout(timer);
  }, [adminToken, sessionTimeoutMinutes]);

  async function loadOpsWorkspace(token = adminToken) {
    if (!token) return;
    const h = { Authorization: `Bearer ${token}` };
    const [setR, reqR, relR, tenR, posR, bpR] = await Promise.all([
      fetch("/api/v1/admin/settings", { headers: h }),
      fetch("/api/v1/admin/license-requests", { headers: h }),
      fetch("/api/v1/admin/software-releases", { headers: h }),
      fetch("/api/v1/admin/tenants", { headers: h }),
      fetch("/api/v1/catalog/pos-profiles"),
      fetch("/api/v1/catalog/business-profiles")
    ]);

    if (setR.status === 401 || reqR.status === 401) {
      setAdminToken("");
      return;
    }

    if (setR.ok) setSettings((await setR.json()) as PlatformSettingsSpec);
    if (reqR.ok) setRequests((await reqR.json()) as AdminLicenseRequestItem[]);
    if (relR.ok) setReleases((await relR.json()) as SoftwareReleaseCatalogItem[]);
    if (tenR.ok) setTenants((await tenR.json()) as TenantMetadata[]);
    if (posR.ok) setPosProfiles((await posR.json()) as PosProfileDefinition[]);
    if (bpR.ok) setBusinessProfiles((await bpR.json()) as BusinessProfilePresetDefinition[]);
  }

  useEffect(() => {
    if (adminToken) {
      void loadOpsWorkspace(adminToken);
    }
  }, [adminToken]);

  return (
    <div className="app-shell">
      <div className="container">
        <header className="topbar">
          <div className="brand-lockup">
            <img src="/pinnacle-wordmark-horizontal.svg" alt="PINNACLE Ops" className="brand-logo" />
            <span className="pill warn">Isolated Admin Operations</span>
          </div>

          {adminToken && (
            <nav className="nav-pills">
              <button type="button" className={`nav-pill ${tab === "queue" ? "active" : ""}`} onClick={() => setTab("queue")}>
                Approvals &amp; Licenses ({requests.filter((r) => r.status === "PENDING_APPROVAL").length})
              </button>
              <button type="button" className={`nav-pill ${tab === "releases" ? "active" : ""}`} onClick={() => setTab("releases")}>
                Releases &amp; Tenants
              </button>
            </nav>
          )}

          <div className="toolbar-actions">
            <button
              type="button"
              className="theme-btn"
              onClick={() => setTheme((p) => (p === "light" ? "dark" : "light"))}
            >
              {theme === "light" ? "Dark Mode" : "Light Mode"}
            </button>
            {adminToken && (
              <button
                type="button"
                className="btn btn-secondary"
                onClick={() => {
                  setAdminToken("");
                  setAdminUser("");
                }}
              >
                Lock &amp; Sign Out ({adminUser})
              </button>
            )}
          </div>
        </header>

        {!adminToken ? (
          <AdminAuthGate
            onAuthenticated={(tok, uname, timeoutMin) => {
              setAdminToken(tok);
              setAdminUser(uname);
              setSessionTimeoutMinutes(timeoutMin);
            }}
          />
        ) : tab === "queue" ? (
          <LicenseQueueView
            adminToken={adminToken}
            settings={settings}
            requests={requests}
            posProfiles={posProfiles}
            onRefresh={() => loadOpsWorkspace(adminToken)}
          />
        ) : (
          <ReleasesAndTenantsView
            adminToken={adminToken}
            releases={releases}
            tenants={tenants}
            businessProfiles={businessProfiles}
            onRefresh={() => loadOpsWorkspace(adminToken)}
          />
        )}
      </div>
    </div>
  );
}
