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
import type { BootstrapCreatedResponse } from "./types";

interface Props {
  onAuthenticated: (token: string, username: string, timeoutMinutes: number) => void;
}

export function AdminAuthGate({ onAuthenticated }: Props) {
  const [initialized, setInitialized] = useState<boolean | null>(null);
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
      .then((r) => r.json())
      .then((d: { initialized: boolean }) => setInitialized(d.initialized))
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
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ username, displayName, password })
      });
      const json = (await resp.json()) as BootstrapCreatedResponse & { message?: string; error?: string };
      if (!resp.ok) throw new Error(json.message || json.error || "Bootstrap failed.");
      setCreatedMfa(json);
      setTotpCode(json.currentTotpCode);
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
      const json = (await resp.json()) as {
        accessToken?: string;
        username?: string;
        sessionTimeoutMinutes?: number;
        error?: string;
      };
      if (!resp.ok || !json.accessToken) {
        throw new Error(
          json.error === "ADMIN_IP_NOT_ALLOWLISTED"
            ? "Access blocked: your IP is not on the Admin Allowlist."
            : json.error === "MFA_TOTP_REQUIRED_OR_INVALID"
              ? "Invalid 6-digit MFA Authenticator code."
              : "Invalid SUPER_ADMIN credentials. Restaurant owner accounts cannot access Operations."
        );
      }
      onAuthenticated(json.accessToken, json.username || username, json.sessionTimeoutMinutes ?? 20);
    } catch (ex) {
      setError(ex instanceof Error ? ex.message : String(ex));
    } finally {
      setBusy(false);
    }
  }

  if (initialized === null) {
    return (
      <div style={{ maxWidth: 460, margin: "48px auto" }} className="glass-card">
        Checking Isolated Operations Portal security state...
      </div>
    );
  }

  if (!initialized) {
    return (
      <div style={{ maxWidth: 520, margin: "32px auto" }}>
        <div className="glass-card glass-card-strong">
          <span className="pill accent">One-Time Initial Setup</span>
          <h2 style={{ margin: "10px 0 6px" }}>Set Your Platform SUPER_ADMIN Credentials</h2>
          <p className="subtitle" style={{ marginBottom: 18 }}>
            No admin exists yet. Set your private username, strong password, and generate your TOTP authenticator secret. Public sign-up is permanently locked right after this step.
          </p>
          {error && <div className="alert error">{error}</div>}
          <form onSubmit={handleFirstRunBootstrap}>
            <div className="field">
              <label>Admin Username</label>
              <input value={username} onChange={(e) => setUsername(e.target.value)} required minLength={3} placeholder="admin_ops" />
            </div>
            <div className="field">
              <label>Operator Display Name</label>
              <input value={displayName} onChange={(e) => setDisplayName(e.target.value)} required />
            </div>
            <div className="form-grid-2">
              <div className="field">
                <label>Admin Password (min 8 chars)</label>
                <input type="password" value={password} onChange={(e) => setPassword(e.target.value)} required minLength={8} />
              </div>
              <div className="field">
                <label>Confirm Password</label>
                <input type="password" value={confirmPassword} onChange={(e) => setConfirmPassword(e.target.value)} required minLength={8} />
              </div>
            </div>
            <button type="submit" className="btn btn-primary" disabled={busy} style={{ width: "100%" }}>
              {busy ? "Initializing SUPER_ADMIN..." : "Create Admin & Generate 2FA Secret"}
            </button>
          </form>
        </div>
      </div>
    );
  }

  return (
    <div style={{ maxWidth: 480, margin: "36px auto" }}>
      <div className="glass-card glass-card-strong">
        <div className="badge-row" style={{ marginBottom: 10 }}>
          <span className="pill warn">Isolated Operations Origin</span>
          <span className="pill muted">No Public Sign-Up • 2FA Required</span>
        </div>

        <h2 style={{ margin: "4px 0 6px" }}>SUPER_ADMIN Sign In</h2>
        <p className="subtitle" style={{ marginBottom: 16 }}>
          Only provisioned operations administrators may sign in here. Client owner logins are rejected automatically.
        </p>

        {createdMfa && (
          <div className="alert ok" style={{ marginBottom: 14 }}>
            <strong>Save Your Authenticator Secret Right Now!</strong>
            <div style={{ marginTop: 6, fontSize: 12.5 }}>
              Add this Base32 key to Google Authenticator / Authy:
              <div style={{ fontFamily: "ui-monospace, monospace", fontWeight: 700, fontSize: 14, marginTop: 4 }}>
                {createdMfa.totpSecretBase32}
              </div>
            </div>
          </div>
        )}

        {error && <div className="alert error">{error}</div>}

        <form onSubmit={handleLogin}>
          <div className="field">
            <label>Admin Username</label>
            <input value={username} onChange={(e) => setUsername(e.target.value)} required autoComplete="username" />
          </div>
          <div className="field">
            <label>Password</label>
            <input type="password" value={password} onChange={(e) => setPassword(e.target.value)} required autoComplete="current-password" />
          </div>
          <div className="field">
            <label>6-Digit TOTP MFA Code</label>
            <input value={totpCode} onChange={(e) => setTotpCode(e.target.value)} required maxLength={6} placeholder="123456" />
          </div>
          <button type="submit" className="btn btn-primary" disabled={busy} style={{ width: "100%" }}>
            {busy ? "Verifying MFA..." : "Unlock Operations Portal"}
          </button>
        </form>
      </div>
    </div>
  );
}
