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
  clearClientSession,
  loadClientSession,
  registerUnauthorizedHandler,
  saveClientSession
} from "./api";
import {
  CustomerLoginPage,
  CustomerSignupPage,
  SignupSuccessPage,
  VerifyAccountPage
} from "./components/AuthPages";
import { OnboardingWizardPage } from "./components/OnboardingWizardPage";
import {
  BillingPage,
  DevicesPage,
  DownloadsPage,
  InvoicesPage,
  LicensesPage,
  SettingsPage,
  SubscriptionPage,
  SupportPage
} from "./components/PortalBillingAndAccountPages";
import { PortalLayout } from "./components/PortalLayout";
import {
  OutletsPage,
  PortalDashboardPage,
  RestaurantProfilePage
} from "./components/PortalOperationsPages";
import { PublicLayout } from "./components/PublicLayout";
import {
  AboutPage,
  ContactPage,
  FaqPage,
  FeaturesPage,
  HomePage,
  IntegrationsPage,
  PricingPage
} from "./components/PublicMarketingPages";
import { AppLink, CustomerRouterProvider, useCustomerRouter } from "./router";
import type { ClientSession } from "./types";

const CustomerNotFoundPage: React.FC<{ session: ClientSession | null }> = ({ session }) => (
  <PublicLayout session={session}>
    <div className="pnc-container" style={{ paddingTop: 64, paddingBottom: 64, maxWidth: 600 }}>
      <div className="pnc-card" style={{ padding: 28 }}>
        <span className="pnc-badge pnc-badge-slate">404 • Route Not Found</span>
        <h1 style={{ fontSize: 26, marginTop: 12 }}>Page not found in PINNACLE Customer App</h1>
        <p style={{ color: "var(--pnc-muted)", marginTop: 8 }}>
          The requested URL is outside the Customer Website &amp; Owner Portal route manifest.
        </p>
        <div style={{ display: "flex", gap: 10, marginTop: 18 }}>
          <AppLink to="/" className="pnc-btn pnc-btn-primary">Return Home</AppLink>
          {session && (
            <AppLink to="/portal/dashboard" className="pnc-btn pnc-btn-secondary">
              Owner Dashboard
            </AppLink>
          )}
        </div>
      </div>
    </div>
  </PublicLayout>
);

const CustomerAppRoutes: React.FC = () => {
  const { pathname, navigate } = useCustomerRouter();
  const [session, setSession] = useState<ClientSession | null>(() => loadClientSession());
  const [sessionExpired, setSessionExpired] = useState(false);

  useEffect(() => {
    registerUnauthorizedHandler(() => {
      setSession(null);
      setSessionExpired(true);
      if (pathname.startsWith("/portal")) {
        navigate("/login", { replace: true });
      }
    });
    return () => registerUnauthorizedHandler(null);
  }, [navigate, pathname]);

  const handleAuthenticated = (nextSession: ClientSession) => {
    setSessionExpired(false);
    saveClientSession(nextSession);
    setSession(nextSession);
  };

  const handleLogout = () => {
    clearClientSession();
    setSession(null);
    setSessionExpired(false);
    navigate("/login");
  };

  // Protected Customer Portal tree (/portal/*)
  if (pathname === "/portal" || pathname.startsWith("/portal/")) {
    if (!session) {
      return (
        <CustomerLoginPage
          sessionExpiredBanner={sessionExpired}
          onAuthenticated={handleAuthenticated}
        />
      );
    }

    const portalContent = (() => {
      switch (pathname) {
        case "/portal":
        case "/portal/dashboard":
          return <PortalDashboardPage session={session} />;
        case "/portal/onboarding":
          return <OnboardingWizardPage session={session} />;
        case "/portal/restaurant":
          return <RestaurantProfilePage session={session} onSessionUpdate={handleAuthenticated} />;
        case "/portal/outlets":
          return <OutletsPage session={session} />;
        case "/portal/subscription":
          return <SubscriptionPage session={session} />;
        case "/portal/billing":
          return <BillingPage session={session} />;
        case "/portal/invoices":
          return <InvoicesPage session={session} />;
        case "/portal/licenses":
          return <LicensesPage session={session} />;
        case "/portal/devices":
          return <DevicesPage session={session} />;
        case "/portal/downloads":
          return <DownloadsPage session={session} />;
        case "/portal/settings":
          return <SettingsPage session={session} />;
        case "/portal/support":
          return <SupportPage session={session} />;
        default:
          return (
            <div className="pnc-card">
              <h2>Portal section not found</h2>
              <AppLink to="/portal/dashboard" className="pnc-btn pnc-btn-primary" style={{ marginTop: 12 }}>
                Back to Owner Dashboard
              </AppLink>
            </div>
          );
      }
    })();

    return (
      <PortalLayout session={session} onLogout={handleLogout}>
        {portalContent}
      </PortalLayout>
    );
  }

  // Dedicated Auth Routes
  if (pathname === "/login") {
    return (
      <CustomerLoginPage
        sessionExpiredBanner={sessionExpired}
        onAuthenticated={handleAuthenticated}
      />
    );
  }
  if (pathname === "/signup") {
    return <CustomerSignupPage onAuthenticated={handleAuthenticated} />;
  }
  if (pathname === "/verify") {
    return (
      <PublicLayout session={session}>
        <VerifyAccountPage session={session} />
      </PublicLayout>
    );
  }
  if (pathname === "/signup-success") {
    return (
      <PublicLayout session={session}>
        <SignupSuccessPage session={session} />
      </PublicLayout>
    );
  }

  // Public Website Routes
  switch (pathname) {
    case "/":
      return (
        <PublicLayout session={session}>
          <HomePage session={session} />
        </PublicLayout>
      );
    case "/features":
      return (
        <PublicLayout session={session}>
          <FeaturesPage focusSection="all" />
        </PublicLayout>
      );
    case "/features/pos":
      return (
        <PublicLayout session={session}>
          <FeaturesPage focusSection="pos" />
        </PublicLayout>
      );
    case "/features/inventory":
      return (
        <PublicLayout session={session}>
          <FeaturesPage focusSection="inventory" />
        </PublicLayout>
      );
    case "/features/billing":
      return (
        <PublicLayout session={session}>
          <FeaturesPage focusSection="billing" />
        </PublicLayout>
      );
    case "/features/multi-outlet":
      return (
        <PublicLayout session={session}>
          <FeaturesPage focusSection="multi-outlet" />
        </PublicLayout>
      );
    case "/integrations":
      return (
        <PublicLayout session={session}>
          <IntegrationsPage />
        </PublicLayout>
      );
    case "/pricing":
      return (
        <PublicLayout session={session}>
          <PricingPage session={session} />
        </PublicLayout>
      );
    case "/about":
      return (
        <PublicLayout session={session}>
          <AboutPage />
        </PublicLayout>
      );
    case "/contact":
      return (
        <PublicLayout session={session}>
          <ContactPage session={session} />
        </PublicLayout>
      );
    case "/faq":
      return (
        <PublicLayout session={session}>
          <FaqPage />
        </PublicLayout>
      );
    default:
      return <CustomerNotFoundPage session={session} />;
  }
};

export const App: React.FC = () => (
  <CustomerRouterProvider>
    <CustomerAppRoutes />
  </CustomerRouterProvider>
);

export default App;
