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

const ANDROID_PACKAGES = [
  { name: "PINNACLE Captain POS App", desc: "Tableside order taking & instant KOT fire.", file: "app-captain-release-signed.apk", pkg: "com.pinnacle.captain" },
  { name: "PINNACLE Kitchen Display (KDS)", desc: "Touch kitchen bump screen (Zero PII).", file: "app-kds-release-signed.apk", pkg: "com.pinnacle.kds" },
  { name: "PINNACLE Owner App", desc: "Bulk Menu control, device trust & store alerts.", file: "app-owner-release-signed.apk", pkg: "com.pinnacle.owner" },
  { name: "PINNACLE Manager App", desc: "Floor overrides, voids & shift approvals.", file: "app-manager-release-signed.apk", pkg: "com.pinnacle.manager" },
  { name: "PINNACLE Attendance App", desc: "Rotating QR shift punch for restaurant staff.", file: "app-attendance-release-signed.apk", pkg: "com.pinnacle.attendance" }
];

export function ClientDownloadsView() {
  return (
    <div className="pnc-animate-in">
      <section className="pnc-card pnc-card-interactive">
        <span className="pnc-badge pnc-badge-accent">STEP 1 &bull; WINDOWS RESTAURANT SERVER &amp; POS COMPUTER INSTALLER</span>
        <h2 style={{ marginTop: 12, marginBottom: 8 }}>Download &amp; Install on Restaurant Computer</h2>
        <p style={{ color: "var(--pnc-text-secondary)", fontSize: 14, lineHeight: 1.6, marginTop: 0 }}>
          Everything the restaurant needs runs locally on their Windows PC (without installing Docker, SQL, or developer tools).
          The local software keeps billing &amp; menus running inside a tiny local outbox and syncs live to the PINNACLE Cloud while obeying Admin feature &amp; revocation locks.
        </p>

        <div style={{ display: "flex", gap: 12, flexWrap: "wrap", alignItems: "center", marginTop: 14 }}>
          <a href="/downloads/PINNACLE-Restaurant-Client-Setup.zip" download className="pnc-btn pnc-btn-accent">
            Download PINNACLE-Restaurant-Client-Setup.zip
          </a>
          <a href="/menu-studio/" className="pnc-btn">
            Open Live Local POS &amp; Menu Studio Demo
          </a>
        </div>

        <ol style={{ marginTop: 16, color: "var(--pnc-text-secondary)", fontSize: 13.5, lineHeight: 1.75, paddingLeft: 20 }}>
          <li>Extract <code>PINNACLE-Restaurant-Client-Setup.zip</code> onto the restaurant&apos;s Windows computer.</li>
          <li>Drop your store&apos;s <code>pinnacle-license.json</code> file (downloaded from Admin / Owner Portal) into the extracted folder — or import it inside the app.</li>
          <li>Double-click <code>1-INSTALL-RESTAURANT-CLIENT.bat</code> to install Desktop shortcuts, open Wi-Fi ports for tablets, and launch POS + Menu Studio automatically.</li>
        </ol>
      </section>

      <section className="pnc-card">
        <span className="pnc-badge pnc-badge-active">STEP 2 &bull; ANDROID APPS FOR STAFF TABLETS &amp; PHONES</span>
        <h2 style={{ marginTop: 12, marginBottom: 8 }}>Download Signed Android APKs (Zero Cables Required)</h2>
        <p style={{ color: "var(--pnc-text-muted)", fontSize: 13.5, marginTop: 0 }}>
          Open this page on any Android tablet/phone connected to the store Wi-Fi and tap Download to install directly.
        </p>

        <div style={{ display: "grid", gap: 12, marginTop: 14 }}>
          {ANDROID_PACKAGES.map((app) => (
            <div
              key={app.file}
              style={{
                display: "flex",
                justifyContent: "space-between",
                alignItems: "center",
                flexWrap: "wrap",
                gap: 12,
                padding: "14px 16px",
                borderRadius: 14,
                background: "var(--pnc-surface-muted)",
                border: "1px solid var(--pnc-border)"
              }}
            >
              <div>
                <div style={{ fontWeight: 700, fontSize: 15 }}>{app.name}</div>
                <div style={{ fontSize: 12.5, color: "var(--pnc-text-muted)" }}>{app.desc} &bull; <code>{app.pkg}</code></div>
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
