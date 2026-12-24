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

import React, { useState } from "react";
import { AppLink, useCustomerRouter } from "../router";
import type { ClientSession } from "../types";
import {
  ActivityIcon,
  CloseIcon,
  CpuIcon,
  CreditCardIcon,
  DownloadIcon,
  FileTextIcon,
  HelpCircleIcon,
  KeyIcon,
  LayersIcon,
  LogOutIcon,
  MenuIcon,
  SettingsIcon,
  StoreIcon
} from "./Icons";

interface NavItem {
  label: string;
  to: string;
  icon: React.ReactNode;
}

const PORTAL_NAV: NavItem[] = [
  { label: "Dashboard", to: "/portal/dashboard", icon: <ActivityIcon size={17} /> },
  { label: "Onboarding Wizard", to: "/portal/onboarding", icon: <LayersIcon size={17} /> },
  { label: "Restaurant Profile", to: "/portal/restaurant", icon: <StoreIcon size={17} /> },
  { label: "Outlets & Gateways", to: "/portal/outlets", icon: <StoreIcon size={17} /> },
  { label: "Subscription & Plan", to: "/portal/subscription", icon: <CreditCardIcon size={17} /> },
  { label: "Billing & Payments", to: "/portal/billing", icon: <CreditCardIcon size={17} /> },
  { label: "Invoices", to: "/portal/invoices", icon: <FileTextIcon size={17} /> },
  { label: "License & Keys", to: "/portal/licenses", icon: <KeyIcon size={17} /> },
  { label: "Devices", to: "/portal/devices", icon: <CpuIcon size={17} /> },
  { label: "Software Downloads", to: "/portal/downloads", icon: <DownloadIcon size={17} /> },
  { label: "Account Settings", to: "/portal/settings", icon: <SettingsIcon size={17} /> },
  { label: "Support Desk", to: "/portal/support", icon: <HelpCircleIcon size={17} /> }
];

export const PortalLayout: React.FC<{
  session: ClientSession;
  onLogout: () => void;
  children: React.ReactNode;
}> = ({ session, onLogout, children }) => {
  const { pathname } = useCustomerRouter();
  const [drawerOpen, setDrawerOpen] = useState(false);

  return (
    <div className="pnc-portal-shell">
      {drawerOpen && (
        <div
          className="pnc-portal-backdrop"
          onClick={() => setDrawerOpen(false)}
          aria-hidden="true"
        />
      )}

      <aside className={`pnc-portal-sidebar ${drawerOpen ? "mobile-open" : ""}`} aria-label="Owner Portal Navigation">
        <div>
          <div style={{ display: "flex", alignItems: "center", justifyContent: "space-between", gap: 8 }}>
            <AppLink to="/portal/dashboard" className="pnc-brand-link" onClick={() => setDrawerOpen(false)}>
              <img
                src="/pinnacle-favicon.svg"
                alt=""
                style={{ width: 26, height: 26, borderRadius: 6 }}
              />
              <span style={{ fontWeight: 800, fontSize: 15, letterSpacing: "0.1em", color: "var(--pnc-obsidian)" }}>
                PINNACLE
              </span>
            </AppLink>
            {drawerOpen && (
              <button
                type="button"
                className="pnc-btn pnc-btn-ghost pnc-btn-sm"
                aria-label="Close portal menu"
                onClick={() => setDrawerOpen(false)}
              >
                <CloseIcon size={18} />
              </button>
            )}
          </div>

          <div
            style={{
              marginTop: 12,
              padding: "8px 10px",
              borderRadius: 8,
              background: "var(--pnc-surface-low)",
              border: "1px solid var(--pnc-border)"
            }}
          >
            <div style={{ fontSize: 10.5, fontWeight: 700, textTransform: "uppercase", color: "var(--pnc-subtle)" }}>
              Owner Workspace
            </div>
            <div style={{ fontWeight: 700, fontSize: 13.5, marginTop: 2 }}>{session.restaurantBrandName}</div>
            <div className="pnc-mono" style={{ fontSize: 11, color: "var(--pnc-blue)", marginTop: 2 }}>
              {session.jurisdictionPackId}
            </div>
          </div>

          <nav className="pnc-portal-nav">
            {PORTAL_NAV.map((item) => {
              const active = pathname === item.to;
              return (
                <AppLink
                  key={item.to}
                  to={item.to}
                  className={`pnc-portal-link ${active ? "active" : ""}`}
                  onClick={() => setDrawerOpen(false)}
                >
                  {item.icon}
                  <span>{item.label}</span>
                </AppLink>
              );
            })}
          </nav>
        </div>

        <div style={{ paddingTop: 14, borderTop: "1px solid var(--pnc-border)", display: "flex", flexDirection: "column", gap: 8 }}>
          <AppLink to="/" className="pnc-btn pnc-btn-ghost pnc-btn-sm" style={{ justifyContent: "flex-start" }}>
            Public Website
          </AppLink>
          <button
            type="button"
            className="pnc-btn pnc-btn-secondary pnc-btn-sm"
            style={{ justifyContent: "flex-start" }}
            onClick={onLogout}
          >
            <LogOutIcon size={15} />
            <span>Sign Out</span>
          </button>
        </div>
      </aside>

      <div className="pnc-portal-main">
        <header className="pnc-portal-topbar">
          <div style={{ display: "flex", alignItems: "center", gap: 10, minWidth: 0 }}>
            <button
              type="button"
              className="pnc-mobile-toggle"
              aria-label="Open portal navigation"
              onClick={() => setDrawerOpen(true)}
            >
              <MenuIcon size={19} />
            </button>
            <div style={{ minWidth: 0 }}>
              <div style={{ fontWeight: 700, fontSize: 14, overflow: "hidden", textOverflow: "ellipsis", whiteSpace: "nowrap" }}>
                {session.restaurantBrandName}
              </div>
              <div style={{ fontSize: 12, color: "var(--pnc-subtle)", overflow: "hidden", textOverflow: "ellipsis", whiteSpace: "nowrap" }}>
                {session.fullName} • {session.email}
              </div>
            </div>
          </div>

          <div style={{ display: "flex", alignItems: "center", gap: 8, flexShrink: 0 }}>
            <AppLink to="/portal/downloads" className="pnc-btn pnc-btn-secondary pnc-btn-sm">
              <DownloadIcon size={14} /> Installers
            </AppLink>
            <button type="button" className="pnc-btn pnc-btn-primary pnc-btn-sm" onClick={onLogout}>
              Sign Out
            </button>
          </div>
        </header>

        <main className="pnc-portal-content">{children}</main>
      </div>
    </div>
  );
};
