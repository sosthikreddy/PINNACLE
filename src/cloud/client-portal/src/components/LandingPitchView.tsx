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

import type { PublicPlansCatalog } from "../types";

interface Props {
  plans: PublicPlansCatalog | null;
  onRequestLicense: (preselectedPosId?: string) => void;
  onSignIn: () => void;
}

export function LandingPitchView({ plans, onRequestLicense, onSignIn }: Props) {
  const trialDays = plans?.defaultTrialDays ?? 14;

  return (
    <div style={{ display: "grid", gap: 22 }}>
      <section className="glass-card glass-card-strong" style={{ display: "grid", gap: 18 }}>
        <div className="badge-row">
          <span className="pill accent">Offline-Resilient Counter Engine</span>
          <span className="pill ok">{trialDays}-Day Free Trial</span>
          <span className="pill muted">Desktop Master + 5 Signed Android Apps</span>
        </div>

        <h1 className="hero-title" style={{ margin: 0, maxWidth: 820 }}>
          Modern Restaurant POS that runs locally at full speed and syncs safely to the cloud.
        </h1>
        <p className="subtitle" style={{ margin: 0, maxWidth: 760, fontSize: 16 }}>
          Built for cafes, dine-in hospitality, cloud kitchens, and multi-branch chains. Configure your exact terminals, start with a{" "}
          <strong>{trialDays}-day free trial</strong> or paid subscription, and launch on your counter PC plus Waiter, KDS, Manager, Owner &amp; Attendance Android apps.
        </p>

        <div className="btn-row">
          <button type="button" className="btn btn-primary" onClick={() => onRequestLicense()}>
            Request License &amp; Start {trialDays}-Day Trial
          </button>
          <button type="button" className="btn btn-secondary" onClick={onSignIn}>
            Existing Owner Sign In
          </button>
        </div>
      </section>

      <section className="grid-3">
        <div className="glass-card kpi-card">
          <span className="eyebrow">Step 1 &amp; 2</span>
          <h3>Choose POS Edition &amp; Apply</h3>
          <p className="subtitle">Create your Restaurant Owner account, pick your POS edition, and select exact terminal counts &amp; add-on modules.</p>
        </div>
        <div className="glass-card kpi-card">
          <span className="eyebrow">Step 3 &amp; 4</span>
          <h3>Start Trial or Pay &amp; Unlock</h3>
          <p className="subtitle">Confirm a {trialDays}-day free trial or complete Razorpay / Stripe checkout. Once approved, signed installer links unlock immediately.</p>
        </div>
        <div className="glass-card kpi-card">
          <span className="eyebrow">Step 5 — Go Live</span>
          <h3>Sign In Inside Local PC Master App</h3>
          <p className="subtitle">Install on your restaurant PC, enter your Owner Email, Password &amp; License Key to activate your billing counter, Android apps &amp; remote cloud tracker.</p>
        </div>
      </section>

      <section className="glass-card">
        <div className="split-header">
          <div>
            <span className="eyebrow">POS Variants &amp; Pricing</span>
            <h2 className="section-title">Select the POS Edition that fits your outlet</h2>
          </div>
          <span className="pill muted">Includes local outbox + remote owner tracking</span>
        </div>

        <div className="grid-3" style={{ marginTop: 14 }}>
          {(plans?.posVariants ?? []).map((p) => (
            <div key={p.id} className="glass-card kpi-card" style={{ padding: 18 }}>
              <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", gap: 8 }}>
                <span className="pill accent">{p.id.replaceAll("_", " ")}</span>
                <strong style={{ fontSize: 15 }}>INR {p.monthlyPriceInr}/mo</strong>
              </div>
              <h3 style={{ marginTop: 6 }}>{p.displayName}</h3>
              <p className="subtitle" style={{ fontSize: 13.5, flex: 1 }}>{p.description}</p>
              <div style={{ display: "flex", flexWrap: "wrap", gap: 6, margin: "8px 0 12px" }}>
                {p.recommendedModules.slice(0, 6).map((m) => (
                  <span key={m} className="pill muted" style={{ fontSize: 11 }}>{m}</span>
                ))}
              </div>
              <button type="button" className="btn btn-secondary" onClick={() => onRequestLicense(p.id)}>
                Choose &amp; Request License
              </button>
            </div>
          ))}
        </div>
      </section>
    </div>
  );
}
