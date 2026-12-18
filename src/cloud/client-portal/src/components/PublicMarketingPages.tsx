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

import React, { useEffect, useMemo, useState } from "react";
import {
  fetchAggregators,
  fetchBusinessProfiles,
  fetchJurisdictions,
  fetchPaymentProviders,
  fetchPublicPlans
} from "../api";
import { AppLink } from "../router";
import type {
  AggregatorCatalogItem,
  BusinessProfilePreset,
  ClientSession,
  JurisdictionCatalogItem,
  PaymentProviderCatalogItem,
  PublicPlansCatalog
} from "../types";
import {
  ActivityIcon,
  AlertIcon,
  ArrowRightIcon,
  CheckCircleIcon,
  CpuIcon,
  KeyIcon,
  LayersIcon,
  RefreshIcon,
  ShieldCheckIcon,
  StoreIcon
} from "./Icons";

const ANDROID_APPS = [
  { name: "Captain", role: "Tableside ordering, coursing & split bills" },
  { name: "KDS", role: "Hot/cold kitchen bump bars & prep SLA timers" },
  { name: "Owner", role: "Live multi-outlet P&L, pulse & void approvals" },
  { name: "Manager", role: "Shift close, petty cash, & floor overrides" },
  { name: "Attendance", role: "Staff roster, shift check-in & kiosk pinpad" }
];

