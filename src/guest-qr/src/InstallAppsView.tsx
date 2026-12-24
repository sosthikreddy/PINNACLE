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

interface InstallAppsProps {
  cloudPortalUrl?: string | null;
}

export function InstallAppsView({ cloudPortalUrl }: InstallAppsProps) {
  const cleanCloudBase = (cloudPortalUrl || "").trim().replace(/\/+$/, "");
  const isLocalStandalone = typeof window !== "undefined" && (window.location.port === "5080" || window.location.port === "5443");
  const downloadsHref = cleanCloudBase
    ? `${cleanCloudBase}/portal/downloads`
    : (isLocalStandalone ? "http://localhost:5000/portal/downloads" : "/portal/downloads");

  return (
    <div className="pnc-animate-in">
      <section className="pnc-card">
        <span className="pnc-badge pnc-badge-accent">LICENSED SOFTWARE DOWNLOADS (SIGNED)</span>
        <h2 style={{ marginTop: 12, marginBottom: 6 }}>Install Windows POS &amp; Android Companion Apps</h2>
        <p style={{ fontSize: 13.5, color: "var(--pnc-text-secondary)", lineHeight: 1.6, marginTop: 0 }}>
          For cryptographic security, <code>PINNACLE-Desktop-Setup.exe</code> and signed Android APKs are issued exclusively through temporary
          SHA-256 verified links inside your <strong>Restaurant Owner Portal</strong> once your subscription or trial is approved.
        </p>
        <div style={{ display: "flex", gap: 10, flexWrap: "wrap", alignItems: "center" }}>
          <a href={downloadsHref} target="_blank" rel="noopener noreferrer" className="pnc-btn pnc-btn-primary">
            Open Owner Portal &rarr; Downloads (/portal/downloads)
          </a>
          <span className="pnc-badge pnc-badge-emerald">
            LAN Guest QR Active: {typeof window !== "undefined" ? `${window.location.origin}/guest/` : "/guest/"}
          </span>
        </div>
      </section>

      <section className="pnc-card" style={{ marginTop: 16 }}>
        <span className="pnc-badge pnc-badge-emerald">PAIRED ANDROID COMPANION APPS</span>
        <h2 style={{ marginTop: 12, marginBottom: 6 }}>Supported Outlet Android Applications</h2>
        <p style={{ fontSize: 13.5, color: "var(--pnc-text-muted)", lineHeight: 1.55, marginTop: 0 }}>
          Connect mobile devices to the restaurant Wi-Fi and download APKs from your Owner Portal <strong>Software &amp; Downloads</strong> section.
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
                background: "var(--pnc-surface-low)",
                border: "1px solid var(--pnc-border)"
              }}
            >
              <div>
                <div style={{ fontWeight: 700, fontSize: 15 }}>{app.name}</div>
                <div style={{ fontSize: 12.5, color: "var(--pnc-text-muted)" }}>
                  {app.desc} (<code>{app.pkg}</code>)
                </div>
              </div>
              <span className="pnc-badge pnc-badge-gold" style={{ fontSize: 11.5 }}>
                {app.file}
              </span>
            </div>
          ))}
        </div>
      </section>
    </div>
  );
}
