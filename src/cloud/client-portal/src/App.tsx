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
import { AuthView } from "./components/AuthView";
import { LandingPitchView } from "./components/LandingPitchView";
import { LicenseWizardView } from "./components/LicenseWizardView";
import { SoftwareDownloadsView } from "./components/SoftwareDownloadsView";
import type {
  ClientAuthSession,
  LicenseRequestRecord,
  OwnerCloudDashboardPayload,
  OwnerCloudPulsePayload,
  PublicPlansCatalog,
  SoftwareDownloadsPayload
} from "./types";

type ClientTab = "home" | "auth" | "apply" | "downloads";
const SESSION_KEY = "pinnacle_client_session_v2";
const THEME_KEY = "pinnacle_theme_mode";

export function App() {
  const [theme, setTheme] = useState<"light" | "dark">(() =>
    localStorage.getItem(THEME_KEY) === "dark" ? "dark" : "light"
  );
  const [session, setSession] = useState<ClientAuthSession | null>(() => {
    try {
      const raw = sessionStorage.getItem(SESSION_KEY);
      return raw ? (JSON.parse(raw) as ClientAuthSession) : null;
    } catch {
      return null;
    }
  });
  const [tab, setTab] = useState<ClientTab>(() => (session ? "apply" : "home"));
  const [authMode, setAuthMode] = useState<"login" | "register">("register");
  const [preselectedPos, setPreselectedPos] = useState<string | undefined>();
  const [plans, setPlans] = useState<PublicPlansCatalog | null>(null);
  const [licenseReq, setLicenseReq] = useState<LicenseRequestRecord | null>(null);
  const [downloads, setDownloads] = useState<SoftwareDownloadsPayload | null>(null);
  const [cloudDash, setCloudDash] = useState<OwnerCloudDashboardPayload | null>(null);
  const [cloudPulse, setCloudPulse] = useState<OwnerCloudPulsePayload | null>(null);

  useEffect(() => {
    document.documentElement.setAttribute("data-theme", theme);
    localStorage.setItem(THEME_KEY, theme);
  }, [theme]);

  useEffect(() => {
    void fetch("/api/v1/public/plans")
      .then((r) => (r.ok ? r.json() : null))
      .then((d) => d && setPlans(d as PublicPlansCatalog))
      .catch(() => null);
  }, []);

  async function refreshOwnerWorkspace(active = session) {
    if (!active) return;
    const h = { Authorization: `Bearer ${active.accessToken}` };
    const [reqResp, dlResp, dashResp, pulseResp] = await Promise.all([
      fetch("/api/v1/client/license-request", { headers: h }),
      fetch("/api/v1/client/software-downloads", { headers: h }),
      fetch("/api/v1/owner/cloud/dashboard", { headers: h }),
      fetch("/api/v1/owner/cloud/pulse", { headers: h })
    ]);

    if (reqResp.status === 401) {
      handleSignOut();
      return;
    }

    if (reqResp.ok) {
      const rJson = (await reqResp.json()) as { exists: boolean; request?: LicenseRequestRecord };
      setLicenseReq(rJson.exists ? rJson.request ?? null : null);
      if (rJson.request && (rJson.request.status === "APPROVED_AWAITING_ACTIVATION" || rJson.request.status === "ACTIVE")) {
        setTab((cur) => (cur === "home" ? "downloads" : cur));
      }
    }
    if (dlResp.ok) {
      setDownloads((await dlResp.json()) as SoftwareDownloadsPayload);
    }
    if (dashResp.ok) {
      setCloudDash((await dashResp.json()) as OwnerCloudDashboardPayload);
    }
    if (pulseResp.ok) {
      setCloudPulse((await pulseResp.json()) as OwnerCloudPulsePayload);
    }
  }

  useEffect(() => {
    if (session) {
      void refreshOwnerWorkspace(session);
    }
  }, [session?.accessToken]);

  function handleAuthenticated(next: ClientAuthSession) {
    sessionStorage.setItem(SESSION_KEY, JSON.stringify(next));
    setSession(next);
    setTab("apply");
  }

  function handleSignOut() {
    sessionStorage.removeItem(SESSION_KEY);
    setSession(null);
    setLicenseReq(null);
    setDownloads(null);
    setCloudDash(null);
    setTab("home");
  }

  return (
    <div className="app-shell">
      <div className="container">
        <header className="topbar">
          <div className="brand-lockup" style={{ cursor: "pointer" }} onClick={() => setTab("home")}>
            <img src="/pinnacle-wordmark-horizontal.svg" alt="PINNACLE Hospitality" className="brand-logo" />
            <span className="pill accent">Restaurant POS Platform</span>
          </div>

          <nav className="nav-pills">
            <button type="button" className={`nav-pill ${tab === "home" ? "active" : ""}`} onClick={() => setTab("home")}>
              Solutions &amp; Pricing
            </button>
            {session ? (
              <>
                <button type="button" className={`nav-pill ${tab === "apply" ? "active" : ""}`} onClick={() => setTab("apply")}>
                  POS Requirements &amp; Plan
                </button>
                <button type="button" className={`nav-pill ${tab === "downloads" ? "active" : ""}`} onClick={() => setTab("downloads")}>
                  Software &amp; Outlets {downloads?.unlocked ? "✓" : ""}
                </button>
              </>
            ) : (
              <button
                type="button"
                className={`nav-pill ${tab === "auth" ? "active" : ""}`}
                onClick={() => {
                  setAuthMode("login");
                  setTab("auth");
                }}
              >
                Owner Sign In / Sign Up
              </button>
            )}
          </nav>

          <div className="toolbar-actions">
            <button
              type="button"
              className="theme-btn"
              onClick={() => setTheme((prev) => (prev === "light" ? "dark" : "light"))}
            >
              {theme === "light" ? "Dark Mode" : "Light Mode"}
            </button>
            {session && (
              <button type="button" className="btn btn-secondary" onClick={handleSignOut}>
                Sign Out ({session.restaurantBrandName})
              </button>
            )}
          </div>
        </header>

        {tab === "home" && (
          <LandingPitchView
            plans={plans}
            onRequestLicense={(posId) => {
              setPreselectedPos(posId);
              if (session) {
                setTab("apply");
              } else {
                setAuthMode("register");
                setTab("auth");
              }
            }}
            onSignIn={() => {
              if (session) setTab("apply");
              else {
                setAuthMode("login");
                setTab("auth");
              }
            }}
          />
        )}

        {tab === "auth" && <AuthView initialMode={authMode} onAuthenticated={handleAuthenticated} />}

        {tab === "apply" && session && (
          <LicenseWizardView
            session={session}
            plans={plans}
            currentRequest={licenseReq}
            preselectedPosId={preselectedPos}
            onRefreshState={() => refreshOwnerWorkspace(session)}
            onGoToDownloads={() => setTab("downloads")}
          />
        )}

        {tab === "downloads" && session && (
          <SoftwareDownloadsView
            downloads={downloads}
            cloudDashboard={cloudDash}
            cloudPulse={cloudPulse}
            accessToken={session.accessToken}
            onRefresh={() => refreshOwnerWorkspace(session)}
          />
        )}
      </div>
    </div>
  );
}