export const HomePage: React.FC<{ session: ClientSession | null }> = ({ session }) => {
  const [plans, setPlans] = useState<PublicPlansCatalog | null>(null);
  const [profiles, setProfiles] = useState<BusinessProfilePreset[]>([]);
  const [selectedVertical, setSelectedVertical] = useState<string>("fine-dining");
  const [catalogError, setCatalogError] = useState<string>("");

  const loadData = async () => {
    setCatalogError("");
    try {
      const [planRes, profileRes] = await Promise.all([
        fetchPublicPlans(),
        fetchBusinessProfiles()
      ]);
      setPlans(planRes);
      setProfiles(profileRes);
      if (profileRes.length > 0 && !profileRes.some((p) => p.id === selectedVertical)) {
        setSelectedVertical(profileRes[0].id);
      }
    } catch (err) {
      setCatalogError(err instanceof Error ? err.message : "Could not load live catalog");
    }
  };

  useEffect(() => {
    void loadData();
  }, []);

  const activePreset = useMemo(
    () => profiles.find((p) => p.id === selectedVertical) ?? profiles[0],
    [profiles, selectedVertical]
  );

  const trialDays = plans?.defaultTrialDays ?? 14;

  return (
    <div style={{ paddingBottom: 40 }}>
      {/* Hero */}
      <section className="pnc-container" style={{ paddingTop: 48, paddingBottom: 48 }}>
        {catalogError && (
          <div className="pnc-alert pnc-alert-warn" style={{ marginBottom: 20 }}>
            <AlertIcon size={18} />
            <div style={{ flex: 1 }}>
              Live pricing catalog temporarily unreachable ({catalogError}). Showing standard architectural overview.
            </div>
            <button type="button" className="pnc-btn pnc-btn-secondary pnc-btn-sm" onClick={() => void loadData()}>
              <RefreshIcon size={14} /> Retry
            </button>
          </div>
        )}

        <div className="pnc-grid-2" style={{ alignItems: "center", gap: 36 }}>
          <div>
            <span className="pnc-eyebrow">Local-First Architecture • 5 Android Apps</span>
            <h1
              style={{
                fontSize: "clamp(2rem, 4vw, 3.2rem)",
                lineHeight: 1.08,
                marginTop: 18,
                marginBottom: 16
              }}
            >
              Restaurant POS built for full-speed offline counters and safe cloud visibility
            </h1>
            <p style={{ fontSize: 16.5, color: "var(--pnc-muted)", marginBottom: 24, maxWidth: 560 }}>
              Run your entire floor on a dedicated Windows &amp; LAN outlet hub that never stalls when
              internet drops. Pair seamlessly with 5 purpose-built Android apps —{" "}
              <strong>Captain, KDS, Owner, Manager, and Attendance</strong> — for sub-second KOT routing
              and cryptographic multi-outlet reconciliation.
            </p>
            <div style={{ display: "flex", gap: 12, flexWrap: "wrap", marginBottom: 26 }}>
              <AppLink
                to={session ? "/portal/onboarding" : "/signup"}
                className="pnc-btn pnc-btn-primary"
              >
                {session ? "Continue Portal Onboarding" : `Start ${trialDays}-Day Free Trial`}
                <ArrowRightIcon size={16} />
              </AppLink>
              <AppLink to="/pricing" className="pnc-btn pnc-btn-secondary">
                Explore POS Editions
              </AppLink>
            </div>
            <div
              style={{
                display: "flex",
                flexWrap: "wrap",
                gap: 14,
                paddingTop: 18,
                borderTop: "1px solid var(--pnc-border)"
              }}
            >
              {ANDROID_APPS.map((app) => (
                <span key={app.name} className="pnc-badge pnc-badge-slate">
                  {app.name} APK
                </span>
              ))}
            </div>
          </div>

          {/* Architectural Floor Card */}
          <div className="pnc-card" style={{ padding: 24, boxShadow: "var(--pnc-shadow-md)" }}>
            <div
              style={{
                display: "flex",
                alignItems: "center",
                justifyContent: "space-between",
                gap: 10,
                paddingBottom: 14,
                borderBottom: "1px solid var(--pnc-border)",
                flexWrap: "wrap"
              }}
            >
              <span className="pnc-mono" style={{ fontSize: 12, fontWeight: 700, color: "var(--pnc-obsidian)" }}>
                HUB-LOCAL-01 • LAN PRIMARY
              </span>
              <span className="pnc-badge pnc-badge-blue">Local LAN Topology</span>
            </div>

            <div className="pnc-grid-2" style={{ marginTop: 16, gap: 12 }}>
              <div style={{ padding: 14, borderRadius: 10, background: "var(--pnc-surface-low)", border: "1px solid var(--pnc-border)" }}>
                <div style={{ display: "flex", justifyContent: "space-between", fontSize: 11, fontWeight: 700, color: "var(--pnc-blue)" }}>
                  <span>CAPTAIN TERMINAL</span>
                  <span>LAN</span>
                </div>
                <div style={{ fontWeight: 800, fontSize: 18, marginTop: 6 }}>Tableside Course Fire</div>
                <div style={{ fontSize: 12.5, color: "var(--pnc-muted)" }}>
                  Queued locally in SQLite WAL even offline
                </div>
              </div>
              <div style={{ padding: 14, borderRadius: 10, background: "var(--pnc-surface-low)", border: "1px solid var(--pnc-border)" }}>
                <div style={{ display: "flex", justifyContent: "space-between", fontSize: 11, fontWeight: 700, color: "var(--pnc-gold-ink)" }}>
                  <span>KDS EXPO</span>
                  <span>SUB-SECOND</span>
                </div>
                <div style={{ fontWeight: 800, fontSize: 18, marginTop: 6 }}>Station Ticket Split</div>
                <div style={{ fontSize: 12.5, color: "var(--pnc-muted)" }}>
                  Automatic print + kitchen bump reconciliation
                </div>
              </div>
            </div>

            <div style={{ marginTop: 16, display: "flex", flexDirection: "column", gap: 8 }}>
              <div style={{ display: "flex", justifyContent: "space-between", padding: "9px 12px", borderRadius: 8, border: "1px solid var(--pnc-border)", fontSize: 13 }}>
                <span><strong>POS Editions Loaded</strong></span>
                <span className="pnc-mono" style={{ color: "var(--pnc-green)", fontWeight: 700 }}>
                  {plans ? `${plans.posVariants.length} Editions Live` : "Loading Catalog"}
                </span>
              </div>
              <div style={{ display: "flex", justifyContent: "space-between", padding: "9px 12px", borderRadius: 8, border: "1px solid var(--pnc-border)", fontSize: 13 }}>
                <span><strong>Hardware Binding</strong></span>
                <span className="pnc-badge pnc-badge-gold">Ed25519 Signed</span>
              </div>
              <div style={{ display: "flex", justifyContent: "space-between", padding: "9px 12px", borderRadius: 8, border: "1px solid var(--pnc-border)", fontSize: 13 }}>
                <span><strong>Tax Packs Included</strong></span>
                <span className="pnc-mono" style={{ fontSize: 12 }}>IN-GST • US • EU • GCC</span>
              </div>
            </div>
          </div>
        </div>
      </section>

      {/* Vertical Presets Showcase */}
      <section className="pnc-container" style={{ paddingTop: 28, paddingBottom: 36 }}>
        <div style={{ display: "flex", justifyContent: "space-between", alignItems: "flex-end", gap: 16, flexWrap: "wrap", marginBottom: 18 }}>
          <div>
            <span className="pnc-eyebrow">Hospitality Verticals</span>
            <h2 style={{ fontSize: 28, marginTop: 10 }}>Tailored workflows for 11 hospitality formats</h2>
          </div>
          <AppLink to="/features" className="pnc-btn pnc-btn-secondary pnc-btn-sm">
            Inspect All Profiles <ArrowRightIcon size={14} />
          </AppLink>
        </div>

        <div style={{ display: "flex", gap: 8, flexWrap: "wrap", marginBottom: 16 }}>
          {(profiles.length > 0 ? profiles : [
            { id: "fine-dining", displayName: "Full Service Dining", description: "Floor plan, course firing, and table timers.", legacyPosProfile: "FullService", recommendedModules: ["POS_CORE", "KDS", "INVENTORY_BOM"] },
            { id: "cafe-coffee", displayName: "Cafe & Coffee House", description: "Modifiers, scale billing, and loyalty ledger.", legacyPosProfile: "CafeBakery", recommendedModules: ["POS_CORE", "QR_ORDERING"] },
            { id: "qsr-counter", displayName: "QSR Counter", description: "High-speed token queues and dual screen.", legacyPosProfile: "QSR", recommendedModules: ["POS_CORE", "KDS"] }
          ]).map((preset) => {
            const active = activePreset?.id === preset.id;
            return (
              <button
                key={preset.id}
                type="button"
                onClick={() => setSelectedVertical(preset.id)}
                className={`pnc-btn pnc-btn-sm ${active ? "pnc-btn-primary" : "pnc-btn-secondary"}`}
              >
                {preset.displayName}
              </button>
            );
          })}
        </div>

        {activePreset && (
          <div className="pnc-card" style={{ display: "flex", justifyContent: "space-between", alignItems: "center", gap: 18, flexWrap: "wrap" }}>
            <div style={{ maxWidth: 720 }}>
              <div style={{ fontSize: 12, fontWeight: 700, color: "var(--pnc-blue)", textTransform: "uppercase", letterSpacing: "0.06em" }}>
                POS Engine Mapping: {activePreset.legacyPosProfile}
              </div>
              <h3 style={{ fontSize: 20, marginTop: 4 }}>{activePreset.displayName}</h3>
              <p style={{ color: "var(--pnc-muted)", margin: "6px 0 10px" }}>{activePreset.description}</p>
              <div style={{ display: "flex", gap: 6, flexWrap: "wrap" }}>
                {activePreset.recommendedModules.map((mod) => (
                  <span key={mod} className="pnc-badge pnc-badge-slate pnc-mono">
                    {mod}
                  </span>
                ))}
              </div>
            </div>
            <AppLink
              to={session ? `/portal/onboarding?preset=${encodeURIComponent(activePreset.id)}` : `/signup?preset=${encodeURIComponent(activePreset.id)}`}
              className="pnc-btn pnc-btn-primary"
            >
              Configure {activePreset.displayName}
              <ArrowRightIcon size={15} />
            </AppLink>
          </div>
        )}
      </section>

      {/* Core Architecture Pillars */}
      <section className="pnc-container" style={{ paddingTop: 20, paddingBottom: 36 }}>
        <span className="pnc-eyebrow">Core Architecture</span>
        <h2 style={{ fontSize: 28, marginTop: 10, marginBottom: 18 }}>
          Engineered for zero-downtime hospitality operations
        </h2>
        <div className="pnc-grid-3">
          <div className="pnc-card">
            <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", marginBottom: 14 }}>
              <CpuIcon size={22} />
              <span className="pnc-badge pnc-badge-blue">LAN-First</span>
            </div>
            <h3 style={{ fontSize: 18 }}>Zero-Internet LAN Failover</h3>
            <p style={{ color: "var(--pnc-muted)", fontSize: 14, marginTop: 8 }}>
              Your dedicated Local Outlet Hub keeps every Captain tablet, KDS screen, and ESC/POS printer
              operating over local Wi-Fi even during complete WAN outages.
            </p>
          </div>

          <div className="pnc-card">
            <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", marginBottom: 14 }}>
              <KeyIcon size={22} />
              <span className="pnc-badge pnc-badge-gold">Ed25519</span>
            </div>
            <h3 style={{ fontSize: 18 }}>Cryptographic Ed25519 Licensing</h3>
            <p style={{ color: "var(--pnc-muted)", fontSize: 14, marginTop: 8 }}>
              Every outlet hub receives an offline-verifiable hardware-bound signed entitlement bundle with
              tamper-evident lease checks and device revocation.
            </p>
          </div>

          <div className="pnc-card">
            <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", marginBottom: 14 }}>
              <ShieldCheckIcon size={22} />
              <span className="pnc-badge pnc-badge-green">Fiscal Packs</span>
            </div>
            <h3 style={{ fontSize: 18 }}>4 Built-In Jurisdiction Tax Packs</h3>
            <p style={{ color: "var(--pnc-muted)", fontSize: 14, marginTop: 8 }}>
              Deploy compliant statutory rules out-of-the-box for India GST &amp; DPDP, United States Sales Tax,
              European Union GDPR &amp; TSE, and GCC ZATCA Phase 2.
            </p>
          </div>
        </div>
      </section>

      {/* 5-Step Onboarding Flow */}
      <section className="pnc-container" style={{ paddingTop: 12 }}>
        <div className="pnc-card" style={{ background: "var(--pnc-surface-low)" }}>
          <span className="pnc-eyebrow">Deployment Workflow</span>
          <h2 style={{ fontSize: 24, marginTop: 10, marginBottom: 18 }}>From signup to live counter in 5 steps</h2>
          <div className="pnc-grid-5">
            {[
              ["01", "Create Owner Account", "Register restaurant brand & choose your statutory tax pack."],
              ["02", "Configure Outlet & Seats", "Pick hospitality format, device role counts & add-on modules."],
              ["03", "Activate Trial or Plan", `Start your ${trialDays}-day trial or verified commercial subscription.`],
              ["04", "Download Installers", "Fetch Windows Master Hub + signed Android APKs in Portal."],
              ["05", "Pair & Go Live", "Import activation kit over local LAN and monitor cloud pulse."]
            ].map(([num, title, desc]) => (
              <div key={num} className="pnc-card" style={{ padding: 14 }}>
                <div className="pnc-mono" style={{ fontSize: 12, fontWeight: 700, color: "var(--pnc-blue)" }}>
                  STEP {num}
                </div>
                <div style={{ fontWeight: 700, fontSize: 14.5, marginTop: 6 }}>{title}</div>
                <div style={{ fontSize: 12.5, color: "var(--pnc-muted)", marginTop: 4 }}>{desc}</div>
              </div>
            ))}
          </div>
        </div>
      </section>
    </div>
  );
};

