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

import { Building2, Inbox, LogOut, Moon, PackageOpen, ShieldCheck, Sun, type LucideIcon } from "lucide-react";
import type { ThemeMode } from "./types";

export type OpsTab = "queue" | "tenants" | "releases" | "policy";

interface Props {
  tab: OpsTab;
  onTab: (t: OpsTab) => void;
  counts: { pending: number; tenants: number; revoked: number; releases: number };
  adminUser: string;
  theme: ThemeMode;
  onToggleTheme: () => void;
  onSignOut: () => void;
  approvalMode: "MANUAL" | "AUTO";
}

export function Sidebar({ tab, onTab, counts, adminUser, theme, onToggleTheme, onSignOut, approvalMode }: Props) {
  const items: Array<{ id: OpsTab; label: string; icon: LucideIcon; count?: number; urgent?: boolean }> = [
    { id: "queue", label: "Approvals", icon: Inbox, count: counts.pending, urgent: counts.pending > 0 },
    { id: "tenants", label: "Tenants", icon: Building2, count: counts.tenants },
    { id: "releases", label: "Releases", icon: PackageOpen, count: counts.releases },
    { id: "policy", label: "Policy", icon: ShieldCheck }
  ];

  return (
    <aside className="rail" aria-label="Operations navigation">
      <div className="rail-brand">
        <img src="/pinnacle-favicon.svg" alt="" className="rail-mark" width={32} height={32} />
        <div className="rail-brand-text">
          <span className="rail-name">PINNACLE</span>
          <span className="rail-sub">Ops Console</span>
        </div>
      </div>

      <nav className="rail-nav">
        {items.map(({ id, label, icon: Icon, count, urgent }) => (
          <button
            key={id}
            type="button"
            className={`rail-link ${tab === id ? "is-active" : ""}`}
            aria-current={tab === id ? "page" : undefined}
            onClick={() => onTab(id)}
          >
            <Icon size={17} aria-hidden="true" />
            <span className="rail-link-label">{label}</span>
            {count !== undefined && (
              <span className={`rail-count ${urgent ? "is-urgent" : ""}`}>
                {count}
                <span className="sr-only">{id === "queue" ? " pending" : " total"}</span>
              </span>
            )}
          </button>
        ))}
      </nav>

      <div className="rail-mode" aria-label="Approval engine status">
        <span className="rail-mode-label">Approval engine</span>
        <span className={`rail-mode-value ${approvalMode === "AUTO" ? "is-auto" : ""}`}>
          {approvalMode === "AUTO" ? "Automated" : "Manual review"}
        </span>
      </div>

      <div className="rail-foot">
        <div className="rail-user">
          <span className="rail-avatar" aria-hidden="true">
            {adminUser.slice(0, 2).toUpperCase()}
          </span>
          <span className="rail-user-text">
            <span className="rail-user-name">{adminUser}</span>
            <span className="rail-user-role">Super admin</span>
          </span>
        </div>
        <div className="rail-actions">
          <button
            type="button"
            className="rail-icon-btn"
            onClick={onToggleTheme}
            aria-label={theme === "light" ? "Switch to dark mode" : "Switch to light mode"}
            title={theme === "light" ? "Dark mode" : "Light mode"}
          >
            {theme === "light" ? <Moon size={16} aria-hidden="true" /> : <Sun size={16} aria-hidden="true" />}
          </button>
          <button type="button" className="rail-icon-btn" onClick={onSignOut} aria-label="Lock and sign out" title="Lock & sign out">
            <LogOut size={16} aria-hidden="true" />
          </button>
        </div>
      </div>
    </aside>
  );
}
