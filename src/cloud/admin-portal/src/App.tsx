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

import { useEffect, useState, type FormEvent } from "react";
import { ClientDownloadsView } from "./ClientDownloadsView";
import { OwnerCloudDashboardView } from "./OwnerCloudDashboardView";
import {
  ALL_MODULE_FLAGS,
  MODULE_LABELS,
  type HeartbeatSummary,
  type JurisdictionPack,
  type PaymentProviderSpec,
  type PosProfileDefinition,
  type ReleaseArtifact,
  type TenantMetadata,
  type ThemeMode
} from "./types";

type PortalSurface = "admin" | "owner_cloud" | "downloads";
type AdminTab = "tenants" | "entitlements" | "architecture" | "releases";

const ADMIN_TOKEN_KEY = "pinnacle_platform_admin_jwt";
const THEME_STORAGE_KEY = "pinnacle_ui_theme";

function detectInitialSurface(): PortalSurface {
  if (typeof window === "undefined") return "admin";
  const path = window.location.pathname.toLowerCase();
  if (path.includes("owner-dashboard")) return "owner_cloud";
  if (path.includes("download-client") || path.includes("install-apps")) return "downloads";
  return "admin";
}

function getInitialTheme(): ThemeMode {
  if (typeof window === "undefined") return "light";
  const saved = localStorage.getItem(THEME_STORAGE_KEY);
  if (saved === "light" || saved === "dark") return saved;
  return window.matchMedia?.("(prefers-color-scheme: dark)").matches ? "dark" : "light";
}

