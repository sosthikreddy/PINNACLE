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

import { useState, type FormEvent } from "react";
import {
  ALL_MODULE_FLAGS,
  type HeartbeatSummary,
  type JurisdictionPack,
  type PaymentProviderSpec,
  type ReleaseArtifact,
  type TenantMetadata
} from "./types";

type AdminTab = "tenants" | "entitlements" | "payments" | "releases" | "heartbeats";

export function App() {
  const [token, setToken] = useState<string>("");
  const [username, setUsername] = useState("");
  const [password, setPassword] = useState("");
  const [totpCode, setTotpCode] = useState("");
  const [activeTab, setActiveTab] = useState<AdminTab>("tenants");
  const [statusMessage, setStatusMessage] = useState<string>("");

  const [jurisdictions, setJurisdictions] = useState<JurisdictionPack[]>([]);
  const [providers, setProviders] = useState<PaymentProviderSpec[]>([]);
  const [tenants, setTenants] = useState<TenantMetadata[]>([]);
  const [heartbeats, setHeartbeats] = useState<HeartbeatSummary[]>([]);
  const [releases, setReleases] = useState<ReleaseArtifact[]>([]);

  // Explicit Signup Location & Compliance State (Zero silent defaults)
  const [legalName, setLegalName] = useState("");
  const [brandName, setBrandName] = useState("");
  const [countryCode, setCountryCode] = useState("");
  const [stateOrRegion, setStateOrRegion] = useState("");
  const [jurisdictionPackId, setJurisdictionPackId] = useState("");
  const [complianceAccepted, setComplianceAccepted] = useState(false);

  // Entitlement Issuance State
  const [entTenantId, setEntTenantId] = useState("");
  const [entOutletId, setEntOutletId] = useState("");
  const [selectedModules, setSelectedModules] = useState<string[]>(["pos_core", "kds", "menu_media", "ebill"]);
  const [issuedBundlePreview, setIssuedBundlePreview] = useState<string>("");

  async function apiFetch<T>(url: string, init?: RequestInit): Promise<T> {
    const headers: Record<string, string> = {
      "Content-Type": "application/json",
      ...(token ? { Authorization: `Bearer ${token}` } : {})
    };
    const resp = await fetch(url, { ...init, headers });
    if (!resp.ok) {
      const errText = await resp.text();
      throw new Error(`HTTP ${resp.status}: ${errText}`);
    }
    return (await resp.json()) as T;
  }

  async function handleLogin(e: FormEvent) {
    e.preventDefault();
    try {
      const res = await apiFetch<{ accessToken: string }>("/api/v1/admin/auth/login", {
        method: "POST",
        body: JSON.stringify({ username, password, totpCode })
      });
      setToken(res.accessToken);
      setStatusMessage("Authenticated with MFA-verified Platform Admin session.");
      await refreshDashboard(res.accessToken);
    } catch (err) {
      setStatusMessage(err instanceof Error ? err.message : "Authentication failed.");
    }
  }

  async function refreshDashboard(authToken = token) {
    const headers = { Authorization: `Bearer ${authToken}` };
    const [jurs, pays, tList, hbList, relList] = await Promise.all([
      fetch("/api/v1/catalog/jurisdictions").then((r) => r.json() as Promise<JurisdictionPack[]>),
      fetch("/api/v1/catalog/payment-providers").then((r) => r.json() as Promise<PaymentProviderSpec[]>),
      fetch("/api/v1/admin/tenants", { headers }).then((r) => r.json() as Promise<TenantMetadata[]>),
      fetch("/api/v1/admin/heartbeats", { headers }).then((r) => r.json() as Promise<HeartbeatSummary[]>),
      fetch("/api/v1/admin/releases", { headers }).then((r) => r.json() as Promise<ReleaseArtifact[]>)
    ]);
    setJurisdictions(jurs);
    setProviders(pays);
    setTenants(tList);
    setHeartbeats(hbList);
    setReleases(relList);
  }

  async function handleProvisionTenant(e: FormEvent) {
    e.preventDefault();
    try {
      const created = await apiFetch<{ tenantId: string; primaryOutletId: string }>("/api/v1/onboarding/signup", {
        method: "POST",
        body: JSON.stringify({
          legalName,
          brandName,
          countryCode,
          stateOrRegion,
          jurisdictionPackId,
          complianceAccepted
        })
      });
      setEntTenantId(created.tenantId);
      setEntOutletId(created.primaryOutletId);
      setStatusMessage(`Provisioned tenant ${created.tenantId} (${jurisdictionPackId}, MODE_A local-only default).`);
      await refreshDashboard();
    } catch (err) {
      setStatusMessage(err instanceof Error ? err.message : "Tenant provisioning failed.");
    }
  }

  async function handleIssueBundle(e: FormEvent) {
    e.preventDefault();
    try {
      const res = await apiFetch<unknown>("/api/v1/admin/entitlements/issue", {
        method: "POST",
        body: JSON.stringify({
          tenantId: entTenantId,
          outletId: entOutletId,
          enabledModules: selectedModules,
          roleDeviceLimits: { Owner: 2, Manager: 2, Cashier: 4, Captain: 8, KitchenStaff: 4, Employee: 40 },
          validDays: 365,
          graceDays: 7
        })
      });
      setIssuedBundlePreview(JSON.stringify(res, null, 2));
      setStatusMessage("Issued Ed25519-signed offline entitlement bundle.");
    } catch (err) {
      setStatusMessage(err instanceof Error ? err.message : "Failed to issue entitlement bundle.");
    }
  }

  return (
    <div style={{ minHeight: "100vh", background: "#0F172A", color: "#F8FAFC", fontFamily: "Segoe UI, Inter, sans-serif" }}>
      <header style={{ display: "flex", alignItems: "center", justifyContent: "space-between", flexWrap: "wrap", gap: 12, padding: "16px 28px", borderBottom: "1px solid rgba(212,175,55,0.28)", background: "#090E1A" }}>
        <img src="/pinnacle-wordmark-horizontal.svg" alt="PINNACLE" style={{ height: 48 }} />
        <div style={{ display: "flex", alignItems: "center", gap: 10, flexWrap: "wrap" }}>
          <a href="/menu-studio/" style={{ ...tabBtnStyle, background: "#D4AF37", color: "#090E1A", textDecoration: "none", fontSize: 13 }}>
            Outlet Menu Studio (Bulk Upload / Edit)
          </a>
          <a href="/guest/" style={{ ...tabBtnStyle, background: "#1E293B", color: "#F8FAFC", textDecoration: "none", fontSize: 13 }}>
            Guest QR Menu
          </a>
          <a href="/install-apps/" style={{ ...tabBtnStyle, background: "#1E293B", color: "#F8FAFC", textDecoration: "none", fontSize: 13 }}>
            Phone &amp; New PC Setup
          </a>
          <span style={{ fontSize: 12, color: "#D4AF37", fontWeight: 600 }}>
            CONTROL PLANE ONLY
          </span>
        </div>
      </header>

      <main style={{ maxWidth: 1120, margin: "0 auto", padding: "28px 20px" }}>
        {statusMessage && (
          <div style={{ padding: "10px 14px", marginBottom: 18, borderRadius: 8, background: "#1E293B", border: "1px solid #D4AF37", color: "#F3D37A" }}>
            {statusMessage}
          </div>
        )}

        {!token ? (
          <section style={{ maxWidth: 420, margin: "40px auto", background: "#1E293B", padding: 28, borderRadius: 12, border: "1px solid rgba(212,175,55,0.35)" }}>
            <h1 style={{ marginTop: 0, fontSize: 22, color: "#F8FAFC" }}>Platform Admin MFA Sign-In</h1>
            <form onSubmit={handleLogin} style={{ display: "grid", gap: 12 }}>
              <input placeholder="Admin Username" value={username} onChange={(e) => setUsername(e.target.value)} required style={inputStyle} />
              <input type="password" placeholder="Password" value={password} onChange={(e) => setPassword(e.target.value)} required style={inputStyle} />
              <input placeholder="6-Digit MFA TOTP Code" value={totpCode} onChange={(e) => setTotpCode(e.target.value)} maxLength={6} required style={inputStyle} />
              <button type="submit" style={goldBtnStyle}>Sign In to Control Plane</button>
            </form>
          </section>
        ) : (
          <>
            <nav style={{ display: "flex", gap: 10, marginBottom: 24, flexWrap: "wrap" }}>
              {(["tenants", "entitlements", "payments", "releases", "heartbeats"] as AdminTab[]).map((tab) => (
                <button
                  key={tab}
                  onClick={() => setActiveTab(tab)}
                  style={{
                    ...tabBtnStyle,
                    background: activeTab === tab ? "#D4AF37" : "#1E293B",
                    color: activeTab === tab ? "#090E1A" : "#F8FAFC"
                  }}
                >
                  {tab.toUpperCase()}
                </button>
              ))}
            </nav>

            {activeTab === "tenants" && (
              <section style={cardStyle}>
                <h2 style={{ marginTop: 0 }}>Provision Tenant (Mandatory Location & Compliance Selection)</h2>
                <form onSubmit={handleProvisionTenant} style={{ display: "grid", gridTemplateColumns: "1fr 1fr", gap: 12, marginBottom: 24 }}>
                  <input placeholder="Legal Entity Name" value={legalName} onChange={(e) => setLegalName(e.target.value)} required style={inputStyle} />
                  <input placeholder="Restaurant Brand Name" value={brandName} onChange={(e) => setBrandName(e.target.value)} required style={inputStyle} />
                  <input placeholder="Country ISO-2 (e.g., IN, US, DE, SA)" value={countryCode} onChange={(e) => setCountryCode(e.target.value)} maxLength={2} required style={inputStyle} />
                  <input placeholder="State / Region" value={stateOrRegion} onChange={(e) => setStateOrRegion(e.target.value)} required style={inputStyle} />
                  <select value={jurisdictionPackId} onChange={(e) => setJurisdictionPackId(e.target.value)} required style={inputStyle}>
                    <option value="">-- Select Mandatory Jurisdiction & Compliance Pack --</option>
                    {jurisdictions.map((j) => (
                      <option key={j.packId} value={j.packId}>{j.packId} — {j.displayName}</option>
                    ))}
                  </select>
                  <label style={{ display: "flex", alignItems: "center", gap: 8, fontSize: 14 }}>
                    <input type="checkbox" checked={complianceAccepted} onChange={(e) => setComplianceAccepted(e.target.checked)} />
                    Explicitly accept selected jurisdiction tax & privacy compliance rules
                  </label>
                  <button type="submit" style={{ ...goldBtnStyle, gridColumn: "span 2" }}>Provision Tenant & Primary Outlet (Mode A Default)</button>
                </form>

                <h3>Provisioned Tenants (Metadata Only)</h3>
                <table style={{ width: "100%", borderCollapse: "collapse", fontSize: 13 }}>
                  <thead>
                    <tr style={{ textAlign: "left", borderBottom: "1px solid #334155", color: "#D4AF37" }}>
                      <th>Brand</th><th>Location</th><th>Jurisdiction Pack</th><th>Data Mode</th><th>Outlets</th>
                    </tr>
                  </thead>
                  <tbody>
                    {tenants.map((t) => (
                      <tr key={t.tenantId} style={{ borderBottom: "1px solid #1E293B" }}>
                        <td>{t.brandName}</td>
                        <td>{t.countryCode} / {t.stateOrRegion}</td>
                        <td>{t.jurisdictionPackId}</td>
                        <td>{t.dataBoundaryMode}</td>
                        <td>{t.outletCount}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </section>
            )}

            {activeTab === "entitlements" && (
              <section style={cardStyle}>
                <h2 style={{ marginTop: 0 }}>Issue Ed25519 Signed Offline Entitlement Bundle</h2>
                <form onSubmit={handleIssueBundle} style={{ display: "grid", gap: 12 }}>
                  <input placeholder="Tenant UUID" value={entTenantId} onChange={(e) => setEntTenantId(e.target.value)} required style={inputStyle} />
                  <input placeholder="Outlet UUID" value={entOutletId} onChange={(e) => setEntOutletId(e.target.value)} required style={inputStyle} />
                  <div style={{ display: "flex", flexWrap: "wrap", gap: 8 }}>
                    {ALL_MODULE_FLAGS.map((mod) => {
                      const active = selectedModules.includes(mod);
                      return (
                        <button
                          type="button"
                          key={mod}
                          onClick={() => setSelectedModules(active ? selectedModules.filter((m) => m !== mod) : [...selectedModules, mod])}
                          style={{
                            padding: "6px 10px",
                            borderRadius: 6,
                            border: "1px solid #D4AF37",
                            background: active ? "#D4AF37" : "transparent",
                            color: active ? "#090E1A" : "#F8FAFC",
                            cursor: "pointer",
                            fontSize: 12
                          }}
                        >
                          {mod}
                        </button>
                      );
                    })}
                  </div>
                  <button type="submit" style={goldBtnStyle}>Sign & Issue Ed25519 Entitlement Bundle</button>
                </form>
                {issuedBundlePreview && (
                  <pre style={{ marginTop: 16, padding: 12, background: "#090E1A", borderRadius: 8, overflowX: "auto", fontSize: 12 }}>
                    {issuedBundlePreview}
                  </pre>
                )}
              </section>
            )}

            {activeTab === "payments" && (
              <section style={cardStyle}>
                <h2 style={{ marginTop: 0 }}>Regional & Compliance Payment Terminal Catalog</h2>
                {providers.map((p) => (
                  <div key={p.providerId} style={{ padding: 12, marginBottom: 10, borderRadius: 8, background: "#0F172A", border: "1px solid #334155" }}>
                    <div style={{ fontWeight: 700, color: "#F3D37A" }}>{p.displayName} ({p.providerId})</div>
                    <div style={{ fontSize: 13, marginTop: 4 }}>Jurisdictions: {p.supportedJurisdictions.join(", ")} | Modes: {p.supportedModes.join(", ")}</div>
                    <div style={{ fontSize: 12, color: "#94A3B8", marginTop: 4 }}>Driver: {p.driverType} | API Docs: {p.apiDocsUrl}</div>
                  </div>
                ))}
              </section>
            )}

            {activeTab === "releases" && (
              <section style={cardStyle}>
                <h2 style={{ marginTop: 0 }}>Signed OTA Release Artifacts</h2>
                {releases.length === 0 ? <p>No signed releases published yet.</p> : releases.map((r) => (
                  <div key={r.releaseId} style={{ padding: 10, borderBottom: "1px solid #334155", fontSize: 13 }}>
                    {r.channel} / {r.platform} / v{r.version} — SHA-256: {r.sha256Hex.slice(0, 16)}...
                  </div>
                ))}
              </section>
            )}

            {activeTab === "heartbeats" && (
              <section style={cardStyle}>
                <h2 style={{ marginTop: 0 }}>Anonymized License Heartbeats (Zero Restaurant PII)</h2>
                {heartbeats.length === 0 ? <p>No heartbeats recorded yet.</p> : heartbeats.map((h) => (
                  <div key={h.heartbeatId} style={{ padding: 10, borderBottom: "1px solid #334155", fontSize: 13 }}>
                    Outlet {h.outletId} — v{h.appVersion} ({h.dataBoundaryMode}) at {h.receivedAtUtc}
                  </div>
                ))}
              </section>
            )}
          </>
        )}
      </main>
    </div>
  );
}

const cardStyle = {
  background: "#1E293B",
  borderRadius: 12,
  padding: 24,
  border: "1px solid rgba(212,175,55,0.28)"
};

const inputStyle = {
  padding: "10px 12px",
  borderRadius: 8,
  border: "1px solid #334155",
  background: "#0F172A",
  color: "#F8FAFC",
  fontSize: 14
};

const goldBtnStyle = {
  padding: "11px 16px",
  borderRadius: 8,
  border: "none",
  background: "#D4AF37",
  color: "#090E1A",
  fontWeight: 700,
  cursor: "pointer"
};

const tabBtnStyle = {
  padding: "8px 14px",
  borderRadius: 8,
  border: "1px solid rgba(212,175,55,0.4)",
  fontWeight: 600,
  cursor: "pointer"
};