export const FeaturesPage: React.FC<{ focusSection?: "all" | "pos" | "inventory" | "billing" | "multi-outlet" }> = ({
  focusSection = "all"
}) => {
  const [jurisdictions, setJurisdictions] = useState<JurisdictionCatalogItem[]>([]);
  const [plans, setPlans] = useState<PublicPlansCatalog | null>(null);
  const [err, setErr] = useState("");

  useEffect(() => {
    Promise.all([fetchJurisdictions(), fetchPublicPlans()])
      .then(([j, p]) => {
        setJurisdictions(j);
        setPlans(p);
      })
      .catch((e) => setErr(e instanceof Error ? e.message : "Failed to load catalog"));
  }, []);

  const tabs = [
    { key: "all", label: "Platform Overview", to: "/features" },
    { key: "pos", label: "POS & 5 Android Apps", to: "/features/pos" },
    { key: "inventory", label: "Inventory & Recipes", to: "/features/inventory" },
    { key: "billing", label: "Billing & Tax Reports", to: "/features/billing" },
    { key: "multi-outlet", label: "Multi-Outlet Sync", to: "/features/multi-outlet" }
  ];

  return (
    <div className="pnc-container" style={{ paddingTop: 40, paddingBottom: 48 }}>
      <span className="pnc-eyebrow">Hospitality Architecture</span>
      <h1 style={{ fontSize: "clamp(1.8rem, 3.2vw, 2.6rem)", marginTop: 12 }}>
        Purpose-built for offline speed, kitchen precision, and cloud control
      </h1>
      <p style={{ color: "var(--pnc-muted)", maxWidth: 720, marginTop: 10 }}>
        Explore how PINNACLE separates local LAN floor execution from isolated PostgreSQL multi-tenant
        analytics without compromising speed when internet drops.
      </p>

      <div style={{ display: "flex", gap: 8, flexWrap: "wrap", marginTop: 20, marginBottom: 28 }}>
        {tabs.map((tab) => (
          <AppLink
            key={tab.key}
            to={tab.to}
            className={`pnc-btn pnc-btn-sm ${focusSection === tab.key ? "pnc-btn-primary" : "pnc-btn-secondary"}`}
          >
            {tab.label}
          </AppLink>
        ))}
      </div>

      {err && (
        <div className="pnc-alert pnc-alert-error" style={{ marginBottom: 20 }}>
          <AlertIcon size={18} />
          <span>{err}</span>
        </div>
      )}

      {(focusSection === "all" || focusSection === "pos") && (
        <section style={{ marginBottom: 32 }}>
          <h2 style={{ fontSize: 22, marginBottom: 14 }}>Local Outlet Hub + 5 Native Android Apps</h2>
          <div className="pnc-grid-5">
            {ANDROID_APPS.map((app) => (
              <div key={app.name} className="pnc-card">
                <span className="pnc-badge pnc-badge-gold">Android APK</span>
                <h3 style={{ fontSize: 17, marginTop: 10 }}>{app.name} App</h3>
                <p style={{ fontSize: 13, color: "var(--pnc-muted)", marginTop: 6 }}>{app.role}</p>
              </div>
            ))}
          </div>
          {plans && (
            <div className="pnc-card" style={{ marginTop: 16 }}>
              <h3 style={{ fontSize: 16, marginBottom: 12 }}>Available POS Editions in Live Catalog</h3>
              <div className="pnc-grid-3">
                {plans.posVariants.map((variant) => (
                  <div key={variant.id} style={{ padding: 14, borderRadius: 8, background: "var(--pnc-surface-low)" }}>
                    <div style={{ fontWeight: 700 }}>{variant.displayName}</div>
                    <div style={{ fontSize: 13, color: "var(--pnc-muted)", marginTop: 4 }}>{variant.description}</div>
                  </div>
                ))}
              </div>
            </div>
          )}
        </section>
      )}

      {(focusSection === "all" || focusSection === "inventory") && (
        <section className="pnc-card" style={{ marginBottom: 24 }}>
          <div style={{ display: "flex", alignItems: "center", gap: 10, marginBottom: 10 }}>
            <LayersIcon size={20} />
            <h2 style={{ fontSize: 20 }}>Recipe BOM, Stock Deduction &amp; Central Kitchen Indents</h2>
          </div>
          <p style={{ color: "var(--pnc-muted)", marginBottom: 14 }}>
            Enable the <code className="pnc-mono">INVENTORY_BOM</code> module per outlet to bind recipes directly
            to modifier deductions, purchase orders, vendor variance tracking, and wastage logs — processed locally
            even during peak dinner service offline.
          </p>
          <div className="pnc-grid-3">
            <div style={{ padding: 12, borderRadius: 8, background: "var(--pnc-surface-low)" }}>
              <strong>Live Recipe Depletion</strong>
              <div style={{ fontSize: 13, color: "var(--pnc-muted)" }}>Automatic gram/ml subtraction per fired KOT.</div>
            </div>
            <div style={{ padding: 12, borderRadius: 8, background: "var(--pnc-surface-low)" }}>
              <strong>Threshold &amp; Item-86 Sync</strong>
              <div style={{ fontSize: 13, color: "var(--pnc-muted)" }}>Flags stockouts back to Captain tablets &amp; aggregators.</div>
            </div>
            <div style={{ padding: 12, borderRadius: 8, background: "var(--pnc-surface-low)" }}>
              <strong>Variance Audit Ready</strong>
              <div style={{ fontSize: 13, color: "var(--pnc-muted)" }}>Shift-end reconciliation across physical &amp; system stock.</div>
            </div>
          </div>
        </section>
      )}

      {(focusSection === "all" || focusSection === "billing") && (
        <section className="pnc-card" style={{ marginBottom: 24 }}>
          <h2 style={{ fontSize: 20, marginBottom: 10 }}>Statutory Fiscal Engines &amp; Tax Jurisdiction Packs</h2>
          <p style={{ color: "var(--pnc-muted)", marginBottom: 14 }}>
            Live tax rule packs served directly from Control Plane (<code className="pnc-mono">/api/v1/catalog/jurisdictions</code>):
          </p>
          <div className="pnc-grid-2">
            {jurisdictions.map((j) => (
              <div key={j.packId} style={{ padding: 14, border: "1px solid var(--pnc-border)", borderRadius: 10 }}>
                <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", gap: 8 }}>
                  <strong>{j.displayName}</strong>
                  <span className="pnc-badge pnc-badge-blue pnc-mono">{j.packId}</span>
                </div>
                <div style={{ fontSize: 13, color: "var(--pnc-muted)", marginTop: 6 }}>
                  Currency: <strong>{j.currencyCode}</strong> • Privacy: {j.privacyRegime} • Food Safety: {j.foodSafetyLabel}
                </div>
              </div>
            ))}
          </div>
        </section>
      )}

      {(focusSection === "all" || focusSection === "multi-outlet") && (
        <section className="pnc-card-dark">
          <div style={{ display: "flex", alignItems: "center", gap: 10, marginBottom: 10 }}>
            <ActivityIcon size={20} color="#fed65b" />
            <h2 style={{ fontSize: 20, color: "#ffffff" }}>Multi-Outlet Cloud Pulse &amp; Remote Approvals</h2>
          </div>
          <p style={{ color: "#cbd5e1", maxWidth: 740 }}>
            Every outlet runs asynchronously on its local LAN and replicates signed order ledgers, shift health,
            cash variance, void/refund exceptions, and discount override requests to your PostgreSQL RLS-isolated
            Owner Portal whenever connectivity is present.
          </p>
          <div style={{ marginTop: 16 }}>
            <AppLink to="/signup" className="pnc-btn pnc-btn-gold">
              Launch Multi-Outlet Trial <ArrowRightIcon size={15} />
            </AppLink>
          </div>
        </section>
      )}
    </div>
  );
};

