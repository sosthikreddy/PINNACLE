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
import { CloseIcon, MenuIcon } from "./Icons";

const PUBLIC_NAV = [
  { label: "Features", to: "/features" },
  { label: "POS & Hub", to: "/features/pos" },
  { label: "Integrations", to: "/integrations" },
  { label: "Pricing", to: "/pricing" },
  { label: "About", to: "/about" },
  { label: "FAQ", to: "/faq" },
  { label: "Contact", to: "/contact" }
];

export const PublicLayout: React.FC<{
  session: ClientSession | null;
  children: React.ReactNode;
}> = ({ session, children }) => {
  const { pathname } = useCustomerRouter();
  const [mobileOpen, setMobileOpen] = useState(false);

  return (
    <div style={{ minHeight: "100vh", display: "flex", flexDirection: "column" }}>
      <header className="pnc-nav-header">
        <div className="pnc-container pnc-nav-inner">
          <AppLink to="/" className="pnc-brand-link" aria-label="PINNACLE Homepage">
            <img
              src="/pinnacle-favicon.svg"
              alt=""
              style={{ width: 28, height: 28, borderRadius: 6 }}
            />
            <span style={{ fontWeight: 800, fontSize: 16, letterSpacing: "0.1em", color: "var(--pnc-obsidian)" }}>
              PINNACLE
            </span>
          </AppLink>

          <nav className="pnc-nav-links" aria-label="Primary website navigation">
            {PUBLIC_NAV.map((item) => {
              const active =
                item.to === "/features"
                  ? pathname === "/features" || pathname.startsWith("/features/inventory") || pathname.startsWith("/features/billing") || pathname.startsWith("/features/multi-outlet")
                  : pathname === item.to;
              return (
                <AppLink
                  key={item.to}
                  to={item.to}
                  className={`pnc-nav-item ${active ? "active" : ""}`}
                >
                  {item.label}
                </AppLink>
              );
            })}
          </nav>

          <div className="pnc-nav-actions">
            {session ? (
              <AppLink to="/portal/dashboard" className="pnc-btn pnc-btn-primary">
                Open Owner Portal
              </AppLink>
            ) : (
              <>
                <AppLink to="/login" className="pnc-btn pnc-btn-ghost">
                  Owner Sign In
                </AppLink>
                <AppLink to="/signup" className="pnc-btn pnc-btn-primary">
                  Start 14-Day Trial
                </AppLink>
              </>
            )}
          </div>

          <button
            type="button"
            className="pnc-mobile-toggle"
            aria-label={mobileOpen ? "Close navigation menu" : "Open navigation menu"}
            aria-expanded={mobileOpen}
            onClick={() => setMobileOpen((prev) => !prev)}
          >
            {mobileOpen ? <CloseIcon size={20} /> : <MenuIcon size={20} />}
          </button>
        </div>

        <div className={`pnc-mobile-drawer ${mobileOpen ? "open" : ""}`}>
          {PUBLIC_NAV.map((item) => (
            <AppLink
              key={item.to}
              to={item.to}
              className="pnc-nav-item"
              onClick={() => setMobileOpen(false)}
            >
              {item.label}
            </AppLink>
          ))}
          <div style={{ display: "flex", gap: 10, paddingTop: 8, flexWrap: "wrap" }}>
            {session ? (
              <AppLink
                to="/portal/dashboard"
                className="pnc-btn pnc-btn-primary"
                onClick={() => setMobileOpen(false)}
                style={{ width: "100%" }}
              >
                Open Owner Portal
              </AppLink>
            ) : (
              <>
                <AppLink
                  to="/login"
                  className="pnc-btn pnc-btn-secondary"
                  onClick={() => setMobileOpen(false)}
                  style={{ flex: 1 }}
                >
                  Owner Sign In
                </AppLink>
                <AppLink
                  to="/signup"
                  className="pnc-btn pnc-btn-primary"
                  onClick={() => setMobileOpen(false)}
                  style={{ flex: 1 }}
                >
                  Start 14-Day Trial
                </AppLink>
              </>
            )}
          </div>
        </div>
      </header>

      <main style={{ flex: 1 }}>{children}</main>

      <footer className="pnc-footer">
        <div
          className="pnc-container"
          style={{
            display: "flex",
            flexWrap: "wrap",
            alignItems: "center",
            justifyContent: "space-between",
            gap: 20
          }}
        >
          <div>
            <div style={{ display: "inline-flex", alignItems: "center", gap: 8, marginBottom: 6 }}>
              <img
                src="/pinnacle-favicon.svg"
                alt=""
                style={{ width: 24, height: 24, borderRadius: 6 }}
              />
              <span style={{ fontWeight: 800, fontSize: 15, letterSpacing: "0.1em", color: "var(--pnc-obsidian)" }}>
                PINNACLE
              </span>
            </div>
            <div style={{ fontSize: 12.5, color: "var(--pnc-subtle)" }}>
              Copyright © 2026 PINNACLE Software Technologies Pvt. Ltd. All rights reserved.
            </div>
          </div>

          <div
            style={{
              display: "flex",
              flexWrap: "wrap",
              gap: 18,
              fontSize: 13.5,
              color: "var(--pnc-muted)"
            }}
          >
            <AppLink to="/features">Features</AppLink>
            <AppLink to="/features/inventory">Inventory</AppLink>
            <AppLink to="/features/billing">Billing &amp; GST</AppLink>
            <AppLink to="/features/multi-outlet">Multi-Outlet</AppLink>
            <AppLink to="/integrations">Integrations</AppLink>
            <AppLink to="/pricing">Pricing</AppLink>
            <AppLink to="/about">About</AppLink>
            <AppLink to="/faq">FAQ</AppLink>
            <AppLink to="/contact">Contact</AppLink>
          </div>
        </div>
      </footer>
    </div>
  );
};
