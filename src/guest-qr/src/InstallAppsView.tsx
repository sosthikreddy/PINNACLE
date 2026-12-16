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

import { STUDIO_STYLES } from "./types";

const ANDROID_APPS = [
  {
    name: "PINNACLE Owner App",
    desc: "Manage outlets, device security, live alerts, and owner controls.",
    pkg: "com.pinnacle.owner",
    file: "app-owner-release-signed.apk"
  },
  {
    name: "PINNACLE Manager App",
    desc: "Floor approvals, staff shift supervision, and void overrides.",
    pkg: "com.pinnacle.manager",
    file: "app-manager-release-signed.apk"
  },
  {
    name: "PINNACLE Captain Ordering App",
    desc: "Tableside order taking, guest cart approvals, and instant KOT fire.",
    pkg: "com.pinnacle.captain",
    file: "app-captain-release-signed.apk"
  },
  {
    name: "PINNACLE Kitchen Display (KDS)",
    desc: "Kitchen ticket bump screen (zero pricing or customer phone PII shown).",
    pkg: "com.pinnacle.kds",
    file: "app-kds-release-signed.apk"
  },
  {
    name: "PINNACLE Staff Attendance App",
    desc: "Rotating QR shift punch-in / punch-out with anti-proxy checks.",
    pkg: "com.pinnacle.attendance",
    file: "app-attendance-release-signed.apk"
  }
];

export function InstallAppsView() {
  const origin = typeof window !== "undefined" ? window.location.origin : "http://localhost:5000";

  return (
    <div>
      <section style={STUDIO_STYLES.card}>
        <h2 style={{ marginTop: 0, color: "#D4AF37" }}>Install Phone &amp; Tablet Apps (No Cables Needed)</h2>
        <p style={{ fontSize: 14, color: "#CBD5E1", lineHeight: 1.55 }}>
          Open <strong>{origin}/install-apps/</strong> in Chrome on any Android phone or kitchen tablet connected to your shop Wi-Fi,
          then tap Download below and allow &ldquo;Install unknown apps&rdquo; once when Android asks.
        </p>

        <div style={{ display: "grid", gap: 12 }}>
          {ANDROID_APPS.map((app) => (
            <div
              key={app.file}
              style={{
                display: "flex",
                justifyContent: "space-between",
                alignItems: "center",
                flexWrap: "wrap",
                gap: 10,
                padding: 14,
                borderRadius: 10,
                background: "#0F172A",
                border: "1px solid #334155"
              }}
            >
              <div>
                <div style={{ fontWeight: 700, fontSize: 15, color: "#F8FAFC" }}>{app.name}</div>
                <div style={{ fontSize: 12, color: "#94A3B8" }}>{app.desc} ({app.pkg})</div>
              </div>
              <a
                href={`/apks/${app.file}`}
                download={app.file}
                style={{ ...STUDIO_STYLES.goldBtn, textDecoration: "none", display: "inline-block" }}
              >
                Download APK
              </a>
            </div>
          ))}
        </div>
      </section>

      <section style={STUDIO_STYLES.card}>
        <h2 style={{ marginTop: 0, color: "#D4AF37" }}>Install PINNACLE on a Different Computer (Step-by-Step)</h2>
        <ol style={{ color: "#E2E8F0", fontSize: 14, lineHeight: 1.75, paddingLeft: 20 }}>
          <li>
            <strong>Copy your portable setup folder:</strong> On your first computer, open <code>C:\Users\DELL\Desktop\THE APP\installers\portable-new-pc\</code>.
            Double-click <code>0-CREATE-BACKUP-ON-OLD-PC.bat</code> if you want to carry over your existing menu and settings, then copy the entire <code>portable-new-pc</code> folder to a USB pendrive or cloud folder.
          </li>
          <li>
            <strong>Paste &amp; Double-Click 1 File on the New Computer:</strong> Paste the folder onto the new Windows 10/11 PC and double-click <code>1-INSTALL-ON-NEW-PC.bat</code>.
            It installs Docker Desktop automatically (or prompts you cleanly), loads all 6 PINNACLE services offline (zero coding needed), configures passwords, opens the firewall for phones, and creates Desktop shortcuts.
          </li>
          <li>
            <strong>No Docker Support on the Other PC?</strong> Double-click <code>4-NO-DOCKER-SIMPLE-MENU-MODE.bat</code> to run Local Menu Studio (Upload, Download, Edit, Remove) &amp; Guest QR Ordering immediately as plain Windows apps with zero Docker installation required.
          </li>
        </ol>
      </section>
    </div>
  );
}
