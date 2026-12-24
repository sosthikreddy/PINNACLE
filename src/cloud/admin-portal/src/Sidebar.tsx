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

import {
  Activity,
  Building2,
  CalendarClock,
  Cpu,
  CreditCard,
  FileClock,
  KeyRound,
  LayoutDashboard,
  LifeBuoy,
  LogOut,
  Moon,
  PackageCheck,
  ShieldCheck,
  SlidersHorizontal,
  Sun,
  Users
} from "lucide-react";
import { AdminLink, useAdminRouter } from "./router";
import type { ThemeMode } from "./types";

interface Props {
  counts: {
    pending: number;
    tenants: number;
    releases: number;
  };
  adminUser: string;
  theme: ThemeMode;
  onToggleTheme: () => void;
  onSignOut: () => void;
  approvalMode: "MANUAL" | "AUTO";
}

interface NavEntry {
  to: string;
  match: (path: string) => boolean;
  label: string;
  icon: typeof LayoutDashboard;
  badge?: number;
  urgent?: boolean;
}

export function Sidebar({
  counts,
  adminUser,
  theme,
  onToggleTheme,
  onSignOut,
  approvalMode
}: Props) {
  const { pathname } = useAdminRouter();

  const items: NavEntry[] = [
    {
      to: "/dashboard",
      match: (p) => p === "/" || p === "/dashboard",
      label: "Overview",
      icon: LayoutDashboard
    },
    {
      to: "/tenants",
      match: (p) => p === "/tenants" || p.startsWith("/tenants/"),
      label: "Tenants",
      icon: Building2,
      badge: counts.tenants
    },
    {
      to: "/subscriptions",
      match: (p) => p === "/subscriptions" || p === "/licenses",
      label: "Subscriptions & Licenses",
      icon: KeyRound,
      badge: counts.pending,
      urgent: counts.pending > 0
    },
    {
      to: "/plans",
      match: (p) => p === "/plans",
      label: "Plans & Trials",
      icon: CalendarClock
    },
    {
      to: "/payments",
      match: (p) => p === "/payments",
      label: "Payments",
      icon: CreditCard
    },
    {
      to: "/releases",
      match: (p) => p === "/releases",
      label: "Software Releases",
      icon: PackageCheck,
      badge: counts.releases
    },
    {
      to: "/devices",
      match: (p) => p === "/devices",
      label: "Fleet Devices",
      icon: Cpu
    },
    {
      to: "/audit-logs",
      match: (p) => p === "/audit-logs",
      label: "Audit Logs",
      icon: FileClock
    },
    {
      to: "/admin-users",
      match: (p) => p === "/admin-users" || p === "/roles",
      label: "Admin Users & Roles",
      icon: Users
    },
    {
      to: "/support",
      match: (p) => p === "/support" || p === "/system-health",
      label: "Support & Health",
      icon: LifeBuoy
    },
    {
      to: "/settings",
      match: (p) => p === "/settings",
      label: "Platform Settings",
      icon: SlidersHorizontal
    }
  ];

  const initials = (adminUser || "OP").slice(0, 2).toUpperCase();

  return (
    <aside className="rail" aria-label="Platform Operations Navigation">
      <div className="rail-brand">
        <img
          src="/pinnacle-favicon.svg"
          alt="PINNACLE Ops"
          width={30}
          height={30}
          className="rail-mark"
        />
        <div className="rail-brand-text">
          <span className="rail-name">PINNACLE OPS</span>
          <span className="rail-sub">Internal Control Plane</span>
        </div>
      </div>

      <nav className="rail-nav">
        {items.map((item) => {
          const Icon = item.icon;
          const active = item.match(pathname);
          return (
            <AdminLink
              key={item.to}
              to={item.to}
              className={`rail-link ${active ? "is-active" : ""}`}
            >
              <Icon size={16} strokeWidth={1.9} />
              <span className="rail-link-label">{item.label}</span>
              {item.badge !== undefined && (
                <span className={`rail-count ${item.urgent ? "is-urgent" : ""}`}>
                  {item.badge}
                </span>
              )}
            </AdminLink>
          );
        })}
      </nav>

      <div className="rail-mode">
        <span className="rail-mode-label">Approval Engine</span>
        <span className={`rail-mode-value ${approvalMode === "AUTO" ? "is-auto" : ""}`}>
          <ShieldCheck size={14} style={{ verticalAlign: "middle", marginRight: 5 }} />
          {approvalMode === "AUTO" ? "AUTO-PROVISION" : "MANUAL GATE"}
        </span>
      </div>

      <div className="rail-foot">
        <div className="rail-user">
          <div className="rail-avatar">{initials}</div>
          <div className="rail-user-text">
            <span className="rail-user-name">{adminUser}</span>
            <span className="rail-user-role">
              <Activity size={11} style={{ verticalAlign: "middle", marginRight: 4 }} />
              PlatformAdmin
            </span>
          </div>
        </div>

        <div className="rail-actions">
          <button
            type="button"
            className="rail-icon-btn"
            onClick={onToggleTheme}
            title={theme === "dark" ? "Switch to light mode" : "Switch to dark mode"}
            aria-label="Toggle color theme"
          >
            {theme === "dark" ? <Sun size={15} /> : <Moon size={15} />}
          </button>
          <button
            type="button"
            className="rail-icon-btn"
            onClick={onSignOut}
            title="Lock console & sign out"
            aria-label="Sign out"
          >
            <LogOut size={15} />
          </button>
        </div>
      </div>
    </aside>
  );
}
