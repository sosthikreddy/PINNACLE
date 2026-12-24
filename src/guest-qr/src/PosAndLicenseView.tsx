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

import { Component, useEffect, useState, type ChangeEvent, type FormEvent, type ReactNode } from "react";
import { MenuStudioView } from "./MenuStudioView";
import { PosAdaptiveRegister } from "./PosAdaptiveRegister";
import { PosAggregatorsCrmPanel } from "./PosAggregatorsCrmPanel";
import { PosBackOfficePanel } from "./PosBackOfficePanel";
import { PosDataOpsPanel } from "./PosDataOpsPanel";
import { PosDayEndKhataPanel } from "./PosDayEndKhataPanel";
import { PosFloorWaitlistSandboxPanel } from "./PosFloorWaitlistSandboxPanel";
import { PosPrintersPanel } from "./PosPrintersPanel";
import { PosReportsAndAnalyticsPanel } from "./PosReportsAndAnalyticsPanel";
import { PosStockCountPanel } from "./PosStockCountPanel";
import { PosVerticalsPanel } from "./PosVerticalsPanel";
import { TokenDisplayBoardView } from "./TokenDisplayBoardView";
import { formatRsFromMinor } from "./posHelpers";
import {
  buildPosAuthHeaders,
  type KotTicketSummary,
  type LocalCompactOutboxStats,
  type LocalLicenseStatus,
  type OperatorSwitchSession,
  type OutletMenuItem,
  type StaffOperatorSummary,
  type StoreProfileConfigSpec,
  type TerminalIntentCreatedResult
} from "./types";

const PIN_STORAGE_KEY = "pinnacle_owner_menu_pin";
type PosSubTab =
  | "register"
  | "floor"
  | "tokens"
  | "menu"
  | "dayend"
  | "stock"
  | "printers"
  | "reports"
  | "aggregators"
  | "verticals"
  | "dataops"
  | "license";

class PanelErrorBoundary extends Component<{ children: ReactNode; resetKey: string }, { errMsg: string | null }> {
  state = { errMsg: null as string | null };
  static getDerivedStateFromError(err: Error) {
    return { errMsg: err.message || "Unexpected panel error." };
  }
  componentDidUpdate(prevProps: { resetKey: string }) {
    if (prevProps.resetKey !== this.props.resetKey && this.state.errMsg) {
      this.setState({ errMsg: null });
    }
  }
  render() {
    if (this.state.errMsg) {
      return (
        <section className="pnc-card">
          <div className="pnc-toast pnc-toast-danger">
            <strong>Workspace Notice:</strong> {this.state.errMsg}
          </div>
          <button type="button" className="pnc-btn pnc-btn-sm pnc-btn-primary" onClick={() => this.setState({ errMsg: null })}>
            Retry Panel
          </button>
        </section>
      );
    }
    return this.props.children;
  }
}

const DEFAULT_STORE_CONFIG: StoreProfileConfigSpec = {
  businessProfile: "FULL_DINING",
  deploymentMode: "STORE_HUB_LAN",
  billingFlow: "PAY_LATER",
  kotTrigger: "WAITER_CONFIRM",
  uiLayout: "TABLE_FLOOR",
  receiptPolicy: "ALWAYS_PRINT",
  tokenDisplayEnabled: false,
  weighingScaleEnabled: false,
  barcodeScanEnabled: false,
  preordersEnabled: false,
  multiBrandEnabled: false,
  openTabsEnabled: false,
  liquorMlInventoryEnabled: false,
  vendorSplitEnabled: false,
  mealSubscriptionsEnabled: false,
  configVersion: 1
};

const STORE_PROFILE_MODES = [
  "FULL_DINING",
  "QSR_COUNTER",
  "CAFE_BAKERY",
  "BAR_PUB_LOUNGE",
  "FOOD_COURT_STALL",
  "CLOUD_KITCHEN",
  "SWEET_SHOP_SCALE",
  "HOTEL_RESTAURANT",
  "CATERING_BANQUET",
  "HOSTEL_MESS",
  "EXPRESS_KIOSK"
];

interface Props {
  license: LocalLicenseStatus | null;
  outbox: LocalCompactOutboxStats | null;
  onRefreshLicense: () => Promise<void>;
  onOpenTokenBoard: () => void;
  preUnlockedPin?: string;
}

