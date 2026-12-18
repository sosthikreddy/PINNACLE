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

import React, { useEffect, useState } from "react";
import {
  fetchJurisdictions,
  fetchLicenseRequest,
  loginClient,
  registerClient
} from "../api";
import { AppLink, useCustomerRouter } from "../router";
import type { ClientSession, JurisdictionCatalogItem } from "../types";
import {
  AlertIcon,
  ArrowRightIcon,
  CheckCircleIcon,
  KeyIcon,
  ShieldCheckIcon
} from "./Icons";

const BrandAuthPane: React.FC<{ title: string; subtitle: string }> = ({ title, subtitle }) => (
  <aside className="pnc-auth-brand-pane">
    <div>
      <AppLink to="/" style={{ display: "inline-flex", alignItems: "center", gap: 10 }}>
        <img
          src="/pinnacle-favicon.svg"
          alt="PINNACLE"
          style={{ width: 32, height: 32 }}
        />
        <span style={{ fontWeight: 800, fontSize: 18, letterSpacing: "0.06em" }}>PINNACLE</span>
      </AppLink>

      <h1 style={{ color: "#ffffff", fontSize: 30, lineHeight: 1.15, marginTop: 32 }}>{title}</h1>
      <p style={{ color: "#cbd5e1", marginTop: 12, fontSize: 14.5 }}>{subtitle}</p>

      <div style={{ display: "flex", flexDirection: "column", gap: 14, marginTop: 32 }}>
        <div style={{ display: "flex", gap: 12, alignItems: "flex-start" }}>
          <ShieldCheckIcon size={20} />
          <div>
            <div style={{ fontWeight: 700, fontSize: 14 }}>Single-Tenant PostgreSQL RLS</div>
            <div style={{ fontSize: 12.5, color: "#94a3b8" }}>
              Row-level security isolates every restaurant brand from peer tenants and platform operations.
            </div>
          </div>
        </div>
        <div style={{ display: "flex", gap: 12, alignItems: "flex-start" }}>
          <KeyIcon size={20} />
          <div>
            <div style={{ fontWeight: 700, fontSize: 14 }}>Ed25519 Signed Downloads &amp; Activation</div>
            <div style={{ fontSize: 12.5, color: "#94a3b8" }}>
              Signed Windows Master Hub and 5 Android APKs delivered upon license verification.
            </div>
          </div>
        </div>
      </div>
    </div>

    <div style={{ marginTop: 32, paddingTop: 18, borderTop: "1px solid rgba(255,255,255,0.14)", fontSize: 12.5, color: "#94a3b8" }}>
      <AppLink to="/" style={{ color: "#fed65b", fontWeight: 600 }}>
        ← Return to Public Website
      </AppLink>
    </div>
  </aside>
);

