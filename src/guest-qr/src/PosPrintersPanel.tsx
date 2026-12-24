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

import { useEffect, useState, type FormEvent } from "react";
import {
  buildPosAuthHeaders,
  type PrinterDeviceRecord,
  type StationPrinterRouteRecord
} from "./types";

interface Props {
  ownerPin: string;
  operatorToken?: string;
}

const DEFAULT_STATIONS = [
  { routeType: "KDS_KOT_STATION", key: "Tandoor" },
  { routeType: "KDS_KOT_STATION", key: "Main Kitchen" },
  { routeType: "KDS_KOT_STATION", key: "Bar" },
  { routeType: "KDS_KOT_STATION", key: "Bakery" },
  { routeType: "BILLING_COUNTER", key: "COUNTER" }
];

export function PosPrintersPanel({ ownerPin, operatorToken }: Props) {
  const [printers, setPrinters] = useState<PrinterDeviceRecord[]>([]);
  const [routes, setRoutes] = useState<StationPrinterRouteRecord[]>([]);
  const [friendlyName, setFriendlyName] = useState("");
  const [connectionType, setConnectionType] = useState("LAN_TCP_9100");
  const [ipAddress, setIpAddress] = useState("192.168.1.210");
  const [port, setPort] = useState(9100);
  const [paperWidthMm, setPaperWidthMm] = useState(80);
  const [stationType, setStationType] = useState("KDS_KOT_STATION");
  const [stationKey, setStationKey] = useState("Tandoor");
  const [primaryPrinterId, setPrimaryPrinterId] = useState("");
  const [fallbackPrinterId, setFallbackPrinterId] = useState("");
  const [copies, setCopies] = useState(1);
  const [statusMsg, setStatusMsg] = useState("");
  const [errMsg, setErrMsg] = useState("");

  async function loadData() {
    setErrMsg("");
    try {
      const resp = await fetch("/api/local-pos/printers", {
        headers: buildPosAuthHeaders(ownerPin, operatorToken)
      });
      if (!resp.ok) {
        const j = await resp.json().catch(() => ({}));
        setErrMsg(j.message || j.code || "Could not load printer mappings.");
        return;
      }
      const json = (await resp.json()) as {
        printers: PrinterDeviceRecord[];
        routes: StationPrinterRouteRecord[];
      };
      setPrinters(json.printers);
      setRoutes(json.routes);
      if (json.printers.length > 0 && !primaryPrinterId) {
        setPrimaryPrinterId(json.printers[0].printerId);
      }
    } catch {
      setErrMsg("Local hub unreachable for printer configuration.");
    }
  }

  useEffect(() => {
    void loadData();
  }, [ownerPin, operatorToken]);

  async function savePrinter(e: FormEvent) {
    e.preventDefault();
    setErrMsg("");
    setStatusMsg("");
    try {
      const resp = await fetch("/api/local-pos/printers", {
        method: "PUT",
        headers: buildPosAuthHeaders(ownerPin, operatorToken),
        body: JSON.stringify({
          printerId: null,
          friendlyName,
          connectionType,
          ipAddress,
          port,
          paperWidthMm,
          printerProfile: "EPSON_ESC_POS",
          isEnabled: true
        })
      });
      const json = await resp.json();
      if (!resp.ok) throw new Error(json.message || json.code || "Failed saving printer.");
      setStatusMsg(`Saved thermal printer '${json.friendlyName}' (${json.ipAddress}:${json.port}).`);
      setFriendlyName("");
      await loadData();
    } catch (ex) {
      setErrMsg(ex instanceof Error ? ex.message : String(ex));
    }
  }

  async function saveRoute(e: FormEvent) {
    e.preventDefault();
    setErrMsg("");
    setStatusMsg("");
    try {
      const resp = await fetch("/api/local-pos/printers/routes", {
        method: "PUT",
        headers: buildPosAuthHeaders(ownerPin, operatorToken),
        body: JSON.stringify({
          routeType: stationType,
          stationOrCounterKey: stationKey,
          primaryPrinterId,
          fallbackPrinterId: fallbackPrinterId || null,
          copies,
          autoCut: true
        })
      });
      const json = await resp.json();
      if (!resp.ok) throw new Error(json.message || json.code || "Failed mapping station.");
      setStatusMsg(`Mapped '${stationKey}' (${stationType}) with ${copies} copies.`);
      await loadData();
    } catch (ex) {
      setErrMsg(ex instanceof Error ? ex.message : String(ex));
    }
  }

  async function runTestPrint(printerId: string) {
    setErrMsg("");
    setStatusMsg("");
    try {
      const resp = await fetch(`/api/local-pos/printers/${printerId}/test-print`, {
        method: "POST",
        headers: buildPosAuthHeaders(ownerPin, operatorToken)
      });
      const json = await resp.json();
      if (!resp.ok) throw new Error(json.message || "Test print failed.");
      setStatusMsg(`${json.status}: ${json.detail}`);
      await loadData();
    } catch (ex) {
      setErrMsg(ex instanceof Error ? ex.message : String(ex));
    }
  }

  return (
    <div style={{ display: "grid", gap: 16 }}>
      {statusMsg && <div className="pnc-toast">{statusMsg}</div>}
      {errMsg && <div className="pnc-toast pnc-toast-danger">{errMsg}</div>}

      <section className="pnc-card">
        <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", flexWrap: "wrap", gap: 8, marginBottom: 8 }}>
          <div>
            <h3 style={{ margin: 0 }}>Thermal Printer Network Directory</h3>
            <small style={{ color: "var(--pnc-text-muted)" }}>
              Configure LAN ESC/POS receipt &amp; KOT printers by IP, USB or Windows Spooler.
            </small>
          </div>
          <span className="pnc-badge pnc-badge-emerald">{printers.length} Configured</span>
        </div>

        <form onSubmit={savePrinter} style={{ display: "grid", gap: 10, marginBottom: 14 }}>
          <div style={{ display: "grid", gridTemplateColumns: "repeat(auto-fit, minmax(170px, 1fr))", gap: 8 }}>
            <input className="pnc-input pnc-input-sm" placeholder="Printer Name (e.g. Tandoor KOT)" value={friendlyName} onChange={(e) => setFriendlyName(e.target.value)} required />
            <select className="pnc-select pnc-select-sm" value={connectionType} onChange={(e) => setConnectionType(e.target.value)}>
              <option value="LAN_TCP_9100">LAN Ethernet / Wi-Fi (TCP 9100)</option>
              <option value="WINDOWS_SPOOLER">Windows USB / Spooler</option>
              <option value="USB">Direct USB ESC/POS</option>
            </select>
            <input className="pnc-input pnc-input-sm" placeholder="192.168.1.210" value={ipAddress} onChange={(e) => setIpAddress(e.target.value)} required />
            <input className="pnc-input pnc-input-sm" type="number" min={1} max={65535} value={port} onChange={(e) => setPort(Number(e.target.value))} required />
            <select className="pnc-select pnc-select-sm" value={paperWidthMm} onChange={(e) => setPaperWidthMm(Number(e.target.value))}>
              <option value={80}>80mm Thermal</option>
              <option value={58}>58mm Compact</option>
            </select>
          </div>
          <div>
            <button type="submit" className="pnc-btn pnc-btn-sm pnc-btn-primary">Add / Save Printer</button>
          </div>
        </form>

        <div className="pnc-table-wrap">
          <table className="pnc-table">
            <thead>
              <tr><th>Printer</th><th>Transport</th><th>Endpoint</th><th>Last Test</th><th>Action</th></tr>
            </thead>
            <tbody>
              {printers.map((p) => (
                <tr key={p.printerId}>
                  <td><strong>{p.friendlyName}</strong><br /><small>{p.paperWidthMm}mm &bull; {p.printerProfile}</small></td>
                  <td>{p.connectionType}</td>
                  <td className="pnc-mono">{p.ipAddress}:{p.port}</td>
                  <td><span className="pnc-badge pnc-badge-gold">{p.lastTestStatus}</span></td>
                  <td>
                    <button type="button" className="pnc-btn pnc-btn-sm pnc-btn-accent" onClick={() => void runTestPrint(p.printerId)}>Test Print ESC/POS</button>
                  </td>
                </tr>
              ))}
              {printers.length === 0 && (
                <tr><td colSpan={5} style={{ color: "var(--pnc-text-muted)" }}>No thermal printers added yet. Add your kitchen &amp; counter printers above.</td></tr>
              )}
            </tbody>
          </table>
        </div>
      </section>

      <section className="pnc-card">
        <h3 style={{ marginTop: 0 }}>Kitchen Station &amp; Counter Printer Routing</h3>
        <form onSubmit={saveRoute} style={{ display: "grid", gap: 10, marginBottom: 14 }}>
          <div style={{ display: "grid", gridTemplateColumns: "repeat(auto-fit, minmax(170px, 1fr))", gap: 8 }}>
            <select className="pnc-select pnc-select-sm" value={stationType} onChange={(e) => setStationType(e.target.value)}>
              <option value="KDS_KOT_STATION">Kitchen KOT Station</option>
              <option value="BILLING_COUNTER">Billing Receipt Counter</option>
            </select>
            <input className="pnc-input pnc-input-sm" list="station-presets" placeholder="Station / Counter Key" value={stationKey} onChange={(e) => setStationKey(e.target.value)} required />
            <datalist id="station-presets">
              {DEFAULT_STATIONS.map((s) => <option key={s.key} value={s.key} />)}
            </datalist>
            <select className="pnc-select pnc-select-sm" value={primaryPrinterId} onChange={(e) => setPrimaryPrinterId(e.target.value)} required>
              <option value="">Select Primary Printer...</option>
              {printers.map((p) => <option key={p.printerId} value={p.printerId}>{p.friendlyName} ({p.ipAddress})</option>)}
            </select>
            <select className="pnc-select pnc-select-sm" value={fallbackPrinterId} onChange={(e) => setFallbackPrinterId(e.target.value)}>
              <option value="">No Failover Backup</option>
              {printers.map((p) => <option key={p.printerId} value={p.printerId}>{p.friendlyName}</option>)}
            </select>
            <input className="pnc-input pnc-input-sm" type="number" min={1} max={5} value={copies} onChange={(e) => setCopies(Number(e.target.value))} />
          </div>
          <div>
            <button type="submit" className="pnc-btn pnc-btn-sm pnc-btn-accent" disabled={printers.length === 0}>Bind Station Route</button>
          </div>
        </form>

        <div className="pnc-table-wrap">
          <table className="pnc-table">
            <thead>
              <tr><th>Route Type</th><th>Station / Counter</th><th>Primary Printer</th><th>Failover</th><th>Copies</th></tr>
            </thead>
            <tbody>
              {routes.map((r) => {
                const pri = printers.find((p) => p.printerId === r.primaryPrinterId)?.friendlyName ?? r.primaryPrinterId;
                const fb = r.fallbackPrinterId ? (printers.find((p) => p.printerId === r.fallbackPrinterId)?.friendlyName ?? r.fallbackPrinterId) : "None";
                return (
                  <tr key={r.routeId}>
                    <td><code>{r.routeType}</code></td>
                    <td><strong>{r.stationOrCounterKey}</strong></td>
                    <td>{pri}</td>
                    <td>{fb}</td>
                    <td className="pnc-mono">{r.copies}x</td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        </div>
      </section>
    </div>
  );
}
