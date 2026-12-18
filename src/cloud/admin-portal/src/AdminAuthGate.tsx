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
import { AlertCircle, KeyRound, Lock, Moon, ShieldCheck, Sun, Wifi } from "lucide-react";
import { CopyButton } from "./ui";
import type { BootstrapCreatedResponse, ThemeMode } from "./types";

interface Props {
  theme: ThemeMode;
  onToggleTheme: () => void;
  onAuthenticated: (token: string, username: string, timeoutMinutes: number) => void;
}

const SAFEGUARDS = [
  { icon: Lock, title: "Isolated origin", text: "Served separately from owner and guest apps." },
  { icon: KeyRound, title: "TOTP required", text: "Every session needs a 6-digit authenticator code." },
  { icon: Wifi, title: "IP allowlist", text: "Sign-ins from unlisted networks are refused." }
];

export function AdminAuthGate({ theme, onToggleTheme, onAuthenticated }: Props) {
  const [initialized, setInitialized] = useState<boolean | null>(null);
  const [bootstrapSecretConfigured, setBootstrapConfigured] = useState(true);
  const [bootstrapSecret, setBootstrapSecret] = useState("");
  const [username, setUsername] = useState("");
  const [displayName, setDisplayName] = useState("Platform Super Admin");
  const [password, setPassword] = useState("");
  const [confirmPassword, setConfirmPassword] = useState("");
  const [totpCode, setTotpCode] = useState("");
  const [createdMfa, setCreatedMfa] = useState<BootstrapCreatedResponse | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");

  useEffect(() => {
    void fetch("/api/v1/admin/auth/bootstrap-status")
      .then(async (r) => {
        if (r.status === 403) {
          setError("Access blocked: your IP is not on the admin allowlist.");
          setInitialized(true);
          return;
        }
        const d = (await r.json()) as { initialized: boolean; bootstrapSecretConfigured?: boolean };
        setBootstrapConfigured(d.bootstrapSecretConfigured !== false);
        setInitialized(d.initialized);
      })
      .catch(() => setInitialized(true));
  }, []);

  async function handleFirstRunBootstrap(e: FormEvent) {
    e.preventDefault();
    setError("");
    if (password !== confirmPassword) {
      setError("Passwords do not match.");
      return;
    }
    setBusy(true);
    try {
      const resp = await fetch("/api/v1/admin/auth/bootstrap", {
        method: "POST",
        headers: {
          "Content-Type": "application/json",
          "X-Admin-Bootstrap-Secret": bootstrapSecret.trim()
        },
        body: JSON.stringify({ username, displayName, password, bootstrapSecret: bootstrapSecret.trim() })
      });
      const json = (await resp.json()) as BootstrapCreatedResponse & { message?: string; error?: string };
      if (!resp.ok) throw new Error(json.message || json.error || "Bootstrap failed.");
      setCreatedMfa(json);
      setBootstrapSecret("");
      setTotpCode("");
      setPassword("");
      setConfirmPassword("");
      setInitialized(true);
    } catch (ex) {
      setError(ex instanceof Error ? ex.message : String(ex));
    } finally {
      setBusy(false);
    }
  }

  async function handleLogin(e: FormEvent) {
    e.preventDefault();
    setError("");
    setBusy(true);
    try {
      const resp = await fetch("/api/v1/admin/auth/login", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ username, password, totpCode })
      });
      const json = (await resp.json().catch(() => ({}))) as {
        accessToken?: string;
        username?: string;
        sessionTimeoutMinutes?: number;
        error?: string;
      };
      if (!resp.ok || !json.accessToken) {
        throw new Error(
          json.error === "ADMIN_IP_NOT_ALLOWLISTED"
            ? "Access blocked: your IP is not on the admin allowlist."
            : json.error === "MFA_TOTP_REQUIRED_OR_INVALID"
              ? "That authenticator code is invalid or expired."
              : "Invalid super admin credentials. Restaurant owner accounts cannot access Operations."
        );
      }
      onAuthenticated(json.accessToken, json.username || username, json.sessionTimeoutMinutes ?? 20);
    } catch (ex) {
      setError(ex instanceof Error ? ex.message : String(ex));
    } finally {
      setBusy(false);
    }
  }

  return (
    <div className="auth">
      <section className="auth-brand" aria-label="About this console">
        <img src="/pinnacle-wordmark-horizontal.svg" alt="PINNACLE" className="auth-wordmark" />
        <div className="auth-brand-copy">
          <p className="auth-kicker">Platform Operations</p>
          <h1 className="auth-headline text-balance">License approvals, tenant controls and release distribution.</h1>
        </div>
        <ul className="auth-safeguards">
          {SAFEGUARDS.map(({ icon: Icon, title, text }) => (
            <li key={title}>
              <Icon size={16} aria-hidden="true" />
              <span>
                <strong>{title}</strong>
                {text}
              </span>
            </li>
          ))}
        </ul>
      </section>

      <section className="auth-panel">
        <div className="auth-panel-top">
          <button
            type="button"
            className="icon-btn"
            onClick={onToggleTheme}
            aria-label={theme === "light" ? "Switch to dark mode" : "Switch to light mode"}
          >
            {theme === "light" ? <Moon size={16} aria-hidden="true" /> : <Sun size={16} aria-hidden="true" />}
          </button>
        </div>

        <div className="auth-form-wrap">
          {initialized === null ? (
            <p className="auth-checking" role="status">
              <span className="sync-dot is-syncing" aria-hidden="true" />
              Checking console security state…
            </p>
          ) : !initialized ? (
            <>
              <p className="eyebrow">One-time setup</p>
              <h2 className="auth-title">Create the super admin</h2>
              <p className="auth-desc">
                {bootstrapSecretConfigured
                  ? "No operator exists yet. Provide the deployment bootstrap secret; public setup locks permanently afterward."
                  : "Provisioning secret (PINNACLE_ADMIN_BOOTSTRAP_SECRET) is not configured on this server."}
              </p>
              {error && <FormError text={error} />}
              <form onSubmit={handleFirstRunBootstrap} className="form-stack">
                <div className="field">
                  <label htmlFor="bs-secret">Deployment bootstrap secret</label>
                  <input id="bs-secret" type="password" value={bootstrapSecret} onChange={(e) => setBootstrapSecret(e.target.value)} required minLength={24} placeholder="Minimum 24-character setup secret" autoComplete="off" />
                </div>
                <div className="field">
                  <label htmlFor="bs-username">Admin username</label>
                  <input id="bs-username" value={username} onChange={(e) => setUsername(e.target.value)} required minLength={3} placeholder="admin_ops" autoComplete="username" />
                </div>
                <div className="field">
                  <label htmlFor="bs-display">Operator display name</label>
                  <input id="bs-display" value={displayName} onChange={(e) => setDisplayName(e.target.value)} required />
                </div>
                <div className="field-row">
                  <div className="field">
                    <label htmlFor="bs-pass">Password</label>
                    <input id="bs-pass" type="password" value={password} onChange={(e) => setPassword(e.target.value)} required minLength={12} autoComplete="new-password" />
                  </div>
                  <div className="field">
                    <label htmlFor="bs-confirm">Confirm password</label>
                    <input id="bs-confirm" type="password" value={confirmPassword} onChange={(e) => setConfirmPassword(e.target.value)} required minLength={12} autoComplete="new-password" />
                  </div>
                </div>
                <p className="field-hint">At least 12 characters with uppercase, lowercase, numeric, and symbol.</p>
                <button type="submit" className="btn btn-primary btn-block" disabled={busy}>
                  {busy ? "Creating account…" : "Create admin & generate 2FA secret"}
                </button>
              </form>
            </>
          ) : (
            <>
              <p className="eyebrow">Restricted access</p>
              <h2 className="auth-title">Sign in to Operations</h2>
              <p className="auth-desc">Only provisioned super admins. Restaurant owner logins are rejected.</p>

              {createdMfa && (
                <div className="secret-box">
                  <p className="secret-title">
                    <ShieldCheck size={16} aria-hidden="true" />
                    Save your authenticator secret now
                  </p>
                  <p className="secret-desc">Add this Base32 key to Google Authenticator or Authy. It will not be shown again.</p>
                  <div className="secret-key">
                    <code>{createdMfa.totpSecretBase32}</code>
                    <CopyButton value={createdMfa.totpSecretBase32} label="Copy authenticator secret" />
                  </div>
                </div>
              )}

              {error && <FormError text={error} />}

              <form onSubmit={handleLogin} className="form-stack">
                <div className="field">
                  <label htmlFor="li-username">Admin username</label>
                  <input id="li-username" value={username} onChange={(e) => setUsername(e.target.value)} required autoComplete="username" />
                </div>
                <div className="field">
                  <label htmlFor="li-pass">Password</label>
                  <input id="li-pass" type="password" value={password} onChange={(e) => setPassword(e.target.value)} required autoComplete="current-password" />
                </div>
                <div className="field">
                  <label htmlFor="li-totp">Authenticator code</label>
                  <input
                    id="li-totp"
                    className="otp-input"
                    value={totpCode}
                    onChange={(e) => setTotpCode(e.target.value.replace(/\D/g, "").slice(0, 6))}
                    required
                    inputMode="numeric"
                    autoComplete="one-time-code"
                    pattern="\d{6}"
                    maxLength={6}
                    placeholder="000000"
                  />
                </div>
                <button type="submit" className="btn btn-primary btn-block" disabled={busy}>
                  {busy ? "Verifying…" : "Unlock console"}
                </button>
              </form>
            </>
          )}
        </div>

        <p className="auth-legal">Proprietary and confidential. All access is audited.</p>
      </section>
    </div>
  );
}

function FormError({ text }: { text: string }) {
  return (
    <div className="form-error" role="alert">
      <AlertCircle size={16} aria-hidden="true" />
      <span>{text}</span>
    </div>
  );
}