export const CustomerLoginPage: React.FC<{
  sessionExpiredBanner?: boolean;
  onAuthenticated: (s: ClientSession) => void;
}> = ({ sessionExpiredBanner, onAuthenticated }) => {
  const { navigate } = useCustomerRouter();
  const [emailOrUsername, setEmailOrUsername] = useState("");
  const [password, setPassword] = useState("");
  const [showPassword, setShowPassword] = useState(false);
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState("");

  const handleSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    setError("");
    if (!emailOrUsername.trim() || !password) {
      setError("Enter both your registered email/username and password.");
      return;
    }

    setLoading(true);
    try {
      const session = await loginClient(emailOrUsername.trim(), password);
      onAuthenticated(session);
      try {
        const req = await fetchLicenseRequest(session.accessToken);
        navigate(req.exists ? "/portal/dashboard" : "/portal/onboarding", { replace: true });
      } catch {
        navigate("/portal/dashboard", { replace: true });
      }
    } catch (err) {
      setError(err instanceof Error ? err.message : "Invalid credentials or account disabled.");
    } finally {
      setLoading(false);
    }
  };

  return (
    <div className="pnc-auth-split">
      <BrandAuthPane
        title="Welcome back to PINNACLE Owner Portal"
        subtitle="Manage your multi-outlet operations, hardware-bound POS licenses, and real-time shift approvals."
      />
      <main className="pnc-auth-form-pane">
        <div className="pnc-card" style={{ width: "100%", maxWidth: 440, padding: 28 }}>
          <h2 style={{ fontSize: 24 }}>Owner Sign In</h2>
          <p style={{ fontSize: 13.5, color: "var(--pnc-muted)", marginTop: 6 }}>
            Strictly for Restaurant Owners (<code className="pnc-mono">TenantOwner</code>) — internal
            platform operators authenticate via the isolated Ops Console.
          </p>

          {sessionExpiredBanner && (
            <div className="pnc-alert pnc-alert-warn" style={{ marginTop: 14 }}>
              <AlertIcon size={17} />
              <span>Your previous session expired or was signed out. Please authenticate again.</span>
            </div>
          )}

          {error && (
            <div className="pnc-alert pnc-alert-error" style={{ marginTop: 14 }} role="alert">
              <AlertIcon size={17} />
              <span>{error}</span>
            </div>
          )}

          <form onSubmit={handleSubmit} style={{ display: "flex", flexDirection: "column", gap: 16, marginTop: 18 }}>
            <div className="pnc-field">
              <label className="pnc-label" htmlFor="login-identifier">
                Email or Owner Username
              </label>
              <input
                id="login-identifier"
                className="pnc-input"
                type="text"
                autoComplete="username"
                placeholder="owner@restaurant.com"
                value={emailOrUsername}
                onChange={(e) => setEmailOrUsername(e.target.value)}
                required
              />
            </div>

            <div className="pnc-field">
              <label className="pnc-label" htmlFor="login-password">
                Password
              </label>
              <div style={{ display: "flex", gap: 8 }}>
                <input
                  id="login-password"
                  className="pnc-input"
                  type={showPassword ? "text" : "password"}
                  autoComplete="current-password"
                  value={password}
                  onChange={(e) => setPassword(e.target.value)}
                  required
                />
                <button
                  type="button"
                  className="pnc-btn pnc-btn-secondary pnc-btn-sm"
                  onClick={() => setShowPassword((s) => !s)}
                >
                  {showPassword ? "Hide" : "Show"}
                </button>
              </div>
            </div>

            <button type="submit" className="pnc-btn pnc-btn-primary" disabled={loading}>
              {loading ? "Signing In..." : "Sign In to Customer Portal"}
              <ArrowRightIcon size={16} />
            </button>
          </form>

          <div style={{ marginTop: 18, textAlign: "center", fontSize: 13.5, color: "var(--pnc-muted)" }}>
            New to PINNACLE?{" "}
            <AppLink to="/signup" style={{ color: "var(--pnc-obsidian)", fontWeight: 700, textDecoration: "underline" }}>
              Create restaurant account
            </AppLink>
          </div>
        </div>
      </main>
    </div>
  );
};