export const IntegrationsPage: React.FC = () => {
  const [jurisdictions, setJurisdictions] = useState<JurisdictionCatalogItem[]>([]);
  const [packFilter, setPackFilter] = useState<string>("ALL");
  const [providers, setProviders] = useState<PaymentProviderCatalogItem[]>([]);
  const [aggregators, setAggregators] = useState<AggregatorCatalogItem[]>([]);
  const [loading, setLoading] = useState(true);
  const [err, setErr] = useState("");

  const loadIntegrations = async (packId: string) => {
    setLoading(true);
    setErr("");
    try {
      const param = packId === "ALL" ? undefined : packId;
      const [jList, pList, aList] = await Promise.all([
        jurisdictions.length ? Promise.resolve(jurisdictions) : fetchJurisdictions(),
        fetchPaymentProviders(param),
        fetchAggregators(param)
      ]);
      if (jurisdictions.length === 0) setJurisdictions(jList);
      setProviders(pList);
      setAggregators(aList);
    } catch (e) {
      setErr(e instanceof Error ? e.message : "Could not load integrations");
    } finally {
      setLoading(false);
    }
  };

  useEffect(() => {
    void loadIntegrations(packFilter);
  }, [packFilter]);

  return (
    <div className="pnc-container" style={{ paddingTop: 40, paddingBottom: 48 }}>
      <span className="pnc-eyebrow">Hardware &amp; Ecosystem</span>
      <h1 style={{ fontSize: "clamp(1.8rem, 3.2vw, 2.5rem)", marginTop: 12 }}>
        Certified Payment Terminals &amp; Food Delivery Aggregators
      </h1>
      <p style={{ color: "var(--pnc-muted)", maxWidth: 680, marginTop: 8 }}>
        Filter certified payment bridges and food aggregator adapters dynamically by statutory jurisdiction.
      </p>

      <div style={{ display: "flex", gap: 8, flexWrap: "wrap", marginTop: 20, marginBottom: 24 }}>
        <button
          type="button"
          onClick={() => setPackFilter("ALL")}
          className={`pnc-btn pnc-btn-sm ${packFilter === "ALL" ? "pnc-btn-primary" : "pnc-btn-secondary"}`}
        >
          All Jurisdictions
        </button>
        {jurisdictions.map((j) => (
          <button
            key={j.packId}
            type="button"
            onClick={() => setPackFilter(j.packId)}
            className={`pnc-btn pnc-btn-sm ${packFilter === j.packId ? "pnc-btn-primary" : "pnc-btn-secondary"}`}
          >
            {j.displayName} ({j.currencyCode})
          </button>
        ))}
      </div>

      {err && (
        <div className="pnc-alert pnc-alert-error" style={{ marginBottom: 20 }}>
          <AlertIcon size={18} />
          <span>{err}</span>
        </div>
      )}

      {loading ? (
        <div className="pnc-card">Loading live gateway &amp; aggregator catalog...</div>
      ) : (
        <>
          <h2 style={{ fontSize: 20, marginBottom: 14 }}>Payment Terminals &amp; Online Gateways ({providers.length})</h2>
          <div className="pnc-grid-2" style={{ marginBottom: 32 }}>
            {providers.map((p) => (
              <div key={p.providerId} className="pnc-card">
                <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", gap: 8 }}>
                  <h3 style={{ fontSize: 17 }}>{p.displayName}</h3>
                  <span className="pnc-badge pnc-badge-blue">{p.driverType}</span>
                </div>
                <p style={{ fontSize: 13.5, color: "var(--pnc-muted)", marginTop: 8 }}>{p.complianceNotes}</p>
                <div style={{ display: "flex", gap: 6, flexWrap: "wrap", marginTop: 12 }}>
                  {p.supportedModes.map((mode) => (
                    <span key={mode} className="pnc-badge pnc-badge-slate pnc-mono">
                      {mode}
                    </span>
                  ))}
                </div>
              </div>
            ))}
          </div>

          <h2 style={{ fontSize: 20, marginBottom: 14 }}>Delivery Aggregator Adapters ({aggregators.length})</h2>
          <div className="pnc-grid-2">
            {aggregators.map((a) => (
              <div key={a.aggregatorId} className="pnc-card">
                <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", gap: 8 }}>
                  <h3 style={{ fontSize: 17 }}>{a.displayName}</h3>
                  <span className="pnc-badge pnc-badge-gold">{a.adapterType}</span>
                </div>
                <div style={{ fontSize: 13, color: "var(--pnc-muted)", marginTop: 8 }}>
                  Jurisdictions: <span className="pnc-mono">{a.supportedJurisdictions.join(", ")}</span>
                </div>
              </div>
            ))}
          </div>
        </>
      )}
    </div>
  );
};

