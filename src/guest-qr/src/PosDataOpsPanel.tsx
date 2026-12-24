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
import { formatRsFromMinor } from "./posHelpers";
import { buildPosAuthHeaders } from "./types";

interface Props {
  ownerPin: string;
  operatorToken?: string;
}

export function PosDataOpsPanel({ ownerPin, operatorToken }: Props) {
  // Payment Webhooks & Simulator
  const [webhooks, setWebhooks] = useState<Array<{ deliveryId: string; providerId: string; status: string; amountMinor?: number }>>([]);
  const [simTxnId, setSimTxnId] = useState("");
  const [simProvider, setSimProvider] = useState("PINE_LABS");
  const [simAmountRupees, setSimAmountRupees] = useState("345");

  // WhatsApp & Direct Orders
  const [waLogs, setWaLogs] = useState<Array<{ logId: string; triggerType: string; recipientMasked: string; status: string }>>([]);
  const [waPhone, setWaPhone] = useState("+919876543210");
  const [directOrders, setDirectOrders] = useState<Array<{ orderNumber: string; fulfillmentMode: string; riderProvider: string; grandTotalMinor: number; status: string }>>([]);

  // Commissary Indents
  const [indents, setIndents] = useState<Array<{ indentId: string; itemName: string; requestedQty: number; status: string }>>([]);
  const [indentItem, setIndentItem] = useState("Makhani Gravy Base (kg)");
  const [indentQty, setIndentQty] = useState("25");

  // Staged Legacy Importer
  const [importDomain, setImportDomain] = useState("Stock");
  const [importCsv, setImportCsv] = useState("sku,name,unit,qty_on_hand\nST-901,Whole Cashews W320,kg,18");
  const [stagedBatchId, setStagedBatchId] = useState("");

  // Encrypted Backups
  const [backups, setBackups] = useState<Array<{ fileName: string; sizeBytes: number; createdAtUtc: string }>>([]);
  const [backupDir, setBackupDir] = useState("");

  const [msg, setMsg] = useState("");
  const [err, setErr] = useState("");

  const headers = buildPosAuthHeaders(ownerPin, operatorToken);

  async function refreshAll() {
    setErr("");
    try {
      const [whR, waR, drR, cmR, bkR] = await Promise.all([
        fetch("/api/local-pos/payments/webhooks/history", { headers }),
        fetch("/api/local-pos/whatsapp/logs", { headers }),
        fetch("/api/local-pos/direct-orders", { headers }),
        fetch("/api/local-pos/commissary/overview", { headers }),
        fetch("/api/local-pos/backups", { headers })
      ]);
      if (whR.ok) {
        const wj = await whR.json();
        setWebhooks(Array.isArray(wj) ? wj : (wj.events ?? []));
      }
      if (waR.ok) setWaLogs(await waR.json());
      if (drR.ok) setDirectOrders(await drR.json());
      if (cmR.ok) {
        const cj = await cmR.json();
        setIndents(cj.indents ?? []);
      }
      if (bkR.ok) {
        const bj = await bkR.json();
        setBackupDir(bj.backupDirectory ?? "");
        setBackups(bj.files ?? []);
      }
    } catch {
      setErr("Could not reach Data Operations endpoints.");
    }
  }

  useEffect(() => {
    void refreshAll();
  }, [ownerPin, operatorToken]);

  async function handleSimulateWebhook(e: FormEvent) {
    e.preventDefault();
    setMsg(""); setErr("");
    const r = await fetch("/api/local-pos/payments/simulate-webhook", {
      method: "POST",
      headers,
      body: JSON.stringify({
        providerId: simProvider,
        terminalTxnId: simTxnId.trim() || crypto.randomUUID(),
        amountMinor: Math.round(Number(simAmountRupees || "100") * 100),
        status: "CAPTURED"
      })
    });
    const d = await r.json().catch(() => ({}));
    if (!r.ok) { setErr(d.message || d.code || "Webhook simulation failed."); return; }
    setMsg(`Verified HMAC Payment Webhook ingested (${simProvider} • ${d.status ?? "CAPTURED"}).`);
    await refreshAll();
  }

  async function handleDryRunImport() {
    setMsg(""); setErr("");
    const r = await fetch("/api/local-pos/importer/dry-run", {
      method: "POST",
      headers,
      body: JSON.stringify({ domain: importDomain, csvContent: importCsv })
    });
    const d = await r.json().catch(() => ({}));
    if (!r.ok) { setErr(d.errors?.[0]?.errorMessage || d.code || "Dry-run validation failed."); return; }
    setStagedBatchId(d.importBatchId);
    setMsg(`Dry-run PASSED: ${d.validRows} rows validated cleanly! Ready to Commit.`);
  }

  async function handleCommitImport() {
    if (!stagedBatchId) return;
    const r = await fetch(`/api/local-pos/importer/commit/${stagedBatchId}`, { method: "POST", headers });
    const d = await r.json().catch(() => ({}));
    if (!r.ok) { setErr(d.code || "Commit failed."); return; }
    setMsg(`Committed ${d.importedCount} ${importDomain} record(s) (Batch ${stagedBatchId.slice(0, 8)}).`);
  }

  async function handleRollbackImport() {
    if (!stagedBatchId) return;
    const r = await fetch(`/api/local-pos/importer/rollback/${stagedBatchId}`, { method: "POST", headers });
    const d = await r.json().catch(() => ({}));
    if (r.ok) {
      setMsg(`Atomically rolled back ${d.deletedCount ?? 0} imported row(s)!`);
      setStagedBatchId("");
    }
  }

  async function handleCreateBackup() {
    setMsg(""); setErr("");
    const r = await fetch("/api/local-pos/backups/create", { method: "POST", headers });
    const d = await r.json().catch(() => ({}));
    if (!r.ok) { setErr(d.message || d.code || "Backup creation failed."); return; }
    setMsg(`Created AES-256-GCM Encrypted Backup ${d.fileName} (${d.artifactCount} artifacts).`);
    await refreshAll();
  }

  return (
    <div style={{ display: "grid", gap: 16 }}>
      {err && <div className="pnc-toast pnc-toast-danger">{err}</div>}
      {msg && <div className="pnc-toast">{msg}</div>}

      <div className="pnc-grid-2">
        <section className="pnc-card">
          <h3 style={{ marginTop: 0 }}>Payment Terminal Webhooks ({webhooks.length})</h3>
          <form onSubmit={handleSimulateWebhook} style={{ display: "grid", gridTemplateColumns: "1fr 1fr 100px auto", gap: 6, marginBottom: 10 }}>
            <select className="pnc-select pnc-select-sm" value={simProvider} onChange={(e) => setSimProvider(e.target.value)}>
              <option value="PINE_LABS">PINE_LABS</option>
              <option value="RAZORPAY_POS">RAZORPAY_POS</option>
              <option value="PAYTM_EDC">PAYTM_EDC</option>
              <option value="STRIPE_TERMINAL">STRIPE_TERMINAL</option>
            </select>
            <input className="pnc-input pnc-input-sm pnc-mono" value={simTxnId} onChange={(e) => setSimTxnId(e.target.value)} placeholder="Optional Txn UUID" />
            <input className="pnc-input pnc-input-sm" type="number" value={simAmountRupees} onChange={(e) => setSimAmountRupees(e.target.value)} placeholder="₹" />
            <button type="submit" className="pnc-btn pnc-btn-sm pnc-btn-accent">Simulate</button>
          </form>
          <small style={{ color: "var(--pnc-text-muted)" }}>
            Recent verified payment gateway events recorded in replay-guarded `payment_webhook_events`: {webhooks.length}
          </small>
        </section>

        <section className="pnc-card">
          <h3 style={{ marginTop: 0 }}>Encrypted Outlet Backups (AES-256-GCM)</h3>
          <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", gap: 8, marginBottom: 10 }}>
            <small className="pnc-mono" style={{ color: "var(--pnc-text-muted)", wordBreak: "break-all" }}>{backupDir || "Local backups directory"}</small>
            <button type="button" className="pnc-btn pnc-btn-sm pnc-btn-emerald" onClick={() => void handleCreateBackup()}>+ Create Encrypted Snapshot</button>
          </div>
          {backups.length === 0 ? (
            <small style={{ color: "var(--pnc-text-muted)" }}>No `.pncbak` snapshots yet. Create one above anytime.</small>
          ) : (
            <div style={{ display: "grid", gap: 6 }}>
              {backups.slice(0, 4).map((b) => (
                <div key={b.fileName} style={{ display: "flex", justifyContent: "space-between", fontSize: 12, padding: 6, background: "var(--pnc-surface-low)", borderRadius: 6 }}>
                  <span className="pnc-mono">{b.fileName}</span>
                  <span>{(b.sizeBytes / 1024).toFixed(1)} KB</span>
                </div>
              ))}
            </div>
          )}
        </section>
      </div>

      <div className="pnc-grid-2">
        <section className="pnc-card">
          <h3 style={{ marginTop: 0 }}>Staged Legacy CSV Importer &amp; Rollback</h3>
          <div style={{ display: "flex", gap: 8, marginBottom: 8 }}>
            <select className="pnc-select pnc-select-sm" value={importDomain} onChange={(e) => setImportDomain(e.target.value)}>
              <option value="Stock">Stock Ingredients</option>
              <option value="Customers">Customers &amp; Points</option>
              <option value="OpeningKhataBalances">Opening Khata Balances</option>
              <option value="Employees">Employees</option>
              <option value="Suppliers">Suppliers</option>
            </select>
            <button type="button" className="pnc-btn pnc-btn-sm" onClick={() => void handleDryRunImport()}>1. Dry Run</button>
            <button type="button" className="pnc-btn pnc-btn-sm pnc-btn-primary" disabled={!stagedBatchId} onClick={() => void handleCommitImport()}>2. Commit</button>
            <button type="button" className="pnc-btn pnc-btn-sm pnc-btn-danger" disabled={!stagedBatchId} onClick={() => void handleRollbackImport()}>Rollback</button>
          </div>
          <textarea className="pnc-textarea" value={importCsv} onChange={(e) => setImportCsv(e.target.value)} />
        </section>

        <section className="pnc-card">
          <h3 style={{ marginTop: 0 }}>Commissary Indents, Direct Web Orders &amp; WhatsApp ({directOrders.length} Web / {waLogs.length} WA)</h3>
          <form
            onSubmit={async (e) => {
              e.preventDefault();
              const r = await fetch("/api/local-pos/commissary/indents", {
                method: "POST",
                headers,
                body: JSON.stringify({ itemName: indentItem, requestedQty: Number(indentQty || "10") })
              });
              if (r.ok) { setMsg(`Submitted Central Kitchen Indent: ${indentQty}x ${indentItem}`); await refreshAll(); }
            }}
            style={{ display: "flex", gap: 6, marginBottom: 10, flexWrap: "wrap" }}
          >
            <input className="pnc-input pnc-input-sm" style={{ flex: 1 }} value={indentItem} onChange={(e) => setIndentItem(e.target.value)} required />
            <input className="pnc-input pnc-input-sm" style={{ width: 80 }} type="number" value={indentQty} onChange={(e) => setIndentQty(e.target.value)} required />
            <button type="submit" className="pnc-btn pnc-btn-sm pnc-btn-primary">+ Submit Indent ({indents.length})</button>
          </form>

          <div style={{ display: "flex", gap: 6, marginBottom: 10 }}>
            <input className="pnc-input pnc-input-sm" value={waPhone} onChange={(e) => setWaPhone(e.target.value)} placeholder="+91..." />
            <button
              type="button"
              className="pnc-btn pnc-btn-sm pnc-btn-emerald"
              onClick={async () => {
                const r = await fetch("/api/local-pos/whatsapp/dispatch", {
                  method: "POST",
                  headers,
                  body: JSON.stringify({ triggerType: "DIGITAL_RECEIPT", recipientPhone: waPhone, messageBody: "Thank you for dining with PINNACLE!" })
                });
                const d = await r.json().catch(() => ({}));
                if (r.ok) { setMsg(`WhatsApp dispatched cleanly (${d.status ?? "SENT"})`); await refreshAll(); }
                else setErr(d.message || d.code || "WhatsApp blocked (check customer DIGITAL_RECEIPT opt-in).");
              }}
            >
              Send Opt-In WA Test
            </button>
          </div>

          {directOrders.slice(0, 3).map((d) => (
            <div key={d.orderNumber} style={{ fontSize: 12, padding: 6, background: "var(--pnc-surface-low)", borderRadius: 6, marginBottom: 4 }}>
              <strong className="pnc-mono">{d.orderNumber}</strong> &bull; {d.fulfillmentMode} ({d.riderProvider}) &bull; {formatRsFromMinor(d.grandTotalMinor)}
            </div>
          ))}
        </section>
      </div>
    </div>
  );
}

