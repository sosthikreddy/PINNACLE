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
import { KeyRound, LockKeyhole, Moon, ShieldCheck, ShieldOff, Sun, Terminal } from "lucide-react";
import { errorMessage } from "./api";
import { AdminLink, useAdminRouter } from "./router";
import type { BootstrapCreatedResponse, ThemeMode } from "./types";
import { CopyButton } from "./ui";

interface Props {
  theme: ThemeMode;
  onToggleTheme: () => void;
  onAuthenticated: (token: string, username: string, timeoutMinutes: number) => void;
}

export function AdminAuthGate({ theme, onToggleTheme, onAuthenticated }: Props) {
  const { pathname, navigate } = useAdminRouter();
  const [username, setUsername] = useState("");
  const [password, setPassword] = useState("");
  const [totpCode, setTotpCode] = useState("");
  const [showPass, setShowPass] = useState(false);

  const [initialized, setInitialized] = useState<boolean | null>(null);
  const [mfaRequired, setMfaRequired] = useState<boolean>(true);
  const [bootstrapSecretConfigured, setBootstrapSecretConfigured] = useState(false);
  const [showBootstrap, setShowBootstrap] = useState(false);

  const [bsUsername, setBsUsername] = useState("");
  const [bsDisplayName, setBsDisplayName] = useState("");
  const [bsPassword, setBsPassword] = useState("");
  const [bsSecret, setBsSecret] = useState("");
  const [bsCreated, setBsCreated] = useState<BootstrapCreatedResponse | null>(null);

  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");

  useEffect(() => {
    fetch("/api/v1/admin/auth/bootstrap-status")
      .then((r) => (r.ok ? r.json() : null))
      .then((d) => {
        if (d) {
          setInitialized(Boolean(d.initialized));
          setMfaRequired(d.mfaRequired !== false);
          setBootstrapSecretConfigured(Boolean(d.bootstrapSecretConfigured));
          if (!d.initialized && d.signupAllowed) {
            setShowBootstrap(true);
          }
        }
      })
      .catch(() => undefined);
  }, []);

  useEffect(() => {
    if (!mfaRequired && pathname === "/mfa") {
      navigate("/login", { replace: true });
    }
  }, [mfaRequired, pathname, navigate]);

  const handleLogin = async (e: FormEvent) => {
    e.preventDefault();
    setError("");
    if (!username.trim() || !password) {
      setError("Enter operator username and password.");
      return;
    }

    if (mfaRequired && pathname === "/login" && !totpCode.trim()) {
      navigate("/mfa");
      return;
    }

    setBusy(true);
    try {
      const res = await fetch("/api/v1/admin/auth/login", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({
          username: username.trim(),
          password,
          totpCode: mfaRequired ? totpCode.trim() || undefined : undefined
        })
      });
      const text = await res.text();
      let json: Record<string, unknown> | null = null;
      try {
        json = text ? (JSON.parse(text) as Record<string, unknown>) : null;
      } catch {
        json = null;
      }

      if (!res.ok) {
        const msg =
          (json?.error as string) ||
          (json?.detail as string) ||
          (json?.message as string) ||
          `Authentication rejected (HTTP ${res.status}). Check origin zone header, IP allowlist, credentials, and TOTP code.`;
        throw new Error(msg);
      }

      onAuthenticated(
        String(json?.accessToken || ""),
        String(json?.username || username.trim()),
        Number(json?.sessionTimeoutMinutes || 30)
      );
      navigate("/dashboard", { replace: true });
    } catch (ex) {
      setError(errorMessage(ex));
    } finally {
      setBusy(false);
    }
  };

  const handleBootstrap = async (e: FormEvent) => {
    e.preventDefault();
    setError("");
    setBusy(true);
    try {
      const res = await fetch("/api/v1/admin/auth/bootstrap", {
        method: "POST",
        headers: {
          "Content-Type": "application/json",
          "X-Admin-Bootstrap-Secret": bsSecret.trim()
        },
        body: JSON.stringify({
          username: bsUsername.trim(),
          displayName: bsDisplayName.trim() || bsUsername.trim(),
          password: bsPassword,
          bootstrapSecret: bsSecret.trim()
        })
      });
      const text = await res.text();
      let json: Record<string, unknown> | null = null;
      try {
        json = text ? (JSON.parse(text) as Record<string, unknown>) : null;
      } catch {
        json = null;
      }
      if (!res.ok) {
        throw new Error((json?.error as string) || (json?.detail as string) || `Bootstrap failed (HTTP ${res.status})`);
      }
      setBsCreated(json as unknown as BootstrapCreatedResponse);
      setInitialized(true);
      setUsername((json?.username as string) || bsUsername.trim());
    } catch (ex) {
      setError(errorMessage(ex));
    } finally {
      setBusy(false);
    }
  };

  const isMfaStep = mfaRequired && pathname === "/mfa";

  return (
    <div className="auth">
      <section className="auth-brand">
        <div>
          <div style={{ display: "flex", alignItems: "center", gap: 10 }}>
            <img src="/pinnacle-favicon.svg" alt="PINNACLE Ops" width={36} height={36} />
            <div>
              <div className="rail-name" style={{ fontSize: 15 }}>PINNACLE OPS CONSOLE</div>
              <div className="rail-sub">INTERNAL CONTROL PLANE // ISOLATED ZONE</div>
            </div>
          </div>

          <h1 className="auth-headline" style={{ color: "#ffffff", marginTop: 32 }}>
            Restricted Internal Operations Plane
          </h1>
          <p style={{ color: "#9fb0c7", marginTop: 10, fontSize: 14.5 }}>
            Dedicated platform console for tenant onboarding approvals, Ed25519 key revocation,
            signed OTA manifests, and audit trails. Never exposed on customer domains.
          </p>
        </div>

        <div className="auth-safeguards">
          <div className="safeguard">
            <ShieldCheck size={18} />
            <div>
              <strong>Isolated Zone &amp; Origin Boundary</strong>
              <span>Requires `X-Pinnacle-Zone: isolated-admin` — blocked on public client gateways.</span>
            </div>
          </div>
          <div className="safeguard">
            <KeyRound size={18} />
            <div>
              <strong>{mfaRequired ? "RFC-6238 Hardware/App TOTP MFA" : "Local Test Mode (Loopback Only)"}</strong>
              <span>
                {mfaRequired
                  ? "Mandatory 6-digit authenticator challenge on operator credentials."
                  : "TOTP 2-step verification is turned off for local password-only testing."}
              </span>
            </div>
          </div>
          <div className="safeguard">
            <ShieldOff size={18} />
            <div>
              <strong>Zero Customer PII Exposure</strong>
              <span>Restaurant customer accounts cannot access this plane; admins cannot query guest bills.</span>
            </div>
          </div>
        </div>
      </section>

      <main className="auth-panel">
        <div className="auth-bar">
          <span className="ops-zone-badge">
            <LockKeyhole size={12} /> {isMfaStep ? "/mfa" : "/login"} • Isolated Admin
          </span>
          <button type="button" className="btn btn-secondary btn-sm" onClick={onToggleTheme} aria-label="Toggle theme">
            {theme === "dark" ? <Sun size={15} /> : <Moon size={15} />}
          </button>
        </div>

        <div className="auth-form-wrap">
          {bsCreated && (
            <div className="secret-box" role="status">
              <div className="secret-title">
                <KeyRound size={17} />{" "}
                {mfaRequired && bsCreated.mfaRequired !== false
                  ? "Initial Super-Admin Created — Enroll TOTP Authenticator Now"
                  : "Initial Super-Admin Created — Ready to Sign In"}
              </div>
              {mfaRequired && bsCreated.mfaRequired !== false ? (
                <>
                  <div className="secret-desc">
                    Save this one-time Base32 secret in Google Authenticator or Microsoft Authenticator before signing in:
                  </div>
                  <div className="secret-key">
                    <code>{bsCreated.totpSecretBase32}</code>
                    <CopyButton value={bsCreated.totpSecretBase32} label="Copy Base32 Secret" />
                  </div>
                </>
              ) : (
                <div className="secret-desc">
                  TOTP is disabled for local testing. Sign in below using <strong>{bsCreated.username}</strong> and your password.
                </div>
              )}
            </div>
          )}

          <div className="panel" style={{ padding: 26 }}>
            <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", marginBottom: 8 }}>
              <h2 style={{ margin: 0 }}>{isMfaStep ? "MFA Verification" : "Operator Sign In"}</h2>
              <span className="mono" style={{ fontSize: 12, color: "var(--muted)" }}>
                {!mfaRequired ? "LOCAL / PASSWORD" : isMfaStep ? "STEP 2 / TOTP" : "STEP 1 / CREDENTIALS"}
              </span>
            </div>
            <p className="hint" style={{ marginTop: 0 }}>
              {!mfaRequired
                ? "Sign in with your Platform Operations username and password."
                : isMfaStep
                ? "Enter the 6-digit RFC-6238 authenticator code for your operator identity."
                : "Authenticate as a Platform Operations Administrator. Enter TOTP now or verify on /mfa."}
            </p>

            {error && (
              <div className="alert-danger" role="alert" style={{ marginBottom: 14, padding: 12, borderRadius: 8 }}>
                {error}
              </div>
            )}

            <form onSubmit={handleLogin} style={{ display: "flex", flexDirection: "column", gap: 14 }}>
              {!isMfaStep && (
                <>
                  <label className="field">
                    <span>Admin Username</span>
                    <input
                      autoComplete="username"
                      required
                      placeholder="op_admin"
                      value={username}
                      onChange={(e) => setUsername(e.target.value)}
                    />
                  </label>

                  <label className="field">
                    <span>Password</span>
                    <div style={{ display: "flex", gap: 8 }}>
                      <input
                        style={{ flex: 1 }}
                        type={showPass ? "text" : "password"}
                        autoComplete="current-password"
                        required
                        value={password}
                        onChange={(e) => setPassword(e.target.value)}
                      />
                      <button type="button" className="btn btn-secondary btn-sm" onClick={() => setShowPass((p) => !p)}>
                        {showPass ? "Hide" : "Show"}
                      </button>
                    </div>
                  </label>
                </>
              )}

              {mfaRequired && (
                <label className="field">
                  <span>TOTP Authenticator Code (6 Digits)</span>
                  <input
                    className="mono"
                    inputMode="numeric"
                    maxLength={6}
                    placeholder="000000"
                    required={isMfaStep}
                    value={totpCode}
                    onChange={(e) => setTotpCode(e.target.value.replace(/\D/g, ""))}
                  />
                </label>
              )}

              {isMfaStep && !username && (
                <div className="hint">
                  Enter credentials on <AdminLink to="/login" style={{ textDecoration: "underline" }}>/login</AdminLink> first.
                </div>
              )}

              <div style={{ display: "flex", gap: 10, flexWrap: "wrap" }}>
                <button type="submit" className="btn btn-primary" style={{ flex: 1 }} disabled={busy}>
                  {busy
                    ? "Verifying..."
                    : !mfaRequired
                    ? "Sign In to Console"
                    : isMfaStep || totpCode.trim().length > 0
                    ? "Verify MFA & Unlock Console"
                    : "Continue to MFA Verification"}
                </button>
                {isMfaStep && (
                  <AdminLink to="/login" className="btn btn-secondary">
                    Back
                  </AdminLink>
                )}
              </div>
            </form>
          </div>

          {!initialized && (
            <div className="panel" style={{ marginTop: 14, padding: 16 }}>
              <button
                type="button"
                className="btn btn-secondary btn-sm"
                style={{ width: "100%", justifyContent: "space-between" }}
                onClick={() => setShowBootstrap((s) => !s)}
              >
                <span style={{ display: "inline-flex", alignItems: "center", gap: 8 }}>
                  <Terminal size={14} /> Initial Deployment Bootstrap (Single-Use)
                </span>
                <span>{showBootstrap ? "Hide" : "Expand"}</span>
              </button>

              {showBootstrap && (
                <form onSubmit={handleBootstrap} style={{ display: "flex", flexDirection: "column", gap: 10, marginTop: 14 }}>
                  <div className="hint">
                    {bootstrapSecretConfigured
                      ? "Environment secret configured. Supply the matching X-Admin-Bootstrap-Secret header value."
                      : "Initial super-admin setup requires matching deployment bootstrap secret."}
                  </div>
                  <label className="field">
                    <span>Bootstrap Username</span>
                    <input required value={bsUsername} onChange={(e) => setBsUsername(e.target.value)} placeholder="pinnacle_root" />
                  </label>
                  <label className="field">
                    <span>Display Name</span>
                    <input value={bsDisplayName} onChange={(e) => setBsDisplayName(e.target.value)} placeholder="Platform Root Admin" />
                  </label>
                  <label className="field">
                    <span>Strong Password (min 12 chars recommended)</span>
                    <input type="password" required minLength={8} value={bsPassword} onChange={(e) => setBsPassword(e.target.value)} />
                  </label>
                  <label className="field">
                    <span>X-Admin-Bootstrap-Secret</span>
                    <input type="password" required value={bsSecret} onChange={(e) => setBsSecret(e.target.value)} />
                  </label>
                  <button type="submit" className="btn btn-primary" disabled={busy}>
                    {busy ? "Bootstrapping..." : "Initialize Platform Root Admin"}
                  </button>
                </form>
              )}
            </div>
          )}
        </div>

        <footer className="auth-legal">
          PINNACLE Internal Control Plane • Strict RBAC Enforced • Customer credentials cannot access this origin
        </footer>
      </main>
    </div>
  );
}