export const PricingPage: React.FC<{ session: ClientSession | null }> = ({ session }) => {
  const [plans, setPlans] = useState<PublicPlansCatalog | null>(null);
  const [currency, setCurrency] = useState<"INR" | "USD">("INR");
  const [cycle, setCycle] = useState<"MONTHLY" | "ANNUAL">("MONTHLY");
  const [err, setErr] = useState("");

  useEffect(() => {
    fetchPublicPlans()
      .then(setPlans)
      .catch((e) => setErr(e instanceof Error ? e.message : "Could not load pricing catalog"));
  }, []);

  const trialDays = plans?.defaultTrialDays ?? 14;

  return (
    <div className="pnc-container" style={{ paddingTop: 40, paddingBottom: 48 }}>
      <div style={{ textAlign: "center", maxWidth: 740, margin: "0 auto 30px" }}>
        <span className="pnc-eyebrow">Pricing &amp; POS Editions</span>
        <h1 style={{ fontSize: "clamp(1.9rem, 3.5vw, 2.8rem)", marginTop: 12 }}>
          Transparent POS Editions for Every Hospitality Format
        </h1>
        <p style={{ color: "var(--pnc-muted)", marginTop: 10 }}>
          Start with a {trialDays}-day hardware-bound trial, then subscribe per outlet with optional
          specialized modules synced directly from the PINNACLE Control Plane.
        </p>

        <div style={{ display: "flex", justifyContent: "center", gap: 12, flexWrap: "wrap", marginTop: 20 }}>
          <div style={{ display: "inline-flex", border: "1px solid var(--pnc-border)", borderRadius: 10, padding: 3, background: "var(--pnc-surface)" }}>
            <button
              type="button"
              onClick={() => setCurrency("INR")}
              className={`pnc-btn pnc-btn-sm ${currency === "INR" ? "pnc-btn-primary" : "pnc-btn-ghost"}`}
            >
              India (INR GST)
            </button>
            <button
              type="button"
              onClick={() => setCurrency("USD")}
              className={`pnc-btn pnc-btn-sm ${currency === "USD" ? "pnc-btn-primary" : "pnc-btn-ghost"}`}
            >
              International (USD)
            </button>
          </div>

          <div style={{ display: "inline-flex", border: "1px solid var(--pnc-border)", borderRadius: 10, padding: 3, background: "var(--pnc-surface)" }}>
            <button
              type="button"
              onClick={() => setCycle("MONTHLY")}
              className={`pnc-btn pnc-btn-sm ${cycle === "MONTHLY" ? "pnc-btn-primary" : "pnc-btn-ghost"}`}
            >
              Monthly Billing
            </button>
            <button
              type="button"
              onClick={() => setCycle("ANNUAL")}
              className={`pnc-btn pnc-btn-sm ${cycle === "ANNUAL" ? "pnc-btn-primary" : "pnc-btn-ghost"}`}
            >
              Annual (Save 20%)
            </button>
          </div>
        </div>
      </div>

      {err && (
        <div className="pnc-alert pnc-alert-error" style={{ marginBottom: 20 }}>
          <AlertIcon size={18} />
          <span>{err}</span>
        </div>
      )}

      {!plans ? (
        <div className="pnc-card">Loading live pricing tiers...</div>
      ) : (
        <>
          <div className="pnc-grid-3" style={{ marginBottom: 32 }}>
            {plans.posVariants.map((variant, idx) => {
              const basePrice = currency === "INR" ? variant.monthlyPriceInr : variant.monthlyPriceUsd;
              const displayed = cycle === "ANNUAL" ? Math.round(basePrice * 0.8) : basePrice;
              const symbol = currency === "INR" ? "INR " : "$";
              const featured = variant.id === "FullService" || idx === 2;
              return (
                <div
                  key={variant.id}
                  className={`pnc-card ${featured ? "pnc-card-featured" : ""}`}
                  style={{ display: "flex", flexDirection: "column", justifyContent: "space-between", gap: 16 }}
                >
                  <div>
                    <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", gap: 8 }}>
                      <span className="pnc-mono" style={{ fontSize: 11, fontWeight: 700, color: "var(--pnc-subtle)" }}>
                        EDITION {String(idx + 1).padStart(2, "0")}
                      </span>
                      {featured && <span className="pnc-badge pnc-badge-gold">Most Popular</span>}
                    </div>
                    <h2 style={{ fontSize: 20, marginTop: 8 }}>{variant.displayName}</h2>
                    <p style={{ fontSize: 13.5, color: "var(--pnc-muted)", marginTop: 6 }}>{variant.description}</p>
                    <div style={{ marginTop: 16, paddingTop: 14, borderTop: "1px solid var(--pnc-border)" }}>
                      <div style={{ fontSize: 28, fontWeight: 800, color: "var(--pnc-obsidian)" }}>
                        {symbol}
                        {displayed.toLocaleString(currency === "INR" ? "en-IN" : "en-US")}
                        <span style={{ fontSize: 13, fontWeight: 500, color: "var(--pnc-subtle)" }}>/outlet/mo</span>
                      </div>
                      <div style={{ fontSize: 12, color: "var(--pnc-subtle)", marginTop: 2 }}>
                        {cycle === "ANNUAL" ? "Billed annually (20% discount applied)" : "Billed monthly per outlet"}
                      </div>
                    </div>
                    <div style={{ marginTop: 14 }}>
                      <div style={{ fontSize: 11.5, fontWeight: 700, textTransform: "uppercase", color: "var(--pnc-subtle)", marginBottom: 8 }}>
                        Recommended Modules
                      </div>
                      <div style={{ display: "flex", flexDirection: "column", gap: 6 }}>
                        {variant.recommendedModules.map((mod) => (
                          <div key={mod} style={{ display: "flex", alignItems: "center", gap: 6, fontSize: 13 }}>
                            <CheckCircleIcon size={15} />
                            <span className="pnc-mono" style={{ fontSize: 12 }}>{mod}</span>
                          </div>
                        ))}
                      </div>
                    </div>
                  </div>
                  <AppLink
                    to={session ? `/portal/onboarding?plan=${encodeURIComponent(variant.id)}` : `/signup?plan=${encodeURIComponent(variant.id)}`}
                    className={`pnc-btn ${featured ? "pnc-btn-primary" : "pnc-btn-secondary"}`}
                    style={{ width: "100%" }}
                  >
                    {session ? "Select Edition in Portal" : `Start ${trialDays}-Day Trial`}
                  </AppLink>
                </div>
              );
            })}
          </div>

          <div className="pnc-card">
            <h2 style={{ fontSize: 20, marginBottom: 14 }}>Add-On Operational Modules</h2>
            <div className="pnc-grid-4">
              {plans.addOnModules.map((mod) => (
                <div key={mod.id} style={{ padding: 14, borderRadius: 10, background: "var(--pnc-surface-low)", border: "1px solid var(--pnc-border)" }}>
                  <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", gap: 6 }}>
                    <strong>{mod.label}</strong>
                    {mod.required && <span className="pnc-badge pnc-badge-green">Included</span>}
                  </div>
                  <div className="pnc-mono" style={{ fontSize: 11.5, color: "var(--pnc-subtle)", marginTop: 6 }}>
                    {mod.id}
                  </div>
                </div>
              ))}
            </div>
          </div>
        </>
      )}
    </div>
  );
};

