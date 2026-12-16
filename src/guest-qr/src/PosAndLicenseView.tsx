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
import { PosBackOfficePanel } from "./PosBackOfficePanel";
import { PosDayEndKhataPanel } from "./PosDayEndKhataPanel";
import { PosFloorWaitlistSandboxPanel } from "./PosFloorWaitlistSandboxPanel";
import { PosPrintersPanel } from "./PosPrintersPanel";
import { PosStockCountPanel } from "./PosStockCountPanel";
import {
  buildPosAuthHeaders,
  formatMoneyMajor,
  type KotTicketSummary,
  type LocalCompactOutboxStats,
  type LocalLicenseStatus,
  type OperatorSwitchSession,
  type OutletMenuItem,
  type TerminalIntentCreatedResult
} from "./types";

const PIN_STORAGE_KEY = "pinnacle_owner_menu_pin";
type PosSubTab = "register" | "printers" | "dayend" | "stock" | "backoffice" | "operations" | "license";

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
  const [subTab, setSubTab] = useState<PosSubTab>("register");

  // Phase 1 Operator Switching, Daily KOT & Dynamic UPI/EDC state
  const [operatorSession, setOperatorSession] = useState<OperatorSwitchSession | null>(null);
  const [switchPin, setSwitchPin] = useState("");
  const [switchNfc, setSwitchNfc] = useState("");
  const [showEnrollOperator, setShowEnrollOperator] = useState(false);
  const [newOpName, setNewOpName] = useState("");
  const [newOpRole, setNewOpRole] = useState("Cashier");
  const [newOpPin, setNewOpPin] = useState("");
  const [newOpNfc, setNewOpNfc] = useState("");
  const [todayKotCount, setTodayKotCount] = useState(0);
  const [kotResetHour, setKotResetHour] = useState(4);
  const [kotTickets, setKotTickets] = useState<KotTicketSummary[]>([]);
  const [discountBps, setDiscountBps] = useState(0);
  const [paymentProvider, setPaymentProvider] = useState("MANUAL_DYNAMIC_UPI");
  const [activeIntent, setActiveIntent] = useState<TerminalIntentCreatedResult | null>(null);
  const [utrInput, setUtrInput] = useState("");
  const [utrReason, setUtrReason] = useState("");
  const [terminalBlockInfo, setTerminalBlockInfo] = useState<string>("");
  const [b2bGstin, setB2bGstin] = useState("");
  const [b2bLegalName, setB2bLegalName] = useState("");

  async function loadPosMenu(activePin = ownerPin) {
    try {
      const resp = await fetch("/api/outlet/menu", { headers: { "X-Owner-Pin": activePin } });
      if (resp.ok) {
        const data = (await resp.json()) as { items: OutletMenuItem[] };
        setMenuItems(data.items);
      }
      const stResp = await fetch("/api/local-pos/status");
      if (stResp.ok) {
        const sj = await stResp.json();
        if (typeof sj.todayKotCount === "number") setTodayKotCount(sj.todayKotCount);
        if (typeof sj.kotResetHourLocal === "number") setKotResetHour(sj.kotResetHourLocal);
      }
      const kResp = await fetch("/api/local-pos/kot/tickets", {
        headers: buildPosAuthHeaders(activePin, operatorSession?.operatorToken)
      });
      if (kResp.ok) {
        setKotTickets(await kResp.json());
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
        headers: buildPosAuthHeaders(ownerPin, operatorSession?.operatorToken),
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

      // If local PostgreSQL store is active, also fire daily-reset KOT + GST invoice & initiate Dynamic UPI / EDC intent!
      const selectedItems = lines
        .map((l) => ({ line: l, item: menuItems.find((m) => m.itemId === l.itemId) }))
        .filter((x) => Boolean(x.item));

      if (selectedItems.length > 0) {
        const kotResp = await fetch("/api/local-pos/orders/create-kot-and-invoice", {
          method: "POST",
          headers: buildPosAuthHeaders(ownerPin, operatorSession?.operatorToken),
          body: JSON.stringify({
            tableLabel: isQuickCounter ? "Counter-Token" : tableLabel,
            channel: isQuickCounter ? "QSR" : "DINE_IN",
            discountBps,
            b2bGstin: b2bGstin.trim() || null,
            b2bLegalName: b2bLegalName.trim() || null,
            lines: selectedItems.map(({ line, item }) => ({
              itemName: item!.name,
              unitPriceMinor: item!.unitPriceMinor,
              quantity: line.quantity,
              kitchenStation: item!.kitchenStation || "Main Kitchen",
              taxRateBps: item!.taxRateBps || 500,
              hsnSacCode: item!.hsnSacCode || "996331"
            }))
          })
        });
        if (kotResp.ok) {
          const kj = await kotResp.json();
          const labels = (kj.kot?.tickets ?? []).map((t: { kotDisplayNumber: string }) => t.kotDisplayNumber).join(", ");
          if (paymentProvider !== "CASH" && kj.invoice?.invoiceId) {
            const pResp = await fetch("/api/local-pos/payments/terminal-intent", {
              method: "POST",
              headers: buildPosAuthHeaders(ownerPin, operatorSession?.operatorToken),
              body: JSON.stringify({
                invoiceId: kj.invoice.invoiceId,
                shiftId: kj.shiftId,
                providerId: paymentProvider,
                amountMinor: kj.invoice.grandTotalMinor,
                currencyCode: "INR",
                awaitWebhook: true
              })
            });
            if (pResp.ok) {
              setActiveIntent(await pResp.json());
            }
          }
          setStatusMsg(
            `Fired ${labels || "KOT"} • Issued Invoice ${kj.invoice?.invoiceNumber ?? data.order.localOrderRef} • Cloud: ${data.syncedToCloud ? "SYNCED" : "OUTBOX"}`
          );
        } else {
          const kErr = await kotResp.json().catch(() => ({}));
          if (kotResp.status === 403 && kErr.code) {
            throw new Error(`${kErr.code}: ${kErr.message || "Action blocked by Role Cap."}`);
          }
          setStatusMsg(`Settled ${data.order.localOrderRef} in local compact DB -> Cloud Sync: ${data.syncedToCloud ? "SYNCED" : "QUEUED"}`);
        }
      }

      setCart({});
      await loadPosMenu(ownerPin);
      await onRefreshLicense();
    } catch (err) {
      setErrorMsg(err instanceof Error ? err.message : "POS Billing failed.");
    }
  }

  async function handleOperatorSwitch(mode: "PIN" | "NFC") {
    setErrorMsg("");
    setStatusMsg("");
    try {
      const resp = await fetch("/api/local-pos/auth/switch-operator", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({
          pin: mode === "PIN" ? switchPin : null,
          nfcBadgeUid: mode === "NFC" ? switchNfc : null
        })
      });
      const json = await resp.json();
      if (!resp.ok) throw new Error(json.message || json.code || "Switch denied.");
      setOperatorSession(json);
      setSwitchPin("");
      setSwitchNfc("");
      setStatusMsg(
        `Operator switched via ${json.switchMethod}: ${json.fullName} (${json.role}) • Discount Cap: ${(json.maxDiscountBps / 100).toFixed(1)}%`
      );
    } catch (ex) {
      setErrorMsg(ex instanceof Error ? ex.message : String(ex));
    }
  }

  async function handleEnrollOperator(e: FormEvent) {
    e.preventDefault();
    setErrorMsg("");
    try {
      const resp = await fetch("/api/local-pos/staff/operators", {
        method: "POST",
        headers: buildPosAuthHeaders(ownerPin, operatorSession?.operatorToken),
        body: JSON.stringify({
          userId: null,
          fullName: newOpName,
          role: newOpRole,
          pin: newOpPin,
          nfcBadgeUid: newOpNfc || null
        })
      });
      const json = await resp.json();
      if (!resp.ok) throw new Error(json.message || "Enrollment failed.");
      setStatusMsg(`Enrolled ${json.fullName} (${json.role}) with PIN quick-switch & role caps.`);
      setShowEnrollOperator(false);
      setNewOpName("");
      setNewOpPin("");
      setNewOpNfc("");
    } catch (ex) {
      setErrorMsg(ex instanceof Error ? ex.message : String(ex));
    }
  }

  async function handleSimulateWebhookCapture() {
    if (!activeIntent) return;
    setErrorMsg("");
    try {
      const resp = await fetch("/api/local-pos/payments/simulate-webhook", {
        method: "POST",
        headers: buildPosAuthHeaders(ownerPin, operatorSession?.operatorToken),
        body: JSON.stringify({
          outletId: license?.outletId,
          terminalTxnId: activeIntent.terminalTxnId,
          providerId: activeIntent.providerId,
          maskedLast4: activeIntent.providerId === "MANUAL_DYNAMIC_UPI" ? null : "4821"
        })
      });
      const json = await resp.json();
      if (!resp.ok) throw new Error(json.message || "Webhook settle failed.");
      setActiveIntent({ ...activeIntent, status: json.status, gatewayReference: json.gatewayReference });
      setStatusMsg(`Webhook Auto-Settled (${json.gatewayReference}) • Invoice Settled: ${json.autoSettledInvoice ? "YES" : "PARTIAL"}`);
    } catch (ex) {
      setErrorMsg(ex instanceof Error ? ex.message : String(ex));
    }
  }

  async function handleOfflineUtrSubmit(e: FormEvent) {
    e.preventDefault();
    if (!activeIntent) return;
    setErrorMsg("");
    try {
      const resp = await fetch("/api/local-pos/payments/offline-utr", {
        method: "POST",
        headers: buildPosAuthHeaders(ownerPin, operatorSession?.operatorToken),
        body: JSON.stringify({
          terminalTxnId: activeIntent.terminalTxnId,
          shiftId: null,
          utrReference: utrInput,
          reason: utrReason
        })
      });
      const json = await resp.json();
      if (!resp.ok) throw new Error(json.message || json.code || "Offline UTR rejected.");
      setActiveIntent({ ...activeIntent, status: "CAPTURED_OFFLINE_UTR", gatewayReference: json.utrReference });
      setStatusMsg(`Audited Offline UTR ${json.utrReference} recorded & invoice auto-settled.`);
      setUtrInput("");
      setUtrReason("");
    } catch (ex) {
      setErrorMsg(ex instanceof Error ? ex.message : String(ex));
    }
  }

  async function handleSaveKotResetHour(hr: number) {
    setKotResetHour(hr);
    await fetch("/api/local-pos/kot/policy", {
      method: "PUT",
      headers: buildPosAuthHeaders(ownerPin, operatorSession?.operatorToken),
      body: JSON.stringify({ kotResetHourLocal: hr, outletTimezone: "Asia/Kolkata" })
    });
  }

  async function handleLeaseOfflineBlock() {
    setErrorMsg("");
    const resp = await fetch("/api/local-pos/terminal-blocks/lease", {
      method: "POST",
      headers: buildPosAuthHeaders(ownerPin, operatorSession?.operatorToken),
      body: JSON.stringify({ terminalCode: "T02", blockSize: 50 })
    });
    const json = await resp.json();
    if (!resp.ok) {
      setErrorMsg(json.message || json.code || "Block lease unavailable.");
      return;
    }
    setTerminalBlockInfo(`${json.seriesPrefix}-${String(json.rangeStart).padStart(6, "0")}..${String(json.rangeEnd).padStart(6, "0")} (Next #${json.nextSequenceNo})`);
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

      {/* Fast Operator Switch & Phase 1 Navigation Strip */}
      <section className="pnc-card" style={{ marginBottom: 14, padding: 14 }}>
        <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", flexWrap: "wrap", gap: 10 }}>
          <div style={{ display: "flex", alignItems: "center", gap: 10, flexWrap: "wrap" }}>
            <span className="pnc-badge pnc-badge-active">
              Active Staff: {operatorSession ? `${operatorSession.fullName} (${operatorSession.role})` : "Owner PIN Session"}
            </span>
            <span style={{ fontSize: 12, color: "var(--pnc-text-muted)" }}>
              Discount Cap: {operatorSession ? `${(operatorSession.maxDiscountBps / 100).toFixed(1)}%` : "100%"} &bull; Today KOTs: {todayKotCount} (Reset {String(kotResetHour).padStart(2, "0")}:00)
            </span>
          </div>
          <div style={{ display: "flex", gap: 6, flexWrap: "wrap", alignItems: "center" }}>
            <input className="pnc-input" style={{ maxWidth: 115 }} type="password" placeholder="4-digit PIN" value={switchPin} onChange={(e) => setSwitchPin(e.target.value)} />
            <button type="button" className="pnc-btn pnc-btn-accent" onClick={() => void handleOperatorSwitch("PIN")} disabled={switchPin.length < 4}>Switch PIN</button>
            <input className="pnc-input" style={{ maxWidth: 120 }} placeholder="NFC Badge UID" value={switchNfc} onChange={(e) => setSwitchNfc(e.target.value)} />
            <button type="button" className="pnc-btn" onClick={() => void handleOperatorSwitch("NFC")} disabled={!switchNfc.trim()}>Tap NFC</button>
            <button type="button" className="pnc-btn" onClick={() => setShowEnrollOperator(!showEnrollOperator)}>+ Staff</button>
          </div>
        </div>

        {showEnrollOperator && (
          <form onSubmit={handleEnrollOperator} style={{ marginTop: 12, display: "grid", gridTemplateColumns: "repeat(auto-fit, minmax(150px, 1fr))", gap: 8 }}>
            <input className="pnc-input" placeholder="Staff Full Name" value={newOpName} onChange={(e) => setNewOpName(e.target.value)} required />
            <select className="pnc-select" value={newOpRole} onChange={(e) => setNewOpRole(e.target.value)}>
              <option value="Cashier">Cashier (5% disc cap)</option>
              <option value="Captain">Captain (Pre-KOT only)</option>
              <option value="Manager">Manager (25% disc cap)</option>
              <option value="Owner">Owner (Full)</option>
            </select>
            <input className="pnc-input" placeholder="PIN (4-6 digits)" value={newOpPin} onChange={(e) => setNewOpPin(e.target.value)} required />
            <input className="pnc-input" placeholder="Optional NFC UID" value={newOpNfc} onChange={(e) => setNewOpNfc(e.target.value)} />
            <button type="submit" className="pnc-btn pnc-btn-accent">Save Staff</button>
          </form>
        )}

        <div className="pnc-pill-nav" style={{ marginTop: 12 }}>
          <button type="button" className={`pnc-pill ${subTab === "register" ? "pnc-pill-active" : ""}`} onClick={() => setSubTab("register")}>Register &amp; Payments</button>
          <button type="button" className={`pnc-pill ${subTab === "printers" ? "pnc-pill-active" : ""}`} onClick={() => setSubTab("printers")}>Printers &amp; KOT Stations</button>
          <button type="button" className={`pnc-pill ${subTab === "dayend" ? "pnc-pill-active" : ""}`} onClick={() => setSubTab("dayend")}>Day-End, Petty Cash &amp; Khata</button>
          <button type="button" className={`pnc-pill ${subTab === "stock" ? "pnc-pill-active" : ""}`} onClick={() => setSubTab("stock")}>Physical Stock &amp; AvT</button>
          <button type="button" className={`pnc-pill ${subTab === "backoffice" ? "pnc-pill-active" : ""}`} onClick={() => setSubTab("backoffice")}>BOH, GST &amp; Pricing</button>
          <button type="button" className={`pnc-pill ${subTab === "operations" ? "pnc-pill-active" : ""}`} onClick={() => setSubTab("operations")}>Floor, Attendance &amp; Growth</button>
          <button type="button" className={`pnc-pill ${subTab === "license" ? "pnc-pill-active" : ""}`} onClick={() => setSubTab("license")}>License, LAN &amp; Outbox</button>
        </div>
      </section>

      {subTab === "printers" && <PosPrintersPanel ownerPin={ownerPin} operatorToken={operatorSession?.operatorToken} />}
      {subTab === "dayend" && <PosDayEndKhataPanel ownerPin={ownerPin} operatorToken={operatorSession?.operatorToken} />}
      {subTab === "stock" && <PosStockCountPanel ownerPin={ownerPin} operatorToken={operatorSession?.operatorToken} />}
      {subTab === "backoffice" && <PosBackOfficePanel ownerPin={ownerPin} operatorToken={operatorSession?.operatorToken} menuItems={menuItems} />}
      {subTab === "operations" && <PosFloorWaitlistSandboxPanel ownerPin={ownerPin} operatorToken={operatorSession?.operatorToken} menuItems={menuItems} />}

      {subTab === "license" && (
        <>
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

        <div style={{ marginTop: 12, display: "flex", gap: 10, alignItems: "center", flexWrap: "wrap" }}>
          <button type="button" className="pnc-btn" onClick={() => void handleLeaseOfflineBlock()}>
            Reserve Offline Terminal Block (T02)
          </button>
          {terminalBlockInfo && <span className="pnc-badge pnc-badge-active">Leased Block: {terminalBlockInfo}</span>}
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
      </>
      )}

      {subTab === "register" && (
      <>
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
          <div style={{ display: "flex", gap: 8, flexWrap: "wrap", alignItems: "center" }}>
            <select className="pnc-select" style={{ maxWidth: 150 }} value={paymentProvider} onChange={(e) => setPaymentProvider(e.target.value)}>
              <option value="MANUAL_DYNAMIC_UPI">Dynamic UPI QR</option>
              <option value="PINE_LABS">Pine Labs Plutus EDC</option>
              <option value="RAZORPAY_POS">Razorpay POS EDC</option>
              <option value="PAYTM_POS">Paytm EDC</option>
              <option value="CASH">Cash Drawer</option>
            </select>
            <select className="pnc-select" style={{ maxWidth: 135 }} value={discountBps} onChange={(e) => setDiscountBps(Number(e.target.value))}>
              <option value={0}>0% Discount</option>
              <option value={500}>5% Discount</option>
              <option value={1000}>10% (Cap Check)</option>
              <option value={2500}>25% (Mgr Only)</option>
            </select>
            {!isQuickCounter && (
              <select className="pnc-select" style={{ maxWidth: 145 }} value={tableLabel} onChange={(e) => setTableLabel(e.target.value)}>
                {["Table T-01", "Table T-02", "Table T-03", "Table T-04", "PATIO-01"].map((t) => (
                  <option key={t} value={t}>{t}</option>
                ))}
              </select>
            )}
            <input className="pnc-input" style={{ maxWidth: 155 }} placeholder="B2B GSTIN (optional)" value={b2bGstin} onChange={(e) => setB2bGstin(e.target.value)} />
            {b2bGstin && (
              <input className="pnc-input" style={{ maxWidth: 155 }} placeholder="Company Name" value={b2bLegalName} onChange={(e) => setB2bLegalName(e.target.value)} />
            )}
          </div>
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
              Fire Daily KOT &amp; Settle ({paymentProvider})
            </button>

            {activeIntent && (
              <div className="pnc-card" style={{ marginTop: 14, background: "var(--pnc-surface-muted)" }}>
                <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", flexWrap: "wrap", gap: 8 }}>
                  <strong>Terminal Payment Intent: {activeIntent.providerId}</strong>
                  <span className={`pnc-badge ${activeIntent.status.startsWith("CAPTURED") ? "pnc-badge-active" : "pnc-badge-accent"}`}>
                    {activeIntent.status}
                  </span>
                </div>
                {activeIntent.dynamicQrPayload && (
                  <div style={{ marginTop: 8, fontSize: 12.5, wordBreak: "break-all" }}>
                    <strong>Exact Dynamic UPI URI:</strong> <code>{activeIntent.dynamicQrPayload}</code>
                  </div>
                )}
                {activeIntent.status === "PENDING" && (
                  <div style={{ display: "grid", gap: 8, marginTop: 10 }}>
                    <button type="button" className="pnc-btn pnc-btn-accent" onClick={() => void handleSimulateWebhookCapture()}>
                      Confirm Payment Webhook (Auto-Settle)
                    </button>
                    <form onSubmit={handleOfflineUtrSubmit} style={{ display: "flex", gap: 8, flexWrap: "wrap" }}>
                      <input className="pnc-input" style={{ flex: 1, minWidth: 160 }} placeholder="Offline Fallback UTR (min 8 chars)" value={utrInput} onChange={(e) => setUtrInput(e.target.value)} required />
                      <input className="pnc-input" style={{ flex: 1, minWidth: 160 }} placeholder="Audit reason (e.g. ISP down)" value={utrReason} onChange={(e) => setUtrReason(e.target.value)} required />
                      <button type="submit" className="pnc-btn">Record Offline UTR</button>
                    </form>
                  </div>
                )}
              </div>
            )}

            <div style={{ marginTop: 14, display: "flex", justifyContent: "space-between", alignItems: "center", flexWrap: "wrap", gap: 10 }}>
              <small style={{ color: "var(--pnc-text-muted)" }}>
                Daily KOT tickets today: {kotTickets.slice(0, 5).map((k) => `${k.kotDisplayNumber} (${k.stationId})`).join(", ") || "None fired yet"}
              </small>
              <label style={{ fontSize: 12, display: "inline-flex", alignItems: "center", gap: 6 }}>
                Daily KOT Reset Hour:
                <select className="pnc-select" style={{ maxWidth: 95 }} value={kotResetHour} onChange={(e) => void handleSaveKotResetHour(Number(e.target.value))}>
                  {[0, 3, 4, 5, 6].map((h) => <option key={h} value={h}>{String(h).padStart(2, "0")}:00</option>)}
                </select>
              </label>
            </div>
          </>
        )}
      </section>
      </>
      )}

      {/* Local Hot Outbox Inspection */}
      {subTab === "license" && outbox && outbox.recentLocalOrders.length > 0 && (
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