export const CustomerSignupPage: React.FC<{
  onAuthenticated: (s: ClientSession) => void;
}> = ({ onAuthenticated }) => {
  const { navigate, query } = useCustomerRouter();
  const [jurisdictions, setJurisdictions] = useState<JurisdictionCatalogItem[]>([]);
  const [fullName, setFullName] = useState("");
  const [email, setEmail] = useState("");
  const [phone, setPhone] = useState("");
  const [password, setPassword] = useState("");
  const [brandName, setBrandName] = useState("");
  const [legalName, setLegalName] = useState("");
  const [stateOrRegion, setStateOrRegion] = useState("");
  const [jurisdictionPackId, setJurisdictionPackId] = useState("IN-GST-DPDP");
  const [primaryOutletName, setPrimaryOutletName] = useState("");
  const [primaryOutletCode, setPrimaryOutletCode] = useState("OUT-001");
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState("");

  useEffect(() => {
    fetchJurisdictions()
      .then((list) => {
        setJurisdictions(list);
        if (list.length > 0 && !list.some((j) => j.packId === jurisdictionPackId)) {
          setJurisdictionPackId(list[0].packId);
        }
      })
      .catch(() => undefined);
  }, []);

  const selectedJurisdiction = jurisdictions.find((j) => j.packId === jurisdictionPackId);

  const handleSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    setError("");
    if (password.length < 8) {
      setError("Password must be at least 8 characters long.");
      return;
    }

    setLoading(true);
    try {
      const session = await registerClient({
        fullName: fullName.trim(),
        email: email.trim(),
        password,
        phone: phone.trim(),
        restaurantBrandName: brandName.trim(),
        legalName: legalName.trim() || brandName.trim(),
        countryCode: selectedJurisdiction?.countryCode || "IN",
        stateOrRegion: stateOrRegion.trim(),
        jurisdictionPackId,
        primaryOutletCode: primaryOutletCode.trim() || "OUT-001",
        primaryOutletName: primaryOutletName.trim() || `${brandName.trim()} Flagship`
      });
      onAuthenticated(session);
      const nextParams = new URLSearchParams();
      const plan = query.get("plan");
      const preset = query.get("preset");
      if (plan) nextParams.set("plan", plan);
      if (preset) nextParams.set("preset", preset);
      const qs = nextParams.toString();
      navigate(qs ? `/verify?${qs}` : "/verify");
    } catch (err) {
      setError(err instanceof Error ? err.message : "Could not complete registration.");
    } finally {
      setLoading(false);
    }
  };

  return (
    <div className="pnc-auth-split">
      <BrandAuthPane
        title="Provision your PINNACLE Tenant"
        subtitle="Create an isolated restaurant group, pick your statutory tax pack, and configure your first outlet hub."
      />
      <main className="pnc-auth-form-pane">
        <div className="pnc-card" style={{ width: "100%", maxWidth: 580, padding: 28 }}>
          <h2 style={{ fontSize: 24 }}>Register Restaurant Account</h2>
          <p style={{ fontSize: 13.5, color: "var(--pnc-muted)", marginTop: 6 }}>
            Provisioning creates your isolated PostgreSQL tenant, owner credentials, and primary outlet record.
          </p>

          {error && (
            <div className="pnc-alert pnc-alert-error" style={{ marginTop: 14 }} role="alert">
              <AlertIcon size={17} />
              <span>{error}</span>
            </div>
          )}

          <form onSubmit={handleSubmit} style={{ display: "flex", flexDirection: "column", gap: 14, marginTop: 18 }}>
            <div className="pnc-grid-2" style={{ gap: 12 }}>
              <div className="pnc-field">
                <label className="pnc-label" htmlFor="reg-fullname">Owner Full Name</label>
                <input id="reg-fullname" className="pnc-input" required value={fullName} onChange={(e) => setFullName(e.target.value)} placeholder="Aarav Mehta" />
              </div>
              <div className="pnc-field">
                <label className="pnc-label" htmlFor="reg-phone">Mobile Phone</label>
                <input id="reg-phone" className="pnc-input" required value={phone} onChange={(e) => setPhone(e.target.value)} placeholder="+91 98200 12345" />
              </div>
            </div>

            <div className="pnc-grid-2" style={{ gap: 12 }}>
              <div className="pnc-field">
                <label className="pnc-label" htmlFor="reg-email">Work Email</label>
                <input id="reg-email" className="pnc-input" type="email" required value={email} onChange={(e) => setEmail(e.target.value)} placeholder="owner@spicecourtyard.in" />
              </div>
              <div className="pnc-field">
                <label className="pnc-label" htmlFor="reg-password">Password (min 8 chars)</label>
                <input id="reg-password" className="pnc-input" type="password" minLength={8} required value={password} onChange={(e) => setPassword(e.target.value)} />
              </div>
            </div>

            <div className="pnc-grid-2" style={{ gap: 12 }}>
              <div className="pnc-field">
                <label className="pnc-label" htmlFor="reg-brand">Restaurant Brand Name</label>
                <input id="reg-brand" className="pnc-input" required value={brandName} onChange={(e) => setBrandName(e.target.value)} placeholder="Spice Courtyard Bistro" />
              </div>
              <div className="pnc-field">
                <label className="pnc-label" htmlFor="reg-legal">Legal Entity Name (Optional)</label>
                <input id="reg-legal" className="pnc-input" value={legalName} onChange={(e) => setLegalName(e.target.value)} placeholder="Spice Courtyard Hospitality LLP" />
              </div>
            </div>

            <div className="pnc-grid-2" style={{ gap: 12 }}>
              <div className="pnc-field">
                <label className="pnc-label" htmlFor="reg-jurisdiction">Statutory Tax Jurisdiction</label>
                <select
                  id="reg-jurisdiction"
                  className="pnc-select"
                  value={jurisdictionPackId}
                  onChange={(e) => setJurisdictionPackId(e.target.value)}
                >
                  {(jurisdictions.length > 0
                    ? jurisdictions
                    : [{ packId: "IN-GST-DPDP", displayName: "India GST & DPDP", currencyCode: "INR", countryCode: "IN" } as JurisdictionCatalogItem]
                  ).map((j) => (
                    <option key={j.packId} value={j.packId}>
                      {j.displayName} ({j.currencyCode})
                    </option>
                  ))}
                </select>
              </div>
              <div className="pnc-field">
                <label className="pnc-label" htmlFor="reg-region">State / Region</label>
                <input id="reg-region" className="pnc-input" value={stateOrRegion} onChange={(e) => setStateOrRegion(e.target.value)} placeholder="Karnataka" />
              </div>
            </div>

            <div className="pnc-grid-2" style={{ gap: 12 }}>
              <div className="pnc-field">
                <label className="pnc-label" htmlFor="reg-outlet-name">Primary Outlet Name</label>
                <input id="reg-outlet-name" className="pnc-input" value={primaryOutletName} onChange={(e) => setPrimaryOutletName(e.target.value)} placeholder="Indiranagar Flagship" />
              </div>
              <div className="pnc-field">
                <label className="pnc-label" htmlFor="reg-outlet-code">Primary Outlet Code</label>
                <input id="reg-outlet-code" className="pnc-input pnc-mono" value={primaryOutletCode} onChange={(e) => setPrimaryOutletCode(e.target.value.toUpperCase())} placeholder="OUT-001" />
              </div>
            </div>

            <button type="submit" className="pnc-btn pnc-btn-primary" disabled={loading}>
              {loading ? "Provisioning Restaurant Tenant..." : "Create Account & Continue"}
              <ArrowRightIcon size={16} />
            </button>
          </form>

          <div style={{ marginTop: 16, textAlign: "center", fontSize: 13.5, color: "var(--pnc-muted)" }}>
            Already registered?{" "}
            <AppLink to="/login" style={{ color: "var(--pnc-obsidian)", fontWeight: 700, textDecoration: "underline" }}>
              Owner Sign In
            </AppLink>
          </div>
        </div>
      </main>
    </div>
  );
};