export const AboutPage: React.FC = () => (
  <div className="pnc-container" style={{ paddingTop: 40, paddingBottom: 48 }}>
    <span className="pnc-eyebrow">About PINNACLE</span>
    <h1 style={{ fontSize: "clamp(1.8rem, 3.2vw, 2.5rem)", marginTop: 12 }}>
      Local-first sovereignty built by PINNACLE Software Technologies Pvt. Ltd.
    </h1>
    <p style={{ color: "var(--pnc-muted)", maxWidth: 740, marginTop: 12 }}>
      Hospitality floors cannot afford SaaS websites blocking dinner rush because an ISP link dropped.
      PINNACLE pairs an ultra-fast local Windows/SQLite outlet hub with isolated single-tenant PostgreSQL
      Row Level Security in the cloud and Ed25519 offline entitlements.
    </p>

    <div className="pnc-grid-3" style={{ marginTop: 28 }}>
      <div className="pnc-card">
        <StoreIcon size={22} />
        <h3 style={{ fontSize: 17, marginTop: 10 }}>Outlet Autonomy First</h3>
        <p style={{ fontSize: 13.5, color: "var(--pnc-muted)", marginTop: 6 }}>
          Captain handhelds, KDS bump bars, ESC/POS receipts, and statutory invoices execute completely over
          your local outlet network.
        </p>
      </div>
      <div className="pnc-card">
        <ShieldCheckIcon size={22} />
        <h3 style={{ fontSize: 17, marginTop: 10 }}>Strict Tenant Privacy</h3>
        <p style={{ fontSize: 13.5, color: "var(--pnc-muted)", marginTop: 6 }}>
          Every customer query binds PostgreSQL <code className="pnc-mono">FORCE ROW LEVEL SECURITY</code>
          to your verified tenant UUID, isolated from platform administration consoles.
        </p>
      </div>
      <div className="pnc-card">
        <KeyIcon size={22} />
        <h3 style={{ fontSize: 17, marginTop: 10 }}>Tamper-Evident Trust</h3>
        <p style={{ fontSize: 13.5, color: "var(--pnc-muted)", marginTop: 6 }}>
          Entitlement bundles, software installers, and payment webhooks are cryptographically verified so
          unverified browser requests never forge licenses.
        </p>
      </div>
    </div>
  </div>
);

