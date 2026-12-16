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

const ANDROID_APPS = [
  { name: "PINNACLE Owner App", desc: "Manage outlets, device security, live alerts & owner controls.", pkg: "com.pinnacle.owner", file: "app-owner-release-signed.apk" },
  { name: "PINNACLE Manager App", desc: "Floor approvals, staff shift supervision & void overrides.", pkg: "com.pinnacle.manager", file: "app-manager-release-signed.apk" },
  { name: "PINNACLE Captain Ordering App", desc: "Tableside order taking, guest cart approvals & KOT fire.", pkg: "com.pinnacle.captain", file: "app-captain-release-signed.apk" },
  { name: "PINNACLE Kitchen Display (KDS)", desc: "Kitchen ticket bump screen (zero pricing or phone PII).", pkg: "com.pinnacle.kds", file: "app-kds-release-signed.apk" },
  { name: "PINNACLE Staff Attendance App", desc: "Rotating QR shift punch-in / punch-out.", pkg: "com.pinnacle.attendance", file: "app-attendance-release-signed.apk" }
];

export function InstallAppsView() {
  const origin = typeof window !== "undefined" ? window.location.origin : "http://localhost:5000";

  return (
    <div className="pnc-animate-in">
      <section className="pnc-card pnc-card-interactive">
        <span className="pnc-badge pnc-badge-accent">INSTALL ON RESTAURANT COMPUTER (WINDOWS)</span>
        <h2 style={{ marginTop: 12, marginBottom: 6 }}>Download Complete Windows Setup Bundle</h2>
        <p style={{ fontSize: 13.5, color: "var(--pnc-text-secondary)", lineHeight: 1.6, marginTop: 0 }}>
          Downloads everything needed on a fresh restaurant computer (local hub, POS, Menu Studio &amp; sync engine — no Docker or developer software required).
        </p>
        <a href="/downloads/PINNACLE-Restaurant-Client-Setup.zip" download className="pnc-btn pnc-btn-accent">
          Download PINNACLE-Restaurant-Client-Setup.zip
        </a>
      </section>

      <section className="pnc-card">
        <span className="pnc-badge pnc-badge-active">INSTALL ON PHONES &amp; TABLETS (NO CABLES)</span>
        <h2 style={{ marginTop: 12, marginBottom: 6 }}>Android Apps Over-The-Air Download</h2>
        <p style={{ fontSize: 13.5, color: "var(--pnc-text-muted)", lineHeight: 1.55, marginTop: 0 }}>
          Open <strong>{origin}/install-apps/</strong> in Chrome on any Android phone or kitchen tablet connected to your Wi-Fi, then tap Download below.
        </p>

        <div style={{ display: "grid", gap: 12, marginTop: 14 }}>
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
                borderRadius: 12,
                background: "var(--pnc-surface-muted)",
                border: "1px solid var(--pnc-border)"
              }}
            >
              <div>
                <div style={{ fontWeight: 700, fontSize: 15 }}>{app.name}</div>
                <div style={{ fontSize: 12, color: "var(--pnc-text-muted)" }}>{app.desc} (<code>{app.pkg}</code>)</div>
              </div>
              <a href={`/apks/${app.file}`} download={app.file} className="pnc-btn pnc-btn-accent">
                Download APK
              </a>
            </div>
          ))}
        </div>
      </section>
    </div>
  );
}