export const VerifyAccountPage: React.FC<{ session: ClientSession | null }> = ({ session }) => {
  const { query } = useCustomerRouter();
  const qs = query.toString();

  return (
    <div className="pnc-container" style={{ paddingTop: 48, paddingBottom: 48, maxWidth: 660 }}>
      <div className="pnc-card" style={{ padding: 28 }}>
        <span className="pnc-badge pnc-badge-gold">Verification Status</span>
        <h1 style={{ fontSize: 26, marginTop: 12 }}>Account Verification &amp; Activation</h1>

        {!session ? (
          <div style={{ marginTop: 16 }}>
            <div className="pnc-alert pnc-alert-warn">
              <AlertIcon size={18} />
              <span>No active signup session found in this browser tab. Sign in or register to proceed.</span>
            </div>
            <div style={{ display: "flex", gap: 10, marginTop: 16 }}>
              <AppLink to="/login" className="pnc-btn pnc-btn-primary">Owner Sign In</AppLink>
              <AppLink to="/signup" className="pnc-btn pnc-btn-secondary">Register Restaurant</AppLink>
            </div>
          </div>
        ) : (
          <div style={{ marginTop: 16, display: "flex", flexDirection: "column", gap: 16 }}>
            <div className="pnc-alert pnc-alert-success">
              <CheckCircleIcon size={18} />
              <div>
                Account <strong>{session.email}</strong> is provisioned under tenant{" "}
                <code className="pnc-mono">{session.tenantId}</code>.
              </div>
            </div>

            <div className="pnc-alert pnc-alert-info">
              <AlertIcon size={18} />
              <div>
                <strong>Email / SMS OTP Channel Notice:</strong> Outbound SMTP / SMS OTP delivery requires
                external provider credentials on the Control Plane (marked as a future backend integration).
                Your owner credentials are already authenticated by the server for immediate onboarding.
              </div>
            </div>

            <div style={{ display: "flex", gap: 12, flexWrap: "wrap" }}>
              <AppLink to={qs ? `/signup-success?${qs}` : "/signup-success"} className="pnc-btn pnc-btn-primary">
                Confirm &amp; View Tenant Details <ArrowRightIcon size={15} />
              </AppLink>
              <AppLink to={qs ? `/portal/onboarding?${qs}` : "/portal/onboarding"} className="pnc-btn pnc-btn-secondary">
                Skip to Outlet Onboarding
              </AppLink>
            </div>
          </div>
        )}
      </div>
    </div>
  );
};

