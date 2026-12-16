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
import type { ClientAuthSession } from "../types";

interface Props {
  initialMode?: "login" | "register";
  onAuthenticated: (session: ClientAuthSession) => void;
}

export function AuthView({ initialMode = "register", onAuthenticated }: Props) {
  const [mode, setMode] = useState<"login" | "register">(initialMode);
  const [fullName, setFullName] = useState("");
  const [email, setEmail] = useState("");
  const [phone, setPhone] = useState("");
  const [restaurantBrandName, setRestaurantBrandName] = useState("");
  const [countryCode, setCountryCode] = useState("IN");
  const [stateOrRegion, setStateOrRegion] = useState("Karnataka");
  const [password, setPassword] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");

  async function handleSubmit(e: FormEvent) {
    e.preventDefault();
    setError("");
    setBusy(true);
    try {
      const endpoint = mode === "register" ? "/api/v1/client/auth/register" : "/api/v1/client/auth/login";
      const body =
        mode === "register"
          ? {
              fullName,
              email,
              password,
              phone,
              restaurantBrandName,
              countryCode,
              stateOrRegion,
              jurisdictionPackId:
                countryCode === "US"
                  ? "US-SALES-TAX"
                  : countryCode === "EU"
                    ? "EU-GDPR-TSE"
                    : countryCode === "SA"
                      ? "GCC-ZATCA"
                      : "IN-GST-DPDP"
            }
          : { emailOrUsername: email, password };

      const resp = await fetch(endpoint, {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify(body)
      });
      const json = (await resp.json()) as ClientAuthSession & { message?: string; error?: string };
      if (!resp.ok) {
        throw new Error(json.message || json.error || "Authentication failed.");
      }
      onAuthenticated(json);
    } catch (err) {
      setError(err instanceof Error ? err.message : String(err));
    } finally {
      setBusy(false);
    }
  }

  return (
    <div style={{ maxWidth: 580, margin: "24px auto" }}>
      <div className="glass-card glass-card-strong">
        <div className="nav-pills" style={{ marginBottom: 16 }}>
          <button
            type="button"
            className={`nav-pill ${mode === "register" ? "active" : ""}`}
            onClick={() => {
              setMode("register");
              setError("");
            }}
          >
            Create Restaurant Account
          </button>
          <button
            type="button"
            className={`nav-pill ${mode === "login" ? "active" : ""}`}
            onClick={() => {
              setMode("login");
              setError("");
            }}
          >
            Owner Sign In
          </button>
        </div>

        <h2 style={{ margin: "0 0 6px" }}>
          {mode === "register" ? "Create Your Restaurant Owner Account" : "Sign In to Restaurant Portal"}
        </h2>
        <p className="subtitle" style={{ marginBottom: 18 }}>
          {mode === "register"
            ? "Automatically provisions your Restaurant Owner role and isolated outlet workspace."
            : "Access your POS license application, signed software installers, and live outlet analytics."}
        </p>

        {error && <div className="alert error">{error}</div>}

        <form onSubmit={handleSubmit}>
          {mode === "register" && (
            <>
              <div className="form-grid-2">
                <div className="field">
                  <label>Owner Full Name</label>
                  <input value={fullName} onChange={(e) => setFullName(e.target.value)} required placeholder="Ananya Rao" />
                </div>
                <div className="field">
                  <label>Phone Number</label>
                  <input value={phone} onChange={(e) => setPhone(e.target.value)} required placeholder="+91 98765 43210" />
                </div>
              </div>
              <div className="field">
                <label>Restaurant / Brand Name</label>
                <input
                  value={restaurantBrandName}
                  onChange={(e) => setRestaurantBrandName(e.target.value)}
                  required
                  placeholder="Spice Courtyard Bistro"
                />
              </div>
              <div className="form-grid-2">
                <div className="field">
                  <label>Region / Tax Pack</label>
                  <select value={countryCode} onChange={(e) => setCountryCode(e.target.value)}>
                    <option value="IN">India (INR - GST &amp; DPDP)</option>
                    <option value="US">United States (USD - Sales Tax)</option>
                    <option value="EU">European Union (EUR - VAT / GDPR)</option>
                    <option value="SA">Saudi Arabia / GCC (SAR - ZATCA)</option>
                  </select>
                </div>
                <div className="field">
                  <label>State / City</label>
                  <input value={stateOrRegion} onChange={(e) => setStateOrRegion(e.target.value)} required placeholder="Karnataka" />
                </div>
              </div>
            </>
          )}

          <div className="field">
            <label>Owner Email Address</label>
            <input type="email" value={email} onChange={(e) => setEmail(e.target.value)} required placeholder="owner@restaurant.com" />
          </div>

          <div className="field">
            <label>Password (min 8 characters)</label>
            <input type="password" value={password} onChange={(e) => setPassword(e.target.value)} required minLength={8} placeholder="Choose a strong password" />
          </div>

          <button type="submit" className="btn btn-primary" disabled={busy} style={{ width: "100%", marginTop: 8 }}>
            {busy ? "Please wait..." : mode === "register" ? "Create Owner Account & Continue" : "Sign In"}
          </button>
        </form>
      </div>
    </div>
  );
}