export function PosAndLicenseView({ license, outbox, onRefreshLicense, onOpenTokenBoard, preUnlockedPin }: Props) {
  const [ownerPin, setOwnerPin] = useState<string>(() => preUnlockedPin || sessionStorage.getItem(PIN_STORAGE_KEY) || "");
  const [pinInput, setPinInput] = useState("");
  const [unlocked, setUnlocked] = useState<boolean>(Boolean(preUnlockedPin || sessionStorage.getItem(PIN_STORAGE_KEY)));
  const [subTab, setSubTab] = useState<PosSubTab>("register");
  const [selectedTableCode, setSelectedTableCode] = useState<string | null>(null);

  const [menuItems, setMenuItems] = useState<OutletMenuItem[]>([]);
  const [storeConfig, setStoreConfig] = useState<StoreProfileConfigSpec>(DEFAULT_STORE_CONFIG);
  const [pgConfigured, setPgConfigured] = useState<boolean | null>(null);
  const [pgError, setPgError] = useState<string | null>(null);
  const [activeShift, setActiveShift] = useState<{ shiftId: string; openingFloatMinor: number } | null>(null);
  const [posLicense, setPosLicense] = useState<LocalLicenseStatus | null>(null);
  const effectiveLicense = posLicense ?? license;

  const [kitJsonText, setKitJsonText] = useState("");
  const [cloudUrl, setCloudUrl] = useState(() => license?.cloudControlPlaneUrl || "http://localhost:5000");
  const [ownerEmail, setOwnerEmail] = useState("");
  const [ownerPassword, setOwnerPassword] = useState("");
  const [licenseKeyInput, setLicenseKeyInput] = useState("");
  const [statusMsg, setStatusMsg] = useState("");
  const [errorMsg, setErrorMsg] = useState("");

  // Staff Switch & Roster
  const [operatorSession, setOperatorSession] = useState<OperatorSwitchSession | null>(null);
  const [operators, setOperators] = useState<StaffOperatorSummary[]>([]);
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
  const [activeIntent, setActiveIntent] = useState<TerminalIntentCreatedResult | null>(null);
  const [terminalBlockInfo, setTerminalBlockInfo] = useState<string>("");
  const [selectedProfile, setSelectedProfile] = useState<string>(DEFAULT_STORE_CONFIG.businessProfile);

  useEffect(() => {
    if (preUnlockedPin && preUnlockedPin !== ownerPin) {
      setOwnerPin(preUnlockedPin);
      setUnlocked(true);
    }
  }, [preUnlockedPin]);

  useEffect(() => {
    if (license?.cloudControlPlaneUrl) setCloudUrl(license.cloudControlPlaneUrl);
  }, [license?.cloudControlPlaneUrl]);

  async function loadPosState(activePin = ownerPin) {
    if (!activePin) return;
    try {
      const authHeaders = buildPosAuthHeaders(activePin, operatorSession?.operatorToken);
      const [menuR, cfgR, stR, kotR, opR] = await Promise.all([
        fetch("/api/outlet/menu", { headers: authHeaders }),
        fetch("/api/local-pos/store-config", { headers: authHeaders }),
        fetch("/api/local-pos/status", { headers: authHeaders }),
        fetch("/api/local-pos/kot/tickets", { headers: authHeaders }),
        fetch("/api/local-pos/staff/operators", { headers: authHeaders })
      ]);

      if (menuR.ok) {
        const data = (await menuR.json()) as { items: OutletMenuItem[] };
        setMenuItems(data.items);
      }
      if (cfgR.ok) {
        const cj = (await cfgR.json()) as { config?: StoreProfileConfigSpec };
        if (cj.config) {
          setStoreConfig(cj.config);
          setSelectedProfile(cj.config.businessProfile);
        }
      }
      if (stR.ok) {
        const sj = await stR.json();
        setPgConfigured(Boolean(sj.pgConfigured));
        setPgError(sj.pgError ?? null);
        setActiveShift(sj.activeShift ?? null);
        if (sj.license) setPosLicense(sj.license as LocalLicenseStatus);
        if (typeof sj.todayKotCount === "number") setTodayKotCount(sj.todayKotCount);
        if (typeof sj.kotResetHourLocal === "number") setKotResetHour(sj.kotResetHourLocal);
        if (sj.cloudControlPlaneUrl) setCloudUrl(sj.cloudControlPlaneUrl);
      }
      if (kotR.ok) setKotTickets(await kotR.json());
      if (opR.ok) setOperators(await opR.json());
    } catch {
      // Fail gracefully
    }
  }

  useEffect(() => {
    if (unlocked && ownerPin) {
      void loadPosState(ownerPin);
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
      if (!resp.ok) throw new Error("Invalid Owner PIN.");
      sessionStorage.setItem(PIN_STORAGE_KEY, pinInput.trim());
      setOwnerPin(pinInput.trim());
      setUnlocked(true);
    } catch {
      setErrorMsg("Incorrect Owner PIN. On Windows, view it inside %LOCALAPPDATA%\\PINNACLE\\outlet-data\\owner-pin.txt.");
    }
  }

  async function handleSwitchStoreMode(profile: string) {
    setErrorMsg(""); setStatusMsg("");
    const resp = await fetch("/api/local-pos/store-config", {
      method: "PUT",
      headers: buildPosAuthHeaders(ownerPin, operatorSession?.operatorToken),
      body: JSON.stringify({ businessProfile: profile, applyPresetDefaults: true, reason: "Operator POS mode switch" })
    });
    const d = await resp.json().catch(() => ({}));
    if (!resp.ok) {
      setErrorMsg(d.message || d.code || "Store profile update failed.");
      return;
    }
    if (d.config) {
      setStoreConfig(d.config);
      setSelectedProfile(d.config.businessProfile);
    }
    setStatusMsg(`Outlet Mode switched cleanly to ${profile}.`);
    await onRefreshLicense();
  }

  function handleLicenseFile(e: ChangeEvent<HTMLInputElement>) {
    const f = e.target.files?.[0];
    if (!f) return;
    const reader = new FileReader();
    reader.onload = () => setKitJsonText(String(reader.result ?? ""));
    reader.readAsText(f);
  }

  async function handleActivateLicense() {
    setErrorMsg(""); setStatusMsg("");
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
        enabledModules: parsed.signedBundleJson ? JSON.parse(parsed.signedBundleJson).enabled_modules : undefined
      };
      const resp = await fetch("/api/outlet/license/activate", {
        method: "POST",
        headers: buildPosAuthHeaders(ownerPin, operatorSession?.operatorToken),
        body: JSON.stringify(payload)
      });
      if (!resp.ok) throw new Error(await resp.text());
      await onRefreshLicense();
      setKitJsonText("");
      setStatusMsg("License activated & synced with PINNACLE Cloud Control Plane!");
    } catch (err) {
      setErrorMsg(err instanceof Error ? err.message : "Failed to install activation kit.");
    }
  }

  async function handleMasterLoginActivate(e: FormEvent) {
    e.preventDefault();
    setErrorMsg(""); setStatusMsg("");
    try {
      const resp = await fetch("/api/outlet/license/master-activate", {
        method: "POST",
        headers: buildPosAuthHeaders(ownerPin, operatorSession?.operatorToken),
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
      await Promise.all([onRefreshLicense(), loadPosState()]);
      setStatusMsg(`Master App LIVE! Active on POS profile ${json.license?.posProfile} and paired cleanly.`);
    } catch (err) {
      setErrorMsg(err instanceof Error ? err.message : "Master App login activation failed.");
    }
  }

  async function handleSyncNow() {
    setErrorMsg(""); setStatusMsg("");
    try {
      const resp = await fetch("/api/outlet/license/sync-now", {
        method: "POST",
        headers: buildPosAuthHeaders(ownerPin, operatorSession?.operatorToken)
      });
      const json = (await resp.json()) as { cloudReachable: boolean; license: LocalLicenseStatus };
      await Promise.all([onRefreshLicense(), loadPosState()]);
      if (json.license.licenseStatus === "REVOKED") {
        setErrorMsg(`ACCESS REVOKED: ${json.license.revocationReason || "Suspended by PINNACLE Admin"}`);
      } else {
        setStatusMsg(json.cloudReachable ? "License verified ACTIVE & local outbox synced to Cloud DB!" : "Cloud unreachable right now; running in compact local mode.");
      }
    } catch (err) {
      setErrorMsg(err instanceof Error ? err.message : "Sync failed.");
    }
  }

  async function handleTableOrderCheckout(params: {
    tableLabel: string;
    channel: string;
    paymentProvider: string;
    discountBps: number;
    b2bGstin: string;
    b2bLegalName: string;
    tenderMode?: string;
    khataAccountId?: string | null;
    cart: Record<string, number>;
  }) {
    setErrorMsg(""); setStatusMsg("");
    const lines = Object.entries(params.cart)
      .filter(([, qty]) => qty > 0)
      .map(([itemId, quantity]) => ({ itemId, quantity, specialNotes: null }));

    if (lines.length === 0) {
      setErrorMsg("Select at least 1 dish before checkout.");
      return undefined;
    }

    try {
      const headers = buildPosAuthHeaders(ownerPin, operatorSession?.operatorToken);
      const outboxResp = await fetch("/api/outlet/pos/orders", {
        method: "POST",
        headers,
        body: JSON.stringify({ tableOrTokenLabel: params.tableLabel, channel: params.channel, lines })
      });
      const data = await outboxResp.json();
      if (!outboxResp.ok) {
        await onRefreshLicense();
        throw new Error(data.message || data.code || "Order blocked");
      }

      const selectedItems = lines
        .map((l) => ({ line: l, item: menuItems.find((m) => m.itemId === l.itemId) }))
        .filter((x) => Boolean(x.item));

      let totalMinor = 0;
      for (const { line, item } of selectedItems) {
        const net = Math.round(item!.unitPriceMinor * line.quantity * (1 - params.discountBps / 10000));
        totalMinor += net + Math.round((net * (item!.taxRateBps || 500)) / 10000);
      }

      const tMode = params.tenderMode || params.paymentProvider || "CASH";
      const half = Math.floor(totalMinor / 2);
      const tenders = tMode === "SPLIT_50_50"
        ? [
            { tenderMode: "CASH", amountMinor: half, gatewayRef: "SPLIT-CASH", maskedLast4: null, khataAccountId: null },
            { tenderMode: "UPI", amountMinor: totalMinor - half, gatewayRef: "SPLIT-UPI", maskedLast4: null, khataAccountId: null }
          ]
        : [
            {
              tenderMode: tMode === "MANUAL_DYNAMIC_UPI" ? "UPI" : tMode,
              amountMinor: totalMinor,
              gatewayRef: `LOC-${tMode}`,
              maskedLast4: null,
              khataAccountId: tMode === "KHATA" ? params.khataAccountId : null
            }
          ];

      let kotResult: Record<string, unknown> | undefined;
      if (selectedItems.length > 0) {
        const kotResp = await fetch("/api/local-pos/orders/create-kot-and-invoice", {
          method: "POST",
          headers,
          body: JSON.stringify({
            tableLabel: params.tableLabel,
            channel: params.channel,
            discountBps: params.discountBps,
            b2bGstin: params.b2bGstin.trim() || null,
            b2bLegalName: params.b2bLegalName.trim() || null,
            tenderMode: tMode === "MANUAL_DYNAMIC_UPI" ? "UPI" : tMode,
            khataAccountId: params.khataAccountId ?? null,
            tenders,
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
          kotResult = kj;
          const labels = (kj.kot?.tickets ?? []).map((t: { kotDisplayNumber: string }) => t.kotDisplayNumber).join(", ");
          if (tMode === "MANUAL_DYNAMIC_UPI" && kj.invoice?.invoiceId) {
            const pResp = await fetch("/api/local-pos/payments/terminal-intent", {
              method: "POST",
              headers,
              body: JSON.stringify({
                invoiceId: kj.invoice.invoiceId,
                shiftId: kj.shiftId,
                providerId: "MANUAL_DYNAMIC_UPI",
                amountMinor: kj.invoice.grandTotalMinor,
                currencyCode: "INR",
                awaitWebhook: true
              })
            });
            if (pResp.ok) setActiveIntent(await pResp.json());
          }
          setStatusMsg(
            `Fired ${labels || "KOT"} • Issued Invoice ${kj.invoice?.invoiceNumber ?? data.order.localOrderRef} • Cloud: ${data.syncedToCloud ? "SYNCED" : "QUEUED"}`
          );
        } else {
          const kErr = await kotResp.json().catch(() => ({}));
          if (kotResp.status === 403 && kErr.code) throw new Error(`${kErr.code}: ${kErr.message || "Role permission denied."}`);
          if (kErr.message || kErr.code) throw new Error(kErr.message || kErr.code);
        }
      }

      await loadPosState(ownerPin);
      await onRefreshLicense();
      return kotResult;
    } catch (err) {
      setErrorMsg(err instanceof Error ? err.message : "POS Billing failed.");
      return undefined;
    }
  }

  async function handleOperatorSwitch(mode: "PIN" | "NFC") {
    setErrorMsg(""); setStatusMsg("");
    try {
      const resp = await fetch("/api/local-pos/auth/switch-operator", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ pin: mode === "PIN" ? switchPin : null, nfcBadgeUid: mode === "NFC" ? switchNfc : null })
      });
      const json = await resp.json();
      if (!resp.ok) throw new Error(json.message || json.code || "Switch denied.");
      setOperatorSession(json);
      setSwitchPin(""); setSwitchNfc("");
      setStatusMsg(`Operator Active: ${json.fullName} (${json.role}) • Max Discount ${(json.maxDiscountBps / 100).toFixed(1)}%`);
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
        body: JSON.stringify({ userId: null, fullName: newOpName, role: newOpRole, pin: newOpPin, nfcBadgeUid: newOpNfc || null })
      });
      const json = await resp.json();
      if (!resp.ok) throw new Error(json.message || "Enrollment failed.");
      setStatusMsg(`Enrolled ${json.fullName} (${json.role}) cleanly.`);
      setShowEnrollOperator(false);
      setNewOpName(""); setNewOpPin(""); setNewOpNfc("");
      await loadPosState(ownerPin);
    } catch (ex) {
      setErrorMsg(ex instanceof Error ? ex.message : String(ex));
    }
  }

  async function handleRevokeOperator(userId: string) {
    await fetch(`/api/local-pos/staff/operators/${userId}/revoke?deactivate=true`, {
      method: "POST",
      headers: buildPosAuthHeaders(ownerPin, operatorSession?.operatorToken)
    });
    setStatusMsg("Staff operator deactivated cleanly.");
    await loadPosState(ownerPin);
  }

  async function handleRefreshPaymentStatus() {
    if (!activeIntent) return;
    const resp = await fetch(`/api/local-pos/payments/terminal-intent/${activeIntent.terminalTxnId}`, {
      headers: buildPosAuthHeaders(ownerPin, operatorSession?.operatorToken)
    });
    const json = await resp.json();
    if (!resp.ok) { setErrorMsg(json.message || "Status lookup failed."); return; }
    setActiveIntent({ ...activeIntent, status: json.status, gatewayReference: json.gatewayReference });
    setStatusMsg(`Intent status: ${json.status}`);
  }

  async function handleOfflineUtrSubmit(utr: string, reason: string) {
    if (!activeIntent) return;
    const resp = await fetch("/api/local-pos/payments/offline-utr", {
      method: "POST",
      headers: buildPosAuthHeaders(ownerPin, operatorSession?.operatorToken),
      body: JSON.stringify({ terminalTxnId: activeIntent.terminalTxnId, shiftId: null, utrReference: utr, reason })
    });
    const json = await resp.json();
    if (!resp.ok) { setErrorMsg(json.message || json.code || "Offline UTR rejected."); return; }
    setActiveIntent({ ...activeIntent, status: "CAPTURED_OFFLINE_UTR", gatewayReference: json.utrReference });
    setStatusMsg(`Audited Offline UTR ${json.utrReference} recorded!`);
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
    const resp = await fetch("/api/local-pos/terminal-blocks/lease", {
      method: "POST",
      headers: buildPosAuthHeaders(ownerPin, operatorSession?.operatorToken),
      body: JSON.stringify({ terminalCode: "T02", blockSize: 50 })
    });
    const json = await resp.json();
    if (!resp.ok) { setErrorMsg(json.message || json.code || "Block lease failed."); return; }
    setTerminalBlockInfo(`${json.seriesPrefix}-${String(json.rangeStart).padStart(6, "0")}..${String(json.rangeEnd).padStart(6, "0")}`);
  }

  const isRevoked = effectiveLicense?.licenseStatus === "REVOKED";

  if (!unlocked) {
    return (
      <section className="pnc-card" style={{ maxWidth: 460, margin: "28px auto" }}>
        <span className="pnc-badge pnc-badge-gold">LOCAL HUB TERMINAL LOCK</span>
        <h2 style={{ marginTop: 10 }}>Unlock Local POS &amp; Sync Console</h2>
        <p style={{ fontSize: 13, color: "var(--pnc-text-muted)" }}>
          Enter your Owner PIN found in <code>%LOCALAPPDATA%\PINNACLE\outlet-data\owner-pin.txt</code>.
        </p>
        {errorMsg && <div className="pnc-toast pnc-toast-danger">{errorMsg}</div>}
        <form onSubmit={handleUnlock} style={{ display: "grid", gap: 10 }}>
          <input className="pnc-input pnc-mono" type="password" placeholder="6-digit Owner PIN" value={pinInput} onChange={(e) => setPinInput(e.target.value)} required />
          <button type="submit" className="pnc-btn pnc-btn-primary">Unlock Terminal</button>
        </form>
      </section>
    );
  }

  const navItems: Array<{ id: PosSubTab; label: string }> = [
    { id: "register", label: "Counter Billing" },
    { id: "floor", label: "Floor & Tables" },
    { id: "tokens", label: "KOT & Token Display" },
    { id: "menu", label: "Menu & CSV Studio" },
    { id: "dayend", label: "Day-End & Khata" },
    { id: "stock", label: "Inventory & POs" },
    { id: "printers", label: "Printers & Staff" },
    { id: "reports", label: "Reports & AI Forecast" },
    { id: "aggregators", label: "Aggregators & CRM" },
    { id: "verticals", label: "Hospitality Verticals" },
    { id: "dataops", label: "Data, Import & Backup" },
    { id: "license", label: "License & LAN Hub" }
  ];

  return (
    <div className="pnc-pos-body">
      {/* Stitch Persistent 9-Item Left Navigation Rail */}
      <aside className="pnc-left-rail">
        <div className="pnc-rail-nav">
          {navItems.map((item) => (
            <button
              key={item.id}
              type="button"
              className={`pnc-rail-btn ${subTab === item.id ? "is-active" : ""}`}
              onClick={() => setSubTab(item.id)}
            >
              {item.label}
            </button>
          ))}
        </div>

        <div className="pnc-rail-footer">
          <div style={{ fontWeight: 700, color: "var(--pnc-text)" }}>
            {operatorSession ? operatorSession.fullName : "Owner Session"}
          </div>
          <div style={{ color: "var(--pnc-text-muted)", marginTop: 2 }}>
            {operatorSession ? `${operatorSession.role} • Max ${(operatorSession.maxDiscountBps / 100).toFixed(0)}% Disc` : "Full Admin Cap • Terminal #01"}
          </div>
          <div style={{ marginTop: 8 }}>
            <span className={`pnc-badge ${pgConfigured === false ? "pnc-badge-danger" : "pnc-badge-emerald"}`}>
              {pgConfigured === false ? "PG Check Required" : "Store DB: Online"}
            </span>
          </div>
        </div>
      </aside>

      {/* Main Fluid Workspace */}
      <section className="pnc-pos-workspace">
        {/* Top Terminal Status & Action Strip */}
        <div className="pnc-card" style={{ padding: 12, marginBottom: 16 }}>
          <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", flexWrap: "wrap", gap: 10 }}>
            <div className="pnc-status-pills">
              <span className="pnc-badge pnc-badge-gold">
                {effectiveLicense?.outletName || "Main Outlet"} &bull; {storeConfig.businessProfile}
              </span>
              <span className={`pnc-badge ${pgConfigured === false ? "pnc-badge-danger" : "pnc-badge-emerald"}`}>
                {pgConfigured === false ? `Store DB Warning` : activeShift ? `Shift Open • ${formatRsFromMinor(activeShift.openingFloatMinor)}` : "Store DB Ready (Open Shift in Day-End)"}
              </span>
              <span className="pnc-badge">KOTs Today: {todayKotCount}</span>
            </div>

            <div style={{ display: "flex", gap: 6, flexWrap: "wrap", alignItems: "center" }}>
              <input className="pnc-input pnc-input-sm" style={{ width: 98 }} type="password" placeholder="Staff PIN" value={switchPin} onChange={(e) => setSwitchPin(e.target.value)} />
              <button type="button" className="pnc-btn pnc-btn-sm" onClick={() => void handleOperatorSwitch("PIN")} disabled={switchPin.length < 4}>Switch</button>
              {operatorSession && (
                <button
                  type="button"
                  className="pnc-btn pnc-btn-sm"
                  onClick={async () => {
                    await fetch("/api/local-pos/auth/logout", { method: "POST", headers: buildPosAuthHeaders(ownerPin, operatorSession.operatorToken) }).catch(() => null);
                    setOperatorSession(null);
                    setStatusMsg("Operator session locked back to terminal idle.");
                  }}
                >
                  Lock Staff
                </button>
              )}
              <button type="button" className="pnc-btn pnc-btn-sm" onClick={onOpenTokenBoard}>Pop-Out Token Screen</button>
              <button type="button" className="pnc-btn pnc-btn-sm pnc-btn-primary" onClick={() => void handleSyncNow()}>Sync Cloud</button>
            </div>
          </div>
        </div>

        {pgConfigured === false && pgError && (
          <div className="pnc-toast pnc-toast-danger">
            <strong>Local PostgreSQL Connection Alert:</strong> {pgError}
          </div>
        )}
        {statusMsg && <div className="pnc-toast">{statusMsg}</div>}
        {errorMsg && <div className="pnc-toast pnc-toast-danger">{errorMsg}</div>}

        <PanelErrorBoundary resetKey={subTab}>
        {subTab === "register" && (
          <PosAdaptiveRegister
            ownerPin={ownerPin}
            operatorToken={operatorSession?.operatorToken}
            license={license}
            storeConfig={storeConfig}
            menuItems={menuItems}
            kotTickets={kotTickets}
            kotResetHour={kotResetHour}
            activeIntent={activeIntent}
            initialTableCode={selectedTableCode}
            onSaveKotResetHour={handleSaveKotResetHour}
            onTableOrderCheckout={handleTableOrderCheckout}
            onRefreshPaymentStatus={handleRefreshPaymentStatus}
            onOfflineUtrSubmit={handleOfflineUtrSubmit}
            onOpenTokenBoard={onOpenTokenBoard}
            onRefreshAfterSale={async () => {
              await loadPosState(ownerPin);
              await onRefreshLicense();
            }}
            onFeedback={(s, e) => {
              setStatusMsg(s);
              setErrorMsg(e);
            }}
          />
        )}

        {subTab === "floor" && (
          <PosFloorWaitlistSandboxPanel
            ownerPin={ownerPin}
            operatorToken={operatorSession?.operatorToken}
            menuItems={menuItems}
            onSelectTableForOrder={(code) => {
              setSelectedTableCode(code);
              setSubTab("register");
              setStatusMsg(`Selected ${code} for order billing.`);
            }}
          />
        )}

        {subTab === "tokens" && (
          <TokenDisplayBoardView
            license={license}
            ownerPin={ownerPin}
            operatorToken={operatorSession?.operatorToken}
            onBackToPos={() => setSubTab("register")}
          />
        )}

        {subTab === "menu" && (
          <MenuStudioView license={license} embeddedPin={ownerPin} />
        )}

        {subTab === "dayend" && (
          <PosDayEndKhataPanel ownerPin={ownerPin} operatorToken={operatorSession?.operatorToken} />
        )}

        {subTab === "stock" && (
          <div style={{ display: "grid", gap: 16 }}>
            <PosStockCountPanel ownerPin={ownerPin} operatorToken={operatorSession?.operatorToken} />
            <PosBackOfficePanel ownerPin={ownerPin} operatorToken={operatorSession?.operatorToken} menuItems={menuItems} />
          </div>
        )}

        {subTab === "printers" && (
          <div style={{ display: "grid", gap: 16 }}>
            <PosPrintersPanel ownerPin={ownerPin} operatorToken={operatorSession?.operatorToken} />

            {/* Staff Operator Roster & Enrollment */}
            <section className="pnc-card">
              <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", flexWrap: "wrap", gap: 8, marginBottom: 12 }}>
                <div>
                  <h3 style={{ margin: 0 }}>Staff PIN / NFC Badge Roster ({operators.length})</h3>
                  <small style={{ color: "var(--pnc-text-muted)" }}>Enroll Cashiers, Captains, Managers &amp; Owners with role-capped discounts/refunds.</small>
                </div>
                <button type="button" className="pnc-btn pnc-btn-sm pnc-btn-primary" onClick={() => setShowEnrollOperator(!showEnrollOperator)}>
                  {showEnrollOperator ? "Close" : "+ Enroll Staff"}
                </button>
              </div>

              {showEnrollOperator && (
                <form onSubmit={handleEnrollOperator} style={{ display: "grid", gridTemplateColumns: "repeat(auto-fit, minmax(150px, 1fr))", gap: 8, marginBottom: 14, padding: 12, borderRadius: 10, background: "var(--pnc-surface-low)" }}>
                  <input className="pnc-input pnc-input-sm" placeholder="Staff Full Name" value={newOpName} onChange={(e) => setNewOpName(e.target.value)} required />
                  <select className="pnc-select pnc-select-sm" value={newOpRole} onChange={(e) => setNewOpRole(e.target.value)}>
                    <option value="Cashier">Cashier (5% disc cap)</option>
                    <option value="Captain">Captain (Pre-KOT)</option>
                    <option value="Manager">Manager (25% disc cap)</option>
                    <option value="Owner">Owner (Full)</option>
                  </select>
                  <input className="pnc-input pnc-input-sm" placeholder="PIN (4-6 digits)" value={newOpPin} onChange={(e) => setNewOpPin(e.target.value)} required />
                  <input className="pnc-input pnc-input-sm" placeholder="Optional NFC UID" value={newOpNfc} onChange={(e) => setNewOpNfc(e.target.value)} />
                  <button type="submit" className="pnc-btn pnc-btn-sm pnc-btn-emerald">Save Operator</button>
                </form>
              )}

              <div style={{ display: "flex", gap: 8, flexWrap: "wrap", marginBottom: 12 }}>
                <input className="pnc-input pnc-input-sm" style={{ maxWidth: 190 }} placeholder="Test NFC Badge Tap UID" value={switchNfc} onChange={(e) => setSwitchNfc(e.target.value)} />
                <button type="button" className="pnc-btn pnc-btn-sm" onClick={() => void handleOperatorSwitch("NFC")} disabled={!switchNfc.trim()}>Tap NFC Badge</button>
              </div>

              <div className="pnc-table-wrap">
                <table className="pnc-table">
                  <thead><tr><th>Name</th><th>Role</th><th>Max Disc</th><th>NFC Badge</th><th>Status</th><th>Action</th></tr></thead>
                  <tbody>
                    {operators.map((op) => (
                      <tr key={op.userId}>
                        <td><strong>{op.fullName}</strong></td>
                        <td>{op.role}</td>
                        <td className="pnc-mono">{(op.maxDiscountBps / 100).toFixed(0)}%</td>
                        <td>{op.hasNfcBadge ? "Bound" : "PIN Only"}</td>
                        <td><span className={`pnc-badge ${op.isActive ? "pnc-badge-emerald" : "pnc-badge-danger"}`}>{op.isActive ? "ACTIVE" : "REVOKED"}</span></td>
                        <td>
                          {op.isActive && (
                            <button type="button" className="pnc-btn pnc-btn-sm pnc-btn-danger" onClick={() => void handleRevokeOperator(op.userId)}>Revoke</button>
                          )}
                        </td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            </section>
          </div>
        )}

        {subTab === "reports" && (
          <PosReportsAndAnalyticsPanel ownerPin={ownerPin} operatorToken={operatorSession?.operatorToken} />
        )}

        {subTab === "aggregators" && (
          <PosAggregatorsCrmPanel ownerPin={ownerPin} operatorToken={operatorSession?.operatorToken} menuItems={menuItems} />
        )}

        {subTab === "verticals" && (
          <PosVerticalsPanel
            ownerPin={ownerPin}
            operatorToken={operatorSession?.operatorToken}
            menuItems={menuItems}
            onSwitchToInventory={() => setSubTab("stock")}
          />
        )}

        {subTab === "dataops" && (
          <PosDataOpsPanel ownerPin={ownerPin} operatorToken={operatorSession?.operatorToken} />
        )}

        {subTab === "license" && (
          <div style={{ display: "grid", gap: 16 }}>
            <div className="pnc-grid-4">
              <div className="pnc-kpi">
                <div className="pnc-kpi-label">License State</div>
                <div className="pnc-kpi-value" style={{ color: isRevoked ? "var(--pnc-danger)" : "var(--pnc-emerald)" }}>
                  {effectiveLicense?.licenseStatus ?? "ACTIVE"}
                </div>
                <div style={{ fontSize: 12, color: "var(--pnc-text-muted)", marginTop: 4 }}>{effectiveLicense?.posProfile}</div>
              </div>
              <div className="pnc-kpi">
                <div className="pnc-kpi-label">Valid Until</div>
                <div className="pnc-kpi-value" style={{ fontSize: 16 }}>
                  {effectiveLicense?.validUntilUtc ? new Date(effectiveLicense.validUntilUtc).toLocaleDateString() : `${effectiveLicense?.offlineMaxDays ?? 7}d Lease`}
                </div>
                <div style={{ fontSize: 12, color: "var(--pnc-text-muted)", marginTop: 4 }}>
                  Last Sync: {effectiveLicense?.lastCloudSyncUtc ? new Date(effectiveLicense.lastCloudSyncUtc).toLocaleTimeString() : "Pending"}
                </div>
              </div>
              <div className="pnc-kpi">
                <div className="pnc-kpi-label">Compact Outbox</div>
                <div className="pnc-kpi-value">
                  {outbox?.localRetainedRowCount ?? 0} / {outbox?.compactCap ?? 25}
                </div>
                <div style={{ fontSize: 12, color: "var(--pnc-text-muted)", marginTop: 4 }}>Pending: {outbox?.pendingUnsyncedCount ?? 0}</div>
              </div>
              <div className="pnc-kpi">
                <div className="pnc-kpi-label">Today Local Sales</div>
                <div className="pnc-kpi-value">{formatRsFromMinor(outbox?.todayGrossSalesMinor ?? 0)}</div>
                <div style={{ fontSize: 12, color: "var(--pnc-text-muted)", marginTop: 4 }}>Orders: {outbox?.todayOrdersCount ?? 0}</div>
              </div>
            </div>

            <section className="pnc-card">
              <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", flexWrap: "wrap", gap: 10 }}>
                <div>
                  <h3 style={{ margin: 0 }}>Cloud Control Plane &amp; Store Mode Setup</h3>
                  <small style={{ color: "var(--pnc-text-muted)" }}>Enabled Modules ({effectiveLicense?.enabledModules.length ?? 0}): {effectiveLicense?.enabledModules.slice(0, 8).join(", ")}...</small>
                </div>
                <div style={{ display: "flex", gap: 8, flexWrap: "wrap" }}>
                  <button type="button" className="pnc-btn pnc-btn-sm pnc-btn-primary" onClick={() => void handleSyncNow()}>Sync Cloud Now</button>
                  <button type="button" className="pnc-btn pnc-btn-sm" onClick={() => void handleLeaseOfflineBlock()}>Reserve Block (T02)</button>
                </div>
              </div>
              {terminalBlockInfo && <div className="pnc-toast" style={{ marginTop: 10 }}>Leased Offline Block: {terminalBlockInfo}</div>}

              <div style={{ display: "flex", gap: 8, alignItems: "center", flexWrap: "wrap", marginTop: 12 }}>
                <label className="pnc-label" style={{ margin: 0 }}>POS Operating Format:</label>
                <select className="pnc-select pnc-select-sm" style={{ maxWidth: 230 }} value={selectedProfile} onChange={(e) => setSelectedProfile(e.target.value)}>
                  {STORE_PROFILE_MODES.map((m) => <option key={m} value={m}>{m}</option>)}
                </select>
                <button type="button" className="pnc-btn pnc-btn-sm pnc-btn-accent" onClick={() => void handleSwitchStoreMode(selectedProfile)}>Apply Store Mode</button>
              </div>

              <details open={!effectiveLicense?.isActivated} style={{ marginTop: 14 }}>
                <summary style={{ cursor: "pointer", fontWeight: 700, fontSize: 13.5, color: "var(--pnc-accent)" }}>
                  Activate Master Hub with Owner Cloud Credentials + License Key
                </summary>
                <form onSubmit={handleMasterLoginActivate} style={{ marginTop: 10, display: "grid", gap: 8 }}>
                  <div className="pnc-grid-3">
                    <input className="pnc-input pnc-input-sm" placeholder="Owner Email / Username" value={ownerEmail} onChange={(e) => setOwnerEmail(e.target.value)} required />
                    <input className="pnc-input pnc-input-sm" type="password" placeholder="Owner Account Password" value={ownerPassword} onChange={(e) => setOwnerPassword(e.target.value)} required />
                    <input className="pnc-input pnc-input-sm pnc-mono" placeholder="PINNACLE-XXXX-XXXX-XXXX-XXXX" value={licenseKeyInput} onChange={(e) => setLicenseKeyInput(e.target.value)} required />
                  </div>
                  <div style={{ display: "flex", gap: 8, flexWrap: "wrap" }}>
                    <input className="pnc-input pnc-input-sm" style={{ flex: 1 }} placeholder="Cloud URL (e.g. http://localhost:5000)" value={cloudUrl} onChange={(e) => setCloudUrl(e.target.value)} />
                    <button type="submit" className="pnc-btn pnc-btn-sm pnc-btn-emerald">Activate &amp; Connect Cloud</button>
                  </div>
                </form>
              </details>

              <details style={{ marginTop: 10 }}>
                <summary style={{ cursor: "pointer", fontSize: 13, color: "var(--pnc-text-muted)" }}>
                  Offline Fallback: Import activation-kit.json
                </summary>
                <div style={{ marginTop: 8, display: "grid", gap: 8 }}>
                  <input type="file" accept=".json" onChange={handleLicenseFile} />
                  <textarea className="pnc-textarea" placeholder="Paste activation-kit.json..." value={kitJsonText} onChange={(e) => setKitJsonText(e.target.value)} />
                  <button type="button" className="pnc-btn pnc-btn-sm pnc-btn-primary" onClick={() => void handleActivateLicense()} disabled={!kitJsonText.trim()}>Install Activation Kit</button>
                </div>
              </details>
            </section>

            {outbox && outbox.recentLocalOrders.length > 0 && (
              <section className="pnc-card">
                <h3 style={{ marginTop: 0 }}>Compact Outbox History</h3>
                <div className="pnc-table-wrap">
                  <table className="pnc-table">
                    <thead><tr><th>Order Ref</th><th>Channel</th><th>Total</th><th>Status</th></tr></thead>
                    <tbody>
                      {outbox.recentLocalOrders.map((r) => (
                        <tr key={r.localOrderRef}>
                          <td className="pnc-mono">{r.localOrderRef}</td>
                          <td>{r.channel}</td>
                          <td className="pnc-mono">{formatRsFromMinor(r.orderTotalMinor)}</td>
                          <td><span className={`pnc-badge ${r.syncedToCloud ? "pnc-badge-emerald" : "pnc-badge-gold"}`}>{r.syncedToCloud ? "SYNCED" : "QUEUED"}</span></td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
              </section>
            )}
          </div>
        )}
        </PanelErrorBoundary>
      </section>
    </div>
  );
}