const FAQ_ITEMS = [
  {
    q: "Does the 14-day free trial require a credit card?",
    a: "No. Register a restaurant owner account, configure your primary outlet, and activate your trial inside the onboarding wizard without entering card numbers."
  },
  {
    q: "How does offline Ed25519 licensing work when internet is down?",
    a: "Your outlet downloads a cryptographically signed Activation Kit containing an Ed25519 entitlement bundle. The Local Hub verifies that signature offline and issues offline lease windows according to your active plan."
  },
  {
    q: "When does my free trial expiration clock start?",
    a: "Your configured trial duration begins when your trial bundle is activated, and the exact UTC expiration date stays consistent across your Customer Portal dashboard, Downloads panel, and Local Hub lease checks."
  },
  {
    q: "Can a restaurant owner access platform admin routes?",
    a: "No. Customer websites/portals and the Platform Operations Admin Console run on separate origin policies, separate JWT roles, and separate gateway routing. Customer logins can never open internal admin tools."
  },
  {
    q: "How are paid commercial subscriptions verified?",
    a: "Paid subscriptions compute authoritative pricing server-side from the Control Plane catalog and transition to PAID strictly upon cryptographic payment gateway signature and webhook verification."
  }
];

export const FaqPage: React.FC = () => {
  const [search, setSearch] = useState("");
  const filtered = FAQ_ITEMS.filter(
    (item) =>
      item.q.toLowerCase().includes(search.toLowerCase()) ||
      item.a.toLowerCase().includes(search.toLowerCase())
  );

  return (
    <div className="pnc-container" style={{ paddingTop: 40, paddingBottom: 48, maxWidth: 880 }}>
      <span className="pnc-eyebrow">Frequently Asked Questions</span>
      <h1 style={{ fontSize: "clamp(1.8rem, 3.2vw, 2.5rem)", marginTop: 12 }}>
        Licensing, Offline Hub &amp; Billing FAQ
      </h1>
      <div className="pnc-field" style={{ marginTop: 20, marginBottom: 24 }}>
        <label className="pnc-label" htmlFor="faq-search">Filter questions</label>
        <input
          id="faq-search"
          className="pnc-input"
          placeholder="Search offline licensing, trial, Ed25519, billing..."
          value={search}
          onChange={(e) => setSearch(e.target.value)}
        />
      </div>

      <div style={{ display: "flex", flexDirection: "column", gap: 12 }}>
        {filtered.length === 0 ? (
          <div className="pnc-card">No matching questions found for "{search}".</div>
        ) : (
          filtered.map((item) => (
            <details key={item.q} className="pnc-card" open>
              <summary style={{ fontWeight: 700, cursor: "pointer", listStyle: "none" }}>
                {item.q}
              </summary>
              <p style={{ color: "var(--pnc-muted)", marginTop: 10, marginBottom: 0 }}>{item.a}</p>
            </details>
          ))
        )}
      </div>
    </div>
  );
};