export function App() {
  const [theme, setTheme] = useState<ThemeMode>(getInitialTheme);
  const [surface, setSurface] = useState<PortalSurface>(detectInitialSurface);
  const [token, setToken] = useState<string>(() => sessionStorage.getItem(ADMIN_TOKEN_KEY) ?? "");
  const [username, setUsername] = useState("");
  const [password, setPassword] = useState("");
  const [totpCode, setTotpCode] = useState("");
  const [activeTab, setActiveTab] = useState<AdminTab>("tenants");
  const [statusMessage, setStatusMessage] = useState<string>("");
  const [errorMessage, setErrorMessage] = useState<string>("");

  const [jurisdictions, setJurisdictions] = useState<JurisdictionPack[]>([]);
  const [posProfiles, setPosProfiles] = useState<PosProfileDefinition[]>([]);
  const [providers, setProviders] = useState<PaymentProviderSpec[]>([]);
  const [tenants, setTenants] = useState<TenantMetadata[]>([]);
  const [heartbeats, setHeartbeats] = useState<HeartbeatSummary[]>([]);
  const [releases, setReleases] = useState<ReleaseArtifact[]>([]);

  // Tenant Onboarding State
  const [legalName, setLegalName] = useState("");
  const [brandName, setBrandName] = useState("");
  const [countryCode, setCountryCode] = useState("IN");
  const [stateOrRegion, setStateOrRegion] = useState("Karnataka");
  const [jurisdictionPackId, setJurisdictionPackId] = useState("");
  const [signupPosProfile, setSignupPosProfile] = useState("FULL_DINE_IN_TABLE");
  const [complianceAccepted, setComplianceAccepted] = useState(false);

  // Entitlement & POS Type Approval State
  const [entTenantId, setEntTenantId] = useState("");
  const [entOutletId, setEntOutletId] = useState("");
  const [entPosProfile, setEntPosProfile] = useState("FULL_DINE_IN_TABLE");
  const [selectedModules, setSelectedModules] = useState<string[]>([
    "pos_core", "kds", "menu_media", "qr_ordering", "ebill"
  ]);
  const [validDays, setValidDays] = useState(365);
  const [offlineMaxDays, setOfflineMaxDays] = useState(7);
  const [issuedBundlePreview, setIssuedBundlePreview] = useState<string>("");

  // Owner Account Creation Modal / Inline Drawer State
  const [ownerModalTenantId, setOwnerModalTenantId] = useState<string>("");
  const [ownerCredUser, setOwnerCredUser] = useState("");
  const [ownerCredPass, setOwnerCredPass] = useState("");

  // Add Branch Outlet Inline State
  const [branchTenantId, setBranchTenantId] = useState<string>("");
  const [branchCode, setBranchCode] = useState("");
  const [branchName, setBranchName] = useState("");
  const [branchPosProfile, setBranchPosProfile] = useState("QUICK_SERVICE_COUNTER");

  useEffect(() => {
    document.documentElement.setAttribute("data-theme", theme);
    localStorage.setItem(THEME_STORAGE_KEY, theme);
  }, [theme]);

  useEffect(() => {
    void fetchPublicCatalogs();
    if (token) {
      void refreshDashboard(token);
    }
  }, []);

  async function fetchPublicCatalogs() {
    try {
      const [jurs, profs, pays] = await Promise.all([
        fetch("/api/v1/catalog/jurisdictions").then((r) => r.json() as Promise<JurisdictionPack[]>),
        fetch("/api/v1/catalog/pos-profiles").then((r) => r.json() as Promise<PosProfileDefinition[]>),
        fetch("/api/v1/catalog/payment-providers").then((r) => r.json() as Promise<PaymentProviderSpec[]>)
      ]);
      setJurisdictions(jurs);
      setPosProfiles(profs);
      setProviders(pays);
      if (jurs.length > 0 && !jurisdictionPackId) {
        setJurisdictionPackId(jurs[0].packId);
      }
    } catch {
      // Non-blocking fallback
    }
  }

  async function apiFetch<T>(url: string, init?: RequestInit, activeToken = token): Promise<T> {
    const headers: Record<string, string> = {
      "Content-Type": "application/json",
      ...(activeToken ? { Authorization: `Bearer ${activeToken}` } : {})
    };
    const resp = await fetch(url, { ...init, headers });
    if (!resp.ok) {
      const errText = await resp.text();
      throw new Error(errText || `HTTP ${resp.status}`);
    }
    return (await resp.json()) as T;
  }

  async function refreshDashboard(authToken = token) {
    if (!authToken) return;
    try {
      const [tList, hbList, relList] = await Promise.all([
        apiFetch<TenantMetadata[]>("/api/v1/admin/tenants", undefined, authToken),
        apiFetch<HeartbeatSummary[]>("/api/v1/admin/heartbeats", undefined, authToken),
        apiFetch<ReleaseArtifact[]>("/api/v1/admin/releases", undefined, authToken)
      ]);
      setTenants(tList);
      setHeartbeats(hbList);
      setReleases(relList);
      if (tList.length > 0 && !entTenantId) {
        setEntTenantId(tList[0].tenantId);
        setEntOutletId(tList[0].primaryOutletId);
        if (tList[0].posProfile) setEntPosProfile(tList[0].posProfile);
        if (tList[0].enabledModules?.length) setSelectedModules(tList[0].enabledModules);
      }
    } catch {
      sessionStorage.removeItem(ADMIN_TOKEN_KEY);
      setToken("");
    }
  }

  async function handleLogin(e: FormEvent) {
    e.preventDefault();
    setErrorMessage("");
    setStatusMessage("");
    try {
      const res = await apiFetch<{ accessToken: string }>("/api/v1/admin/auth/login", {
        method: "POST",
        body: JSON.stringify({ username, password, totpCode })
      });
      sessionStorage.setItem(ADMIN_TOKEN_KEY, res.accessToken);
      setToken(res.accessToken);
      setStatusMessage("Signed into PINNACLE SaaS Vendor Admin Console.");
      await refreshDashboard(res.accessToken);
    } catch {
      setErrorMessage("Invalid username, password, or 6-digit MFA code.");
    }
  }

  async function handleProvisionTenant(e: FormEvent) {
    e.preventDefault();
    setErrorMessage("");
    try {
      const created = await apiFetch<{ tenantId: string; primaryOutletId: string }>("/api/v1/onboarding/signup", {
        method: "POST",
        body: JSON.stringify({
          legalName,
          brandName,
          countryCode,
          stateOrRegion,
          jurisdictionPackId,
          complianceAccepted,
          posProfile: signupPosProfile
        })
      });
      setEntTenantId(created.tenantId);
      setEntOutletId(created.primaryOutletId);
      setEntPosProfile(signupPosProfile);
      setLegalName("");
      setBrandName("");
      setStatusMessage(`Licensed restaurant "${brandName}" created (${signupPosProfile}). Approve features or create owner login below.`);
      await refreshDashboard();
    } catch (err) {
      setErrorMessage(err instanceof Error ? err.message : "Provisioning failed.");
    }
  }

  async function handleIssueBundle(e: FormEvent) {
    e.preventDefault();
    setErrorMessage("");
    try {
      const res = await apiFetch<unknown>("/api/v1/admin/entitlements/issue", {
        method: "POST",
        body: JSON.stringify({
          tenantId: entTenantId,
          outletId: entOutletId,
          posProfile: entPosProfile,
          enabledModules: selectedModules,
          roleDeviceLimits: { Owner: 2, Manager: 4, Cashier: 4, Captain: 8, KitchenStaff: 4, Employee: 40 },
          validDays,
          graceDays: 7,
          offlineMaxDays
        })
      });
      setIssuedBundlePreview(JSON.stringify(res, null, 2));
      setStatusMessage(`Signed & pushed active license (${entPosProfile}, ${selectedModules.length} features approved).`);
      await refreshDashboard();
    } catch (err) {
      setErrorMessage(err instanceof Error ? err.message : "Failed to issue entitlement bundle.");
    }
  }

  async function handleRevokeTenant(tenantId: string, brand: string) {
    const reason = window.prompt(`Enter revocation reason for "${brand}" (blocks local restaurant software on next sync):`, "Subscription suspended / unpaid invoice");
    if (reason === null) return;
    setErrorMessage("");
    try {
      await apiFetch(`/api/v1/admin/tenants/${tenantId}/revoke`, {
        method: "POST",
        body: JSON.stringify({ reason })
      });
      setStatusMessage(`REVOKED access for "${brand}". Their local POS/Menu terminals will lock immediately upon check-in.`);
      await refreshDashboard();
    } catch (err) {
      setErrorMessage(err instanceof Error ? err.message : "Failed to revoke tenant.");
    }
  }

  async function handleRestoreTenant(tenantId: string, brand: string) {
    setErrorMessage("");
    try {
      await apiFetch(`/api/v1/admin/tenants/${tenantId}/restore`, { method: "POST" });
      setStatusMessage(`Restored active access for "${brand}".`);
      await refreshDashboard();
    } catch (err) {
      setErrorMessage(err instanceof Error ? err.message : "Failed to restore tenant.");
    }
  }

  async function handleDownloadTenantLicense(tenantId: string, brand: string) {
    setErrorMessage("");
    try {
      const data = await apiFetch<unknown>(`/api/v1/admin/tenants/${tenantId}/activation-kit`);
      const blob = new Blob([JSON.stringify(data, null, 2)], { type: "application/json" });
      const url = URL.createObjectURL(blob);
      const a = document.createElement("a");
      a.href = url;
      a.download = `pinnacle-license-${brand.toLowerCase().replace(/[^a-z0-9]+/g, "-")}.json`;
      document.body.appendChild(a);
      a.click();
      a.remove();
      URL.revokeObjectURL(url);
      setStatusMessage(`Downloaded signed license activation file for "${brand}".`);
    } catch (err) {
      setErrorMessage(err instanceof Error ? err.message : "Failed generating activation kit.");
    }
  }

  async function handleSaveOwnerAccount(e: FormEvent) {
    e.preventDefault();
    setErrorMessage("");
    try {
      await apiFetch(`/api/v1/admin/tenants/${ownerModalTenantId}/owner-account`, {
        method: "POST",
        body: JSON.stringify({
          username: ownerCredUser,
          password: ownerCredPass,
          displayName: "Restaurant Owner"
        })
      });
      setStatusMessage(`Created Owner Cloud Login "${ownerCredUser}". They can now sign in at Cloud Owner Portal!`);
      setOwnerModalTenantId("");
      setOwnerCredUser("");
      setOwnerCredPass("");
      await refreshDashboard();
    } catch (err) {
      setErrorMessage(err instanceof Error ? err.message : "Could not save owner credentials.");
    }
  }

  async function handleAddBranchOutlet(e: FormEvent) {
    e.preventDefault();
    setErrorMessage("");
    try {
      await apiFetch(`/api/v1/admin/tenants/${branchTenantId}/outlets`, {
        method: "POST",
        body: JSON.stringify({
          outletCode: branchCode,
          displayName: branchName,
          posProfile: branchPosProfile
        })
      });
      setStatusMessage(`Added new branch outlet "${branchName}" (${branchCode}) with POS Edition ${branchPosProfile}.`);
      setBranchTenantId("");
      setBranchCode("");
      setBranchName("");
      await refreshDashboard();
    } catch (err) {
      setErrorMessage(err instanceof Error ? err.message : "Could not create branch outlet.");
    }
  }

  const activeTenantsCount = tenants.filter((t) => (t.licenseStatus ?? "ACTIVE") === "ACTIVE").length;
  const revokedTenantsCount = tenants.filter((t) => t.licenseStatus === "REVOKED").length;

  return (
    <div className="pnc-shell">
      <header className="pnc-topbar">
        <div style={{ display: "flex", alignItems: "center", gap: 14, flexWrap: "wrap" }}>
          <img
            src="/pinnacle-wordmark-horizontal.svg"
            alt="PINNACLE"
            style={{
              height: 38,
              filter: theme === "light" ? "brightness(0.25) contrast(1.4)" : "none",
              transition: "filter 240ms ease"
            }}
          />
          <nav className="pnc-pill-nav">
            <button
              type="button"
              className={`pnc-pill ${surface === "admin" ? "pnc-pill-active" : ""}`}
              onClick={() => setSurface("admin")}
            >
              SaaS Admin Console
            </button>
            <button
              type="button"
              className={`pnc-pill ${surface === "owner_cloud" ? "pnc-pill-active" : ""}`}
              onClick={() => setSurface("owner_cloud")}
            >
              Cloud Owner Portal
            </button>
            <button
              type="button"
              className={`pnc-pill ${surface === "downloads" ? "pnc-pill-active" : ""}`}
              onClick={() => setSurface("downloads")}
            >
              Download Client &amp; APKs
            </button>
            <a href="/menu-studio/" className="pnc-pill">
              Restaurant Local Client &rarr;
            </a>
          </nav>
        </div>

        <button
          type="button"
          className="pnc-btn"
          onClick={() => setTheme(theme === "dark" ? "light" : "dark")}
          title="Switch between Light and Dark theme"
        >
          {theme === "dark" ? "Switch to Light Mode" : "Switch to Dark Mode"}
        </button>
      </header>

      <main className="pnc-container">
        {surface === "owner_cloud" && <OwnerCloudDashboardView />}
        {surface === "downloads" && <ClientDownloadsView />}

        {surface === "admin" && (
          <div className="pnc-animate-in">
            {statusMessage && <div className="pnc-toast">{statusMessage}</div>}
            {errorMessage && <div className="pnc-toast pnc-toast-danger">{errorMessage}</div>}

            {!token ? (
              <section className="pnc-card" style={{ maxWidth: 440, margin: "44px auto" }}>
                <span className="pnc-badge pnc-badge-accent">SAAS VENDOR CONTROL PLANE</span>
                <h1 style={{ marginTop: 12, marginBottom: 6, fontSize: 24 }}>Platform Admin MFA Sign-In</h1>
                <p style={{ marginTop: 0, fontSize: 13.5, color: "var(--pnc-text-muted)", lineHeight: 1.55 }}>
                  License new restaurants, approve POS editions &amp; features, manage remote owner access, or revoke software licenses instantly.
                </p>
                <form onSubmit={handleLogin} style={{ display: "grid", gap: 12 }}>
                  <input className="pnc-input" placeholder="Admin Username" value={username} onChange={(e) => setUsername(e.target.value)} required />
                  <input className="pnc-input" type="password" placeholder="Password" value={password} onChange={(e) => setPassword(e.target.value)} required />
                  <input className="pnc-input" placeholder="6-Digit MFA TOTP Code" value={totpCode} onChange={(e) => setTotpCode(e.target.value)} maxLength={6} required />
                  <button type="submit" className="pnc-btn pnc-btn-accent">Sign In to SaaS Admin Console</button>
                </form>
              </section>
            ) : (
              <>
                {/* Top KPIs */}
                <div className="pnc-kpi-grid pnc-stagger-1">
                  <div className="pnc-kpi">
                    <div className="pnc-kpi-label">Licensed Restaurants</div>
                    <div className="pnc-kpi-value">{tenants.length}</div>
                  </div>
                  <div className="pnc-kpi">
                    <div className="pnc-kpi-label">Active Licenses</div>
                    <div className="pnc-kpi-value" style={{ color: "var(--pnc-emerald)" }}>{activeTenantsCount}</div>
                  </div>
                  <div className="pnc-kpi">
                    <div className="pnc-kpi-label">Revoked / Suspended</div>
                    <div className="pnc-kpi-value" style={{ color: revokedTenantsCount > 0 ? "var(--pnc-danger)" : undefined }}>{revokedTenantsCount}</div>
                  </div>
                  <div className="pnc-kpi">
                    <div className="pnc-kpi-label">Signed App Releases</div>
                    <div className="pnc-kpi-value">{releases.length}</div>
                  </div>
                </div>

                {/* Admin Navigation Pills */}
                <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", flexWrap: "wrap", gap: 10, marginBottom: 18 }}>
                  <div className="pnc-pill-nav">
                    {([
                      ["tenants", "Restaurants & Kill-Switch"],
                      ["entitlements", "Approve POS & Features"],
                      ["architecture", "Shared DB Architecture & Payments"],
                      ["releases", "App Releases & Heartbeats"]
                    ] as const).map(([id, label]) => (
                      <button
                        key={id}
                        type="button"
                        className={`pnc-pill ${activeTab === id ? "pnc-pill-active" : ""}`}
                        onClick={() => setActiveTab(id)}
                      >
                        {label}
                      </button>
                    ))}
                  </div>
                  <button
                    type="button"
                    className="pnc-btn pnc-btn-danger"
                    onClick={() => {
                      sessionStorage.removeItem(ADMIN_TOKEN_KEY);
                      setToken("");
                    }}
                  >
                    Lock Admin Console
                  </button>
                </div>

                {/* TAB 1: RESTAURANTS & KILL-SWITCH */}
                {activeTab === "tenants" && (
                  <>
                    <section className="pnc-card pnc-stagger-2">
                      <h2 style={{ marginTop: 0, fontSize: 18 }}>License New Restaurant Client</h2>
                      <form onSubmit={handleProvisionTenant} style={{ display: "grid", gridTemplateColumns: "repeat(auto-fit, minmax(220px, 1fr))", gap: 12 }}>
                        <input className="pnc-input" placeholder="Legal Entity Name (e.g. Spice Route Pvt Ltd)" value={legalName} onChange={(e) => setLegalName(e.target.value)} required />
                        <input className="pnc-input" placeholder="Restaurant Brand Name" value={brandName} onChange={(e) => setBrandName(e.target.value)} required />
                        <input className="pnc-input" placeholder="Country Code (IN, US, DE, SA)" value={countryCode} onChange={(e) => setCountryCode(e.target.value)} maxLength={2} required />
                        <input className="pnc-input" placeholder="State / City" value={stateOrRegion} onChange={(e) => setStateOrRegion(e.target.value)} required />
                        <select className="pnc-select" value={jurisdictionPackId} onChange={(e) => setJurisdictionPackId(e.target.value)} required>
                          <option value="">-- Select Compliance &amp; Tax Pack --</option>
                          {jurisdictions.map((j) => (
                            <option key={j.packId} value={j.packId}>{j.packId} — {j.displayName}</option>
                          ))}
                        </select>
                        <select className="pnc-select" value={signupPosProfile} onChange={(e) => setSignupPosProfile(e.target.value)}>
                          {posProfiles.map((p) => (
                            <option key={p.id} value={p.id}>POS: {p.displayName}</option>
                          ))}
                        </select>
                        <label style={{ display: "flex", alignItems: "center", gap: 8, fontSize: 13, gridColumn: "1 / -1", color: "var(--pnc-text-secondary)" }}>
                          <input type="checkbox" checked={complianceAccepted} onChange={(e) => setComplianceAccepted(e.target.checked)} />
                          Confirm restaurant jurisdiction tax, food safety, and data-residency terms
                        </label>
                        <button type="submit" className="pnc-btn pnc-btn-accent" style={{ gridColumn: "1 / -1" }}>
                          Create Restaurant License &amp; Primary Outlet
                        </button>
                      </form>
                    </section>

                    {ownerModalTenantId && (
                      <section className="pnc-card" style={{ borderColor: "var(--pnc-border-strong)" }}>
                        <h3 style={{ marginTop: 0 }}>Assign Restaurant Owner Cloud Portal Account</h3>
                        <p style={{ fontSize: 13, color: "var(--pnc-text-muted)", marginTop: 0 }}>
                          This lets the restaurant owner log into <strong>Cloud Owner Portal</strong> to monitor all branches remotely.
                        </p>
                        <form onSubmit={handleSaveOwnerAccount} style={{ display: "flex", gap: 10, flexWrap: "wrap" }}>
                          <input className="pnc-input" style={{ maxWidth: 240 }} placeholder="Owner Username / Email" value={ownerCredUser} onChange={(e) => setOwnerCredUser(e.target.value)} required />
                          <input className="pnc-input" style={{ maxWidth: 220 }} type="password" placeholder="Password (min 6 chars)" value={ownerCredPass} onChange={(e) => setOwnerCredPass(e.target.value)} required />
                          <button type="submit" className="pnc-btn pnc-btn-accent">Save Owner Login</button>
                          <button type="button" className="pnc-btn" onClick={() => setOwnerModalTenantId("")}>Cancel</button>
                        </form>
                      </section>
                    )}

                    {branchTenantId && (
                      <section className="pnc-card" style={{ borderColor: "var(--pnc-border-strong)" }}>
                        <h3 style={{ marginTop: 0 }}>Add New Branch Outlet</h3>
                        <form onSubmit={handleAddBranchOutlet} style={{ display: "flex", gap: 10, flexWrap: "wrap" }}>
                          <input className="pnc-input" style={{ maxWidth: 160 }} placeholder="Code (e.g. BLR-02)" value={branchCode} onChange={(e) => setBranchCode(e.target.value)} required />
                          <input className="pnc-input" style={{ maxWidth: 240 }} placeholder="Branch Name" value={branchName} onChange={(e) => setBranchName(e.target.value)} required />
                          <select className="pnc-select" style={{ maxWidth: 250 }} value={branchPosProfile} onChange={(e) => setBranchPosProfile(e.target.value)}>
                            {posProfiles.map((p) => (
                              <option key={p.id} value={p.id}>{p.displayName}</option>
                            ))}
                          </select>
                          <button type="submit" className="pnc-btn pnc-btn-accent">Add Branch</button>
                          <button type="button" className="pnc-btn" onClick={() => setBranchTenantId("")}>Cancel</button>
                        </form>
                      </section>
                    )}

                    <section className="pnc-card pnc-stagger-3">
                      <h2 style={{ marginTop: 0, fontSize: 18 }}>Licensed Restaurants &amp; Remote Kill-Switch</h2>
                      <div style={{ display: "grid", gap: 14 }}>
                        {tenants.map((t) => {
                          const revoked = t.licenseStatus === "REVOKED";
                          return (
                            <div
                              key={t.tenantId}
                              style={{
                                padding: 16,
                                borderRadius: 14,
                                background: "var(--pnc-surface-muted)",
                                border: `1px solid ${revoked ? "rgba(220,38,38,0.45)" : "var(--pnc-border)"}`
                              }}
                            >
                              <div style={{ display: "flex", justifyContent: "space-between", alignItems: "flex-start", flexWrap: "wrap", gap: 12 }}>
                                <div>
                                  <div style={{ display: "flex", alignItems: "center", gap: 10, flexWrap: "wrap" }}>
                                    <strong style={{ fontSize: 16 }}>{t.brandName}</strong>
                                    <span className={`pnc-badge ${revoked ? "pnc-badge-revoked" : "pnc-badge-active"}`}>
                                      <span className="pnc-dot-pulse" />
                                      {revoked ? "REVOKED (LOCKED)" : "LICENSE ACTIVE"}
                                    </span>
                                    <span className="pnc-badge pnc-badge-accent">{t.posProfile ?? "FULL_DINE_IN_TABLE"}</span>
                                  </div>
                                  <div style={{ fontSize: 12.5, color: "var(--pnc-text-muted)", marginTop: 5 }}>
                                    {t.legalName} &bull; {t.countryCode}/{t.stateOrRegion} &bull; Outlets: <strong>{t.outletCount}</strong>
                                    {t.ownerUsername ? <> &bull; Owner Login: <code>{t.ownerUsername}</code></> : " • Owner login not assigned"}
                                  </div>
                                  {revoked && t.revocationReason && (
                                    <div style={{ fontSize: 12, color: "var(--pnc-danger)", marginTop: 4 }}>
                                      Reason: {t.revocationReason}
                                    </div>
                                  )}
                                </div>

                                <div style={{ display: "flex", gap: 8, flexWrap: "wrap" }}>
                                  <button
                                    type="button"
                                    className="pnc-btn pnc-btn-accent"
                                    onClick={() => {
                                      setEntTenantId(t.tenantId);
                                      setEntOutletId(t.primaryOutletId);
                                      if (t.posProfile) setEntPosProfile(t.posProfile);
                                      if (t.enabledModules?.length) setSelectedModules(t.enabledModules);
                                      setActiveTab("entitlements");
                                    }}
                                  >
                                    Features &amp; POS Type
                                  </button>
                                  <button
                                    type="button"
                                    className="pnc-btn"
                                    onClick={() => setOwnerModalTenantId(t.tenantId)}
                                  >
                                    {t.ownerUsername ? "Reset Owner Login" : "Create Owner Login"}
                                  </button>
                                  <button
                                    type="button"
                                    className="pnc-btn"
                                    onClick={() => setBranchTenantId(t.tenantId)}
                                  >
                                    + Add Branch
                                  </button>
                                  <button
                                    type="button"
                                    className="pnc-btn"
                                    onClick={() => void handleDownloadTenantLicense(t.tenantId, t.brandName)}
                                  >
                                    Download .json Key
                                  </button>
                                  {revoked ? (
                                    <button
                                      type="button"
                                      className="pnc-btn pnc-btn-emerald"
                                      onClick={() => void handleRestoreTenant(t.tenantId, t.brandName)}
                                    >
                                      Restore Access
                                    </button>
                                  ) : (
                                    <button
                                      type="button"
                                      className="pnc-btn pnc-btn-danger"
                                      onClick={() => void handleRevokeTenant(t.tenantId, t.brandName)}
                                    >
                                      Revoke Access
                                    </button>
                                  )}
                                </div>
                              </div>
                            </div>
                          );
                        })}
                      </div>
                    </section>
                  </>
                )}

                {/* TAB 2: POS TYPE & FEATURE APPROVALS */}
                {activeTab === "entitlements" && (
                  <section className="pnc-card">
                    <h2 style={{ marginTop: 0 }}>Approve POS Edition, Features &amp; Offline Lease Rules</h2>
                    <form onSubmit={handleIssueBundle} style={{ display: "grid", gap: 16 }}>
                      <div style={{ display: "grid", gridTemplateColumns: "repeat(auto-fit, minmax(220px, 1fr))", gap: 12 }}>
                        <div>
                          <label style={{ fontSize: 12, color: "var(--pnc-text-muted)", display: "block", marginBottom: 4 }}>Select Licensed Restaurant</label>
                          <select
                            className="pnc-select"
                            value={entTenantId}
                            onChange={(e) => {
                              const picked = tenants.find((t) => t.tenantId === e.target.value);
                              setEntTenantId(e.target.value);
                              if (picked) {
                                setEntOutletId(picked.primaryOutletId);
                                if (picked.posProfile) setEntPosProfile(picked.posProfile);
                                if (picked.enabledModules?.length) setSelectedModules(picked.enabledModules);
                              }
                            }}
                          >
                            {tenants.map((t) => (
                              <option key={t.tenantId} value={t.tenantId}>{t.brandName}</option>
                            ))}
                          </select>
                        </div>
                        <div>
                          <label style={{ fontSize: 12, color: "var(--pnc-text-muted)", display: "block", marginBottom: 4 }}>Target Outlet UUID</label>
                          <input className="pnc-input" value={entOutletId} onChange={(e) => setEntOutletId(e.target.value)} required />
                        </div>
                        <div>
                          <label style={{ fontSize: 12, color: "var(--pnc-text-muted)", display: "block", marginBottom: 4 }}>License Valid Days</label>
                          <input className="pnc-input" type="number" min={1} value={validDays} onChange={(e) => setValidDays(Number(e.target.value))} />
                        </div>
                        <div>
                          <label style={{ fontSize: 12, color: "var(--pnc-text-muted)", display: "block", marginBottom: 4 }}>Max Offline Days Before Cloud Re-Check</label>
                          <input className="pnc-input" type="number" min={1} max={90} value={offlineMaxDays} onChange={(e) => setOfflineMaxDays(Number(e.target.value))} />
                        </div>
                      </div>

                      <div>
                        <div style={{ fontSize: 13, fontWeight: 700, marginBottom: 8 }}>1. Choose Approved POS Edition Type:</div>
                        <div style={{ display: "grid", gridTemplateColumns: "repeat(auto-fit, minmax(220px, 1fr))", gap: 10 }}>
                          {posProfiles.map((prof) => {
                            const active = entPosProfile === prof.id;
                            return (
                              <button
                                type="button"
                                key={prof.id}
                                onClick={() => {
                                  setEntPosProfile(prof.id);
                                  setSelectedModules(prof.recommendedModules);
                                }}
                                style={{
                                  textAlign: "left",
                                  padding: 13,
                                  borderRadius: 13,
                                  border: `1.5px solid ${active ? "var(--pnc-accent)" : "var(--pnc-border)"}`,
                                  background: active ? "var(--pnc-accent-soft)" : "var(--pnc-surface-muted)",
                                  color: "var(--pnc-text)",
                                  cursor: "pointer"
                                }}
                              >
                                <div style={{ fontWeight: 700, fontSize: 13.5 }}>{prof.displayName}</div>
                                <div style={{ fontSize: 11.5, color: "var(--pnc-text-muted)", marginTop: 4 }}>{prof.description}</div>
                              </button>
                            );
                          })}
                        </div>
                      </div>

                      <div>
                        <div style={{ fontSize: 13, fontWeight: 700, marginBottom: 8 }}>2. Toggle Approved Software Features:</div>
                        <div style={{ display: "grid", gridTemplateColumns: "repeat(auto-fit, minmax(220px, 1fr))", gap: 10 }}>
                          {ALL_MODULE_FLAGS.map((mod) => {
                            const active = selectedModules.includes(mod);
                            return (
                              <div
                                key={mod}
                                role="button"
                                tabIndex={0}
                                className={`pnc-toggle-card ${active ? "is-on" : ""}`}
                                onClick={() => setSelectedModules(active ? selectedModules.filter((m) => m !== mod) : [...selectedModules, mod])}
                                onKeyDown={(e) => {
                                  if (e.key === "Enter" || e.key === " ") {
                                    setSelectedModules(active ? selectedModules.filter((m) => m !== mod) : [...selectedModules, mod]);
                                  }
                                }}
                              >
                                <div>
                                  <div style={{ fontSize: 13, fontWeight: 700 }}>{MODULE_LABELS[mod] ?? mod}</div>
                                  <div style={{ fontSize: 11, color: "var(--pnc-text-muted)" }}>{mod}</div>
                                </div>
                                <div className="pnc-switch-track">
                                  <div className="pnc-switch-thumb" />
                                </div>
                              </div>
                            );
                          })}
                        </div>
                      </div>

                      <button type="submit" className="pnc-btn pnc-btn-accent">
                        Sign Ed25519 License &amp; Activate Features
                      </button>
                    </form>

                    {issuedBundlePreview && (
                      <pre style={{ marginTop: 16, padding: 14, borderRadius: 12, background: "var(--pnc-input-bg)", border: "1px solid var(--pnc-border)", overflowX: "auto", fontSize: 12 }}>
                        {issuedBundlePreview}
                      </pre>
                    )}
                  </section>
                )}

                {/* TAB 3: SHARED CLOUD DB ARCHITECTURE + PAYMENTS */}
                {activeTab === "architecture" && (
                  <>
                    <section className="pnc-card">
                      <span className="pnc-badge pnc-badge-active">RECOMMENDED PRODUCTION DATABASE TOPOLOGY</span>
                      <h2 style={{ marginTop: 12, marginBottom: 8 }}>Shared Multi-Tenant Cloud DB + Compact Local Outbox</h2>
                      <div style={{ display: "grid", gridTemplateColumns: "repeat(auto-fit, minmax(270px, 1fr))", gap: 14, marginTop: 14 }}>
                        <div style={{ padding: 15, borderRadius: 14, background: "var(--pnc-surface-muted)", border: "1px solid var(--pnc-border)" }}>
                          <strong style={{ color: "var(--pnc-accent)" }}>1. Restaurant Local Mini-Store (Tiny &amp; Fast)</strong>
                          <p style={{ fontSize: 13, color: "var(--pnc-text-secondary)", lineHeight: 1.6 }}>
                            Stores only active Menu Catalog, Signed License Lease, live open orders, and a compact outbox queue (<code>local-outbox.json</code> / 25-row hot window). Never bloats local disks, and keeps billing working offline!
                          </p>
                        </div>
                        <div style={{ padding: 15, borderRadius: 14, background: "var(--pnc-surface-muted)", border: "1px solid var(--pnc-border)" }}>
                          <strong style={{ color: "var(--pnc-emerald)" }}>2. Background Outbox Sync &amp; Auto-Pruning</strong>
                          <p style={{ fontSize: 13, color: "var(--pnc-text-secondary)", lineHeight: 1.6 }}>
                            Settled local orders batch-push automatically over HTTPS to <code>/api/v1/owner/cloud/sync</code>. Once acknowledged by the Cloud DB, local synced rows older than the hot window are automatically pruned.
                          </p>
                        </div>
                        <div style={{ padding: 15, borderRadius: 14, background: "var(--pnc-surface-muted)", border: "1px solid var(--pnc-border)" }}>
                          <strong style={{ color: "var(--pnc-accent)" }}>3. Shared Cloud PG16 + Strict RLS Isolation</strong>
                          <p style={{ fontSize: 13, color: "var(--pnc-text-secondary)", lineHeight: 1.6 }}>
                            One shared PostgreSQL 16 database serves all restaurant clients using PostgreSQL <code>FORCE ROW LEVEL SECURITY</code> on <code>tenant_id</code>. Owners track every branch remotely in Cloud Owner Portal without cross-tenant leaks.
                          </p>
                        </div>
                      </div>
                    </section>

                    <section className="pnc-card">
                      <h2 style={{ marginTop: 0 }}>Payment Terminal Drivers Catalog</h2>
                      <div style={{ display: "grid", gap: 10 }}>
                        {providers.map((p) => (
                          <div key={p.providerId} style={{ padding: 14, borderRadius: 12, background: "var(--pnc-surface-muted)", border: "1px solid var(--pnc-border)" }}>
                            <div style={{ fontWeight: 700 }}>{p.displayName} ({p.providerId})</div>
                            <div style={{ fontSize: 12.5, color: "var(--pnc-text-muted)", marginTop: 4 }}>
                              Jurisdictions: {p.supportedJurisdictions.join(", ")} &bull; Modes: {p.supportedModes.join(", ")}
                            </div>
                          </div>
                        ))}
                      </div>
                    </section>
                  </>
                )}

                {/* TAB 4: RELEASES & HEARTBEATS */}
                {activeTab === "releases" && (
                  <div style={{ display: "grid", gap: 16 }}>
                    <section className="pnc-card">
                      <h2 style={{ marginTop: 0 }}>Signed Client &amp; Android OTA Releases</h2>
                      <table className="pnc-table">
                        <thead>
                          <tr><th>Channel</th><th>Platform</th><th>Version</th><th>SHA-256 Digest</th></tr>
                        </thead>
                        <tbody>
                          {releases.map((r) => (
                            <tr key={r.releaseId}>
                              <td><span className="pnc-badge pnc-badge-accent">{r.channel}</span></td>
                              <td style={{ fontWeight: 600 }}>{r.platform}</td>
                              <td>v{r.version}</td>
                              <td style={{ fontFamily: "monospace" }}>{r.sha256Hex.slice(0, 24)}...</td>
                            </tr>
                          ))}
                        </tbody>
                      </table>
                    </section>

                    <section className="pnc-card">
                      <h2 style={{ marginTop: 0 }}>Recent Restaurant License Heartbeats</h2>
                      {heartbeats.length === 0 ? (
                        <p style={{ color: "var(--pnc-text-muted)" }}>No client lease check-ins recorded yet.</p>
                      ) : (
                        <table className="pnc-table">
                          <thead>
                            <tr><th>Outlet UUID</th><th>App Version</th><th>Mode</th><th>Checked In UTC</th></tr>
                          </thead>
                          <tbody>
                            {heartbeats.map((h) => (
                              <tr key={h.heartbeatId}>
                                <td style={{ fontFamily: "monospace" }}>{h.outletId}</td>
                                <td>{h.appVersion}</td>
                                <td>{h.dataBoundaryMode}</td>
                                <td>{new Date(h.receivedAtUtc).toLocaleString()}</td>
                              </tr>
                            ))}
                          </tbody>
                        </table>
                      )}
                    </section>
                  </div>
                )}
              </>
            )}
          </div>
        )}
      </main>
    </div>
  );
}