export const SignupSuccessPage: React.FC<{ session: ClientSession | null }> = ({ session }) => {
  const { query } = useCustomerRouter();
  const qs = query.toString();

  if (!session) {
    return (
      <div className="pnc-container" style={{ paddingTop: 48, maxWidth: 620 }}>
        <div className="pnc-card">
          <h2>Sign in required</h2>
          <p style={{ color: "var(--pnc-muted)" }}>Authenticate as a restaurant owner to inspect your provisioned tenant.</p>
          <AppLink to="/login" className="pnc-btn pnc-btn-primary">Owner Sign In</AppLink>
        </div>
      </div>
    );
  }

  return (
    <div className="pnc-container" style={{ paddingTop: 48, paddingBottom: 48, maxWidth: 680 }}>
      <div className="pnc-card" style={{ padding: 30 }}>
        <span className="pnc-badge pnc-badge-green">Provisioned Successfully</span>
        <h1 style={{ fontSize: 28, marginTop: 12 }}>Welcome to PINNACLE, {session.fullName}</h1>
        <p style={{ color: "var(--pnc-muted)", marginTop: 6 }}>
          Your restaurant tenant and primary outlet are ready inside an isolated PostgreSQL workspace.
        </p>

        <div className="pnc-grid-2" style={{ marginTop: 20, gap: 12 }}>
          <div style={{ padding: 14, borderRadius: 10, background: "var(--pnc-surface-low)" }}>
            <div style={{ fontSize: 11.5, fontWeight: 700, color: "var(--pnc-subtle)" }}>RESTAURANT BRAND</div>
            <div style={{ fontWeight: 700, marginTop: 4 }}>{session.restaurantBrandName}</div>
          </div>
          <div style={{ padding: 14, borderRadius: 10, background: "var(--pnc-surface-low)" }}>
            <div style={{ fontSize: 11.5, fontWeight: 700, color: "var(--pnc-subtle)" }}>JURISDICTION PACK</div>
            <div className="pnc-mono" style={{ fontWeight: 700, marginTop: 4 }}>{session.jurisdictionPackId}</div>
          </div>
          <div style={{ padding: 14, borderRadius: 10, background: "var(--pnc-surface-low)" }}>
            <div style={{ fontSize: 11.5, fontWeight: 700, color: "var(--pnc-subtle)" }}>TENANT UUID</div>
            <div className="pnc-mono" style={{ fontSize: 12.5, marginTop: 4, wordBreak: "break-all" }}>{session.tenantId}</div>
          </div>
          <div style={{ padding: 14, borderRadius: 10, background: "var(--pnc-surface-low)" }}>
            <div style={{ fontSize: 11.5, fontWeight: 700, color: "var(--pnc-subtle)" }}>PRIMARY OUTLET UUID</div>
            <div className="pnc-mono" style={{ fontSize: 12.5, marginTop: 4, wordBreak: "break-all" }}>{session.primaryOutletId}</div>
          </div>
        </div>

        <div style={{ display: "flex", gap: 12, flexWrap: "wrap", marginTop: 24 }}>
          <AppLink to={qs ? `/portal/onboarding?${qs}` : "/portal/onboarding"} className="pnc-btn pnc-btn-primary">
            Start Outlet &amp; POS Onboarding <ArrowRightIcon size={16} />
          </AppLink>
          <AppLink to="/portal/dashboard" className="pnc-btn pnc-btn-secondary">
            Go to Owner Dashboard
          </AppLink>
        </div>
      </div>
    </div>
  );
};
