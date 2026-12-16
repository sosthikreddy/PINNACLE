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

import { useEffect, useState, type ChangeEvent, type FormEvent } from "react";
import {
  formatMoneyMajor,
  type LocalCompactOutboxStats,
  type LocalLicenseStatus,
  type OutletMenuItem
} from "./types";

const PIN_STORAGE_KEY = "pinnacle_owner_menu_pin";

interface Props {
  license: LocalLicenseStatus | null;
  outbox: LocalCompactOutboxStats | null;
  onRefreshLicense: () => Promise<void>;
}

export function PosAndLicenseView({ license, outbox, onRefreshLicense }: Props) {
  const [ownerPin, setOwnerPin] = useState<string>(() => sessionStorage.getItem(PIN_STORAGE_KEY) ?? "");
  const [pinInput, setPinInput] = useState("");
  const [unlocked, setUnlocked] = useState(Boolean(sessionStorage.getItem(PIN_STORAGE_KEY)));
  const [menuItems, setMenuItems] = useState<OutletMenuItem[]>([]);
  const [cart, setCart] = useState<Record<string, number>>({});
  const [tableLabel, setTableLabel] = useState("Table T-01");
  const [kitJsonText, setKitJsonText] = useState("");
  const [cloudUrl, setCloudUrl] = useState(() => window.location.origin);
  const [ownerEmail, setOwnerEmail] = useState("");
  const [ownerPassword, setOwnerPassword] = useState("");
  const [licenseKeyInput, setLicenseKeyInput] = useState("");
  const [statusMsg, setStatusMsg] = useState("");
  const [errorMsg, setErrorMsg] = useState("");

  async function loadPosMenu(activePin = ownerPin) {
    try {
      const resp = await fetch("/api/outlet/menu", { headers: { "X-Owner-Pin": activePin } });
      if (resp.ok) {
        const data = (await resp.json()) as { items: OutletMenuItem[] };
        setMenuItems(data.items);
      }
    } catch {
      // Fallback gracefully
    }
  }

  useEffect(() => {
    if (unlocked && ownerPin) {
      void loadPosMenu(ownerPin);
    }
  }, [unlocked, ownerPin]);

  async function handleUnlock(e: FormEvent) {
    e.preventDefault();
    setErrorMsg("");
    try {
      const resp = await fetch("/api/outlet/menu/auth-check", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ pin: pinInput.trim() })
      });
      if (!resp.ok) throw new Error("Invalid Owner Menu PIN.");
      sessionStorage.setItem(PIN_STORAGE_KEY, pinInput.trim());
      setOwnerPin(pinInput.trim());
      setUnlocked(true);
    } catch {
      setErrorMsg("Incorrect PIN. Check your setup guide.");
    }
  }

  function handleLicenseFile(e: ChangeEvent<HTMLInputElement>) {
    const f = e.target.files?.[0];
    if (!f) return;
    const reader = new FileReader();
    reader.onload = () => setKitJsonText(String(reader.result ?? ""));
    reader.readAsText(f);
  }

  async function handleActivateLicense() {
    setErrorMsg("");
    setStatusMsg("");
    try {
      const parsed = JSON.parse(kitJsonText);
      const payload = {
        tenantId: parsed.tenantId,
        outletId: parsed.outletId,
        brandName: parsed.brandName,
        outletName: parsed.outletCode || parsed.brandName,
        posProfile: parsed.posProfile,
        cloudControlPlaneUrl: parsed.cloudControlPlaneUrl,
        cloudSyncToken: parsed.cloudSyncToken,
        enabledModules: parsed.signedBundleJson
          ? JSON.parse(parsed.signedBundleJson).enabled_modules
          : undefined
      };
      const resp = await fetch("/api/outlet/license/activate", {
        method: "POST",
        headers: { "Content-Type": "application/json", "X-Owner-Pin": ownerPin },
        body: JSON.stringify(payload)
      });
      if (!resp.ok) throw new Error(await resp.text());
      await onRefreshLicense();
      setKitJsonText("");
      setStatusMsg("License activated & synced with PINNACLE Cloud Control Plane!");
    } catch (err) {
      setErrorMsg(err instanceof Error ? err.message : "Failed to install license file.");
    }
  }

  async function handleMasterLoginActivate(e: FormEvent) {
    e.preventDefault();
    setErrorMsg("");
    setStatusMsg("");
    try {
      const resp = await fetch("/api/outlet/license/master-activate", {
        method: "POST",
        headers: { "Content-Type": "application/json", "X-Owner-Pin": ownerPin },
        body: JSON.stringify({
          cloudUrl: cloudUrl.trim(),
          emailOrUsername: ownerEmail.trim(),
          password: ownerPassword,
          licenseKey: licenseKeyInput.trim()
        })
      });
      const json = (await resp.json()) as { activated?: boolean; message?: string; code?: string; license?: LocalLicenseStatus };
      if (!resp.ok || !json.activated) {
        throw new Error(json.message || json.code || "Master App activation denied.");
      }
      setOwnerPassword("");
      await onRefreshLicense();
      setStatusMsg(`Master App LIVE! Active on POS profile ${json.license?.posProfile} and paired with your Android apps.`);
    } catch (err) {
      setErrorMsg(err instanceof Error ? err.message : "Master App login activation failed.");
    }
  }

  async function handleSyncNow() {
    setErrorMsg("");
    setStatusMsg("");
    try {
      const resp = await fetch("/api/outlet/license/sync-now", {
        method: "POST",
        headers: { "X-Owner-Pin": ownerPin }
      });
      const json = (await resp.json()) as { cloudReachable: boolean; license: LocalLicenseStatus };
      await onRefreshLicense();
      if (json.license.licenseStatus === "REVOKED") {
        setErrorMsg(`ACCESS REVOKED: ${json.license.revocationReason || "Suspended by PINNACLE Admin"}`);
      } else {
        setStatusMsg(json.cloudReachable ? "License verified ACTIVE & local outbox synced to Cloud DB!" : "Cloud unreachable right now; running in compact local mode.");
      }
    } catch (err) {
      setErrorMsg(err instanceof Error ? err.message : "Sync failed.");
    }
  }

  async function handleRingUpOrder() {
    setErrorMsg("");
    setStatusMsg("");
    const lines = Object.entries(cart)
      .filter(([, qty]) => qty > 0)
      .map(([itemId, quantity]) => ({ itemId, quantity, specialNotes: null }));

    if (lines.length === 0 && menuItems.length > 0) {
      lines.push({ itemId: menuItems[0].itemId, quantity: 1, specialNotes: null });
    }

    try {
      const resp = await fetch("/api/outlet/pos/orders", {
        method: "POST",
        headers: { "Content-Type": "application/json", "X-Owner-Pin": ownerPin },
        body: JSON.stringify({
          tableOrTokenLabel: isQuickCounter ? "Counter-Token" : tableLabel,
          channel: isQuickCounter ? "COUNTER_QSR" : "DINE_IN",
          lines
        })
      });
      const data = await resp.json();
      if (!resp.ok) {
        await onRefreshLicense();
        throw new Error(data.message || data.code || "Order blocked");
      }
      setCart({});
      await onRefreshLicense();
      setStatusMsg(`Settled ${data.order.localOrderRef} in local compact DB -> Cloud Sync: ${data.syncedToCloud ? "SYNCED" : "QUEUED IN OUTBOX"}`);
    } catch (err) {
      setErrorMsg(err instanceof Error ? err.message : "POS Billing failed.");
    }
  }

  const isRevoked = license?.licenseStatus === "REVOKED";
  const posEnabled = !license || license.enabledModules.includes("pos_core");
  const isQuickCounter = license?.posProfile === "QUICK_SERVICE_COUNTER" || license?.posProfile === "CAFE_BAKERY_SCALE";

  if (!unlocked) {
    return (
      <section className="pnc-card pnc-animate-in" style={{ maxWidth: 440, margin: "28px auto" }}>
        <h2 style={{ marginTop: 0 }}>Unlock Local POS &amp; Sync Console</h2>
        {errorMsg && <div className="pnc-toast pnc-toast-danger">{errorMsg}</div>}
        <form onSubmit={handleUnlock} style={{ display: "grid", gap: 10 }}>
          <input className="pnc-input" type="password" placeholder="Owner Menu PIN" value={pinInput} onChange={(e) => setPinInput(e.target.value)} required />
          <button type="submit" className="pnc-btn pnc-btn-accent">Unlock Register</button>
        </form>
      </section>
    );
  }

  return (
    <div className="pnc-animate-in">
      {statusMsg && <div className="pnc-toast">{statusMsg}</div>}
      {errorMsg && <div className="pnc-toast pnc-toast-danger">{errorMsg}</div>}

      {/* Compact Outbox & License Control Strip */}
      <div className="pnc-kpi-grid">
        <div className="pnc-kpi">
          <div className="pnc-kpi-label">Local License State</div>
          <div className="pnc-kpi-value" style={{ fontSize: 19, color: isRevoked ? "var(--pnc-danger)" : "var(--pnc-emerald)" }}>
            {license?.licenseStatus ?? "ACTIVE"}
          </div>
          <div style={{ fontSize: 11.5, color: "var(--pnc-text-muted)", marginTop: 4 }}>{license?.posProfile}</div>
        </div>
        <div className="pnc-kpi">
          <div className="pnc-kpi-label">Local Compact Outbox</div>
          <div className="pnc-kpi-value" style={{ fontSize: 20 }}>
            {outbox?.localRetainedRowCount ?? 0} / {outbox?.compactCap ?? 25} rows
          </div>
          <div style={{ fontSize: 11.5, color: "var(--pnc-text-muted)", marginTop: 4 }}>
            Pending upload: {outbox?.pendingUnsyncedCount ?? 0} (auto-pruned after Cloud ACK)
          </div>
        </div>
        <div className="pnc-kpi">
          <div className="pnc-kpi-label">Today Local Sales</div>
          <div className="pnc-kpi-value" style={{ fontSize: 20 }}>
            INR {formatMoneyMajor(outbox?.todayGrossSalesMinor ?? 0)}
          </div>
          <div style={{ fontSize: 11.5, color: "var(--pnc-text-muted)", marginTop: 4 }}>
            Orders billed: {outbox?.todayOrdersCount ?? 0}
          </div>
        </div>
      </div>

      {/* Sync Now & Activation Kit Installer */}
      <section className="pnc-card">
        <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", flexWrap: "wrap", gap: 10 }}>
          <div>
            <h2 style={{ margin: 0, fontSize: 17 }}>License Lease &amp; Cloud Sync Control</h2>
            <p style={{ margin: "4px 0 0 0", fontSize: 12.5, color: "var(--pnc-text-muted)" }}>
              Approved features: {license?.enabledModules.join(", ")}
            </p>
          </div>
          <button type="button" className="pnc-btn pnc-btn-accent" onClick={() => void handleSyncNow()}>
            Sync License &amp; Flush Outbox Now
          </button>
        </div>

        <details open={!license?.isActivated} style={{ marginTop: 14 }}>
          <summary style={{ cursor: "pointer", fontSize: 13.5, fontWeight: 700, color: "var(--pnc-accent)" }}>
            Stage 7 Go-Live: Sign In with Owner Account &amp; License Key
          </summary>
          <form onSubmit={handleMasterLoginActivate} style={{ marginTop: 10, display: "grid", gap: 8 }}>
            <div style={{ display: "grid", gridTemplateColumns: "repeat(auto-fit, minmax(190px, 1fr))", gap: 8 }}>
              <input className="pnc-input" placeholder="Owner Email / Username" value={ownerEmail} onChange={(e) => setOwnerEmail(e.target.value)} required />
              <input className="pnc-input" type="password" placeholder="Owner Account Password" value={ownerPassword} onChange={(e) => setOwnerPassword(e.target.value)} required />
              <input className="pnc-input" placeholder="PINNACLE-XXXX-XXXX-XXXX-XXXX" value={licenseKeyInput} onChange={(e) => setLicenseKeyInput(e.target.value)} required />
            </div>
            <div style={{ display: "flex", gap: 8, alignItems: "center", flexWrap: "wrap" }}>
              <input className="pnc-input" style={{ flex: 1, minWidth: 220 }} placeholder="Cloud Portal URL (e.g. https://app.yourpos.com)" value={cloudUrl} onChange={(e) => setCloudUrl(e.target.value)} />
              <button type="submit" className="pnc-btn pnc-btn-accent">Activate &amp; Go Live</button>
            </div>
          </form>
        </details>

        <details style={{ marginTop: 10 }}>
          <summary style={{ cursor: "pointer", fontSize: 12.5, fontWeight: 600, color: "var(--pnc-text-muted)" }}>
            Offline Fallback: Import Downloaded pinnacle-license.json
          </summary>
          <div style={{ marginTop: 10, display: "grid", gap: 8 }}>
            <input type="file" accept=".json" onChange={handleLicenseFile} />
            <textarea
              className="pnc-textarea"
              rows={4}
              placeholder="Or paste pinnacle-license.json contents here..."
              value={kitJsonText}
              onChange={(e) => setKitJsonText(e.target.value)}
            />
            <button type="button" className="pnc-btn pnc-btn-accent" onClick={() => void handleActivateLicense()} disabled={!kitJsonText.trim()}>
              Install Signed License Key
            </button>
          </div>
        </details>
      </section>

      {/* Live POS Billing Grid (Enforces Admin Revocation & Feature Lockout!) */}
      <section className="pnc-card">
        <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", flexWrap: "wrap", gap: 10, marginBottom: 14 }}>
          <div>
            <h2 style={{ margin: 0, fontSize: 18 }}>
              {isQuickCounter ? "Express Counter QSR Register" : "Dine-In Table POS Register"}
            </h2>
            <span className="pnc-badge pnc-badge-accent" style={{ marginTop: 6 }}>
              Profile Active: {license?.posProfile ?? "FULL_DINE_IN_TABLE"}
            </span>
          </div>
          {!isQuickCounter && (
            <select className="pnc-select" style={{ maxWidth: 160 }} value={tableLabel} onChange={(e) => setTableLabel(e.target.value)}>
              {["Table T-01", "Table T-02", "Table T-03", "Table T-04", "PATIO-01"].map((t) => (
                <option key={t} value={t}>{t}</option>
              ))}
            </select>
          )}
        </div>

        {isRevoked ? (
          <div className="pnc-toast pnc-toast-danger">
            POS Register Locked: {license?.revocationReason || "Admin revoked access. Restore access from SaaS Admin Console and click Sync Now."}
          </div>
        ) : !posEnabled ? (
          <div className="pnc-toast pnc-toast-danger">
            POS Core Billing (<code>pos_core</code>) is not enabled on this restaurant&apos;s license plan.
          </div>
        ) : (
          <>
            <div style={{ display: "grid", gridTemplateColumns: "repeat(auto-fill, minmax(210px, 1fr))", gap: 10, marginBottom: 14 }}>
              {menuItems.map((item) => {
                const qty = cart[item.itemId] ?? 0;
                return (
                  <div
                    key={item.itemId}
                    style={{
                      padding: 13,
                      borderRadius: 12,
                      background: "var(--pnc-surface-muted)",
                      border: `1px solid ${qty > 0 ? "var(--pnc-border-strong)" : "var(--pnc-border)"}`
                    }}
                  >
                    <div style={{ fontWeight: 700, fontSize: 14 }}>{item.name}</div>
                    <div style={{ fontSize: 12, color: "var(--pnc-text-muted)", margin: "4px 0" }}>
                      {item.category} &bull; INR {formatMoneyMajor(item.unitPriceMinor)}
                    </div>
                    <div style={{ display: "flex", gap: 8, alignItems: "center", marginTop: 8 }}>
                      <button type="button" className="pnc-btn" onClick={() => setCart({ ...cart, [item.itemId]: Math.max(0, qty - 1) })}>-</button>
                      <strong>{qty}</strong>
                      <button type="button" className="pnc-btn pnc-btn-accent" disabled={!item.is86Available} onClick={() => setCart({ ...cart, [item.itemId]: qty + 1 })}>+</button>
                    </div>
                  </div>
                );
              })}
            </div>
            <button type="button" className="pnc-btn pnc-btn-accent" onClick={() => void handleRingUpOrder()}>
              Settle Order &amp; Sync to Owner Cloud
            </button>
          </>
        )}
      </section>

      {/* Local Hot Outbox Inspection */}
      {outbox && outbox.recentLocalOrders.length > 0 && (
        <section className="pnc-card">
          <h3 style={{ marginTop: 0 }}>Compact Local Outbox History (Auto-Pruned Beyond {outbox.compactCap} Synced Rows)</h3>
          <table className="pnc-table">
            <thead>
              <tr><th>Order Ref</th><th>Channel</th><th>Total</th><th>Cloud Status</th></tr>
            </thead>
            <tbody>
              {outbox.recentLocalOrders.map((r) => (
                <tr key={r.localOrderRef}>
                  <td style={{ fontFamily: "monospace" }}>{r.localOrderRef}</td>
                  <td>{r.channel}</td>
                  <td>INR {formatMoneyMajor(r.orderTotalMinor)}</td>
                  <td>
                    <span className={`pnc-badge ${r.syncedToCloud ? "pnc-badge-active" : "pnc-badge-accent"}`}>
                      {r.syncedToCloud ? "Synced to Cloud" : "Pending Outbox"}
                    </span>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </section>
      )}
    </div>
  );
}