export const ContactPage: React.FC<{ session: ClientSession | null }> = ({ session }) => (
  <div className="pnc-container" style={{ paddingTop: 40, paddingBottom: 48, maxWidth: 920 }}>
    <span className="pnc-eyebrow">Support &amp; Sales Channels</span>
    <h1 style={{ fontSize: "clamp(1.8rem, 3.2vw, 2.5rem)", marginTop: 12 }}>Contact PINNACLE</h1>
    <p style={{ color: "var(--pnc-muted)", marginTop: 8 }}>
      Reach PINNACLE Software Technologies Pvt. Ltd. for enterprise multi-outlet rollouts or outlet support.
    </p>

    <div className="pnc-grid-2" style={{ marginTop: 24 }}>
      <div className="pnc-card">
        <h2 style={{ fontSize: 19 }}>Authenticated Owner Support Desk</h2>
        <p style={{ color: "var(--pnc-muted)", fontSize: 14, marginTop: 8 }}>
          Existing restaurant owners can create tracked support tickets tied directly to their tenant &amp; outlet
          metadata inside the Customer Portal.
        </p>
        <div style={{ marginTop: 16 }}>
          <AppLink to={session ? "/portal/support" : "/login"} className="pnc-btn pnc-btn-primary">
            {session ? "Open Portal Support Desk" : "Sign In to Open Support Ticket"}
            <ArrowRightIcon size={15} />
          </AppLink>
        </div>
      </div>

      <div className="pnc-card">
        <h2 style={{ fontSize: 19 }}>Pre-Sales &amp; Anonymous Inquiry Status</h2>
        <p style={{ color: "var(--pnc-muted)", fontSize: 14, marginTop: 8 }}>
          Anonymous public lead/contact form persistence requires a dedicated SMTP / CRM backend webhook relay
          not yet enabled on this Control Plane instance.
        </p>
        <div className="pnc-alert pnc-alert-info" style={{ marginTop: 12 }}>
          <AlertIcon size={16} />
          <span>
            Ready to test immediately? <AppLink to="/signup" style={{ textDecoration: "underline", fontWeight: 700 }}>Create a free trial account</AppLink> to unlock outlet provisioning &amp; support ticketing.
          </span>
        </div>
      </div>
    </div>
  </div>
);
