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

import { useState, type ChangeEvent, type FormEvent } from "react";
import {
  formatMoneyMajor,
  type BulkUploadBatchSummary,
  type BulkUploadPreviewResponse,
  type LocalLicenseStatus,
  type OutletMenuItem,
  type OutletMenuSnapshotResponse
} from "./types";

interface EditableRowDraft {
  name: string;
  category: string;
  priceMajor: string;
  taxPercent: string;
  dietaryTag: string;
  kitchenStation: string;
  is86Available: boolean;
}

const PIN_STORAGE_KEY = "pinnacle_owner_menu_pin";

export function MenuStudioView({ license }: { license?: LocalLicenseStatus | null }) {
  const [ownerPin, setOwnerPin] = useState<string>(() => sessionStorage.getItem(PIN_STORAGE_KEY) ?? "");
  const [pinInput, setPinInput] = useState<string>("");
  const [unlocked, setUnlocked] = useState<boolean>(false);

  const [statusMsg, setStatusMsg] = useState<string>("");
  const [errorMsg, setErrorMsg] = useState<string>("");

  const [items, setItems] = useState<OutletMenuItem[]>([]);
  const [categories, setCategories] = useState<string[]>([]);
  const [batches, setBatches] = useState<BulkUploadBatchSummary[]>([]);

  const [searchText, setSearchText] = useState<string>("");
  const [filterCategory, setFilterCategory] = useState<string>("ALL");
  const [selectedIds, setSelectedIds] = useState<Record<string, boolean>>({});

  const [uploadCsvText, setUploadCsvText] = useState<string>("");
  const [previewResult, setPreviewResult] = useState<BulkUploadPreviewResponse | null>(null);

  const [bulkPricePct, setBulkPricePct] = useState<string>("");
  const [bulkPriceMajorDelta, setBulkPriceMajorDelta] = useState<string>("");
  const [bulkSetCategory, setBulkSetCategory] = useState<string>("");
  const [bulkSetDietary, setBulkSetDietary] = useState<string>("");
  const [bulkSetStation, setBulkSetStation] = useState<string>("");

  const [inlineEditMode, setInlineEditMode] = useState<boolean>(false);
  const [drafts, setDrafts] = useState<Record<string, EditableRowDraft>>({});

  const [removeSkuText, setRemoveSkuText] = useState<string>("");
  const [showRemoveBySkuPanel, setShowRemoveBySkuPanel] = useState<boolean>(false);
  const [clearConfirmText, setClearConfirmText] = useState<string>("");
  const [showDangerClear, setShowDangerClear] = useState<boolean>(false);

  const isRevoked = license?.licenseStatus === "REVOKED";

  async function apiCall<T>(path: string, init?: RequestInit, activePin = ownerPin): Promise<T> {
    const resp = await fetch(path, {
      ...init,
      headers: {
        "Content-Type": "application/json",
        "X-Owner-Pin": activePin,
        ...(init?.headers ?? {})
      }
    });
    if (!resp.ok) {
      const txt = await resp.text();
      throw new Error(txt || `HTTP ${resp.status}`);
    }
    return (await resp.json()) as T;
  }

  async function loadCatalog(activePin = ownerPin) {
    const snap = await apiCall<OutletMenuSnapshotResponse>("/api/outlet/menu", undefined, activePin);
    setItems(snap.items);
    setCategories(snap.categories);
    setBatches(snap.batches);

    const nextDrafts: Record<string, EditableRowDraft> = {};
    for (const it of snap.items) {
      nextDrafts[it.itemId] = {
        name: it.name,
        category: it.category,
        priceMajor: formatMoneyMajor(it.unitPriceMinor),
        taxPercent: (it.taxRateBps / 100).toString(),
        dietaryTag: it.dietaryTag,
        kitchenStation: it.kitchenStation,
        is86Available: it.is86Available
      };
    }
    setDrafts(nextDrafts);
  }

  async function handleUnlock(e: FormEvent) {
    e.preventDefault();
    setErrorMsg("");
    setStatusMsg("");
    try {
      await apiCall<{ authorized: boolean }>(
        "/api/outlet/menu/auth-check",
        { method: "POST", body: JSON.stringify({ pin: pinInput.trim() }) },
        pinInput.trim()
      );
      sessionStorage.setItem(PIN_STORAGE_KEY, pinInput.trim());
      setOwnerPin(pinInput.trim());
      setUnlocked(true);
      await loadCatalog(pinInput.trim());
      setStatusMsg("Owner Menu Studio unlocked.");
    } catch {
      setErrorMsg("Incorrect Owner Menu PIN. Check your START_HERE_AND_CREDENTIALS.md guide.");
    }
  }

  async function handleDownloadFile(path: string, fallbackName: string) {
    setErrorMsg("");
    try {
      const resp = await fetch(path, { headers: { "X-Owner-Pin": ownerPin } });
      if (!resp.ok) throw new Error(`Download failed (HTTP ${resp.status})`);
      const blob = await resp.blob();
      const url = URL.createObjectURL(blob);
      const a = document.createElement("a");
      a.href = url;
      a.download = fallbackName;
      document.body.appendChild(a);
      a.click();
      a.remove();
      URL.revokeObjectURL(url);
      setStatusMsg(`Downloaded ${fallbackName}`);
    } catch (err) {
      setErrorMsg(err instanceof Error ? err.message : "Download failed.");
    }
  }

  function handleCsvFileSelected(e: ChangeEvent<HTMLInputElement>) {
    const file = e.target.files?.[0];
    if (!file) return;
    const reader = new FileReader();
    reader.onload = () => {
      setUploadCsvText(String(reader.result ?? ""));
      setPreviewResult(null);
      setStatusMsg(`Loaded "${file.name}" (${file.size} bytes). Click "Step A: Preview Changes".`);
    };
    reader.readAsText(file);
  }

  function handleRemovalCsvSelected(e: ChangeEvent<HTMLInputElement>) {
    const file = e.target.files?.[0];
    if (!file) return;
    const reader = new FileReader();
    reader.onload = () => {
      setRemoveSkuText(String(reader.result ?? ""));
      setStatusMsg(`Loaded removal list "${file.name}".`);
    };
    reader.readAsText(file);
  }

  async function handlePreviewUpload() {
    setErrorMsg("");
    setStatusMsg("");
    try {
      const resp = await fetch("/api/outlet/menu/bulk-upload/preview", {
        method: "POST",
        headers: { "Content-Type": "application/json", "X-Owner-Pin": ownerPin },
        body: JSON.stringify({ csvContent: uploadCsvText })
      });
      const data = (await resp.json()) as BulkUploadPreviewResponse;
      if (!resp.ok && !data.previewRows) throw new Error((data as unknown as { message?: string }).message || "Preview blocked.");
      setPreviewResult(data);
      if (data.canCommit) {
        setStatusMsg(`Preview ready: ${data.toInsertCount} new item(s), ${data.toUpdateCount} update(s).`);
      } else {
        setErrorMsg(`Found ${data.errors.length} issue(s) in your CSV. Review below.`);
      }
    } catch (err) {
      setErrorMsg(err instanceof Error ? err.message : "Preview failed.");
    }
  }

  async function handleCommitUpload() {
    setErrorMsg("");
    setStatusMsg("");
    try {
      const res = await apiCall<{ committed: boolean; insertedCount: number; updatedCount: number; totalMenuItems: number }>(
        "/api/outlet/menu/bulk-upload/commit",
        { method: "POST", body: JSON.stringify({ csvContent: uploadCsvText }) }
      );
      setPreviewResult(null);
      setUploadCsvText("");
      await loadCatalog();
      setStatusMsg(`Saved! +${res.insertedCount} new, ~${res.updatedCount} updated. Total items: ${res.totalMenuItems}.`);
    } catch (err) {
      setErrorMsg(err instanceof Error ? err.message : "Upload failed.");
    }
  }

  async function handleUndoBatch(batchId: string) {
    setErrorMsg("");
    try {
      const res = await apiCall<{ affectedCount: number; totalMenuItems: number }>(
        `/api/outlet/menu/batches/${batchId}/undo`,
        { method: "POST" }
      );
      await loadCatalog();
      setStatusMsg(`Undid upload batch (${res.affectedCount} item(s) restored).`);
    } catch (err) {
      setErrorMsg(err instanceof Error ? err.message : "Undo failed.");
    }
  }

  const visibleItems = items.filter((item) => {
    const matchesCat = filterCategory === "ALL" || item.category.toLowerCase() === filterCategory.toLowerCase();
    const q = searchText.trim().toLowerCase();
    const matchesQuery =
      !q ||
      item.name.toLowerCase().includes(q) ||
      item.sku.toLowerCase().includes(q) ||
      item.category.toLowerCase().includes(q);
    return matchesCat && matchesQuery;
  });

  const selectedItemIds = Object.entries(selectedIds)
    .filter(([, checked]) => checked)
    .map(([id]) => id);

  function toggleSelectAllVisible() {
    const allChecked = visibleItems.length > 0 && visibleItems.every((i) => selectedIds[i.itemId]);
    const next = { ...selectedIds };
    for (const it of visibleItems) {
      next[it.itemId] = !allChecked;
    }
    setSelectedIds(next);
  }

  function updateDraft(itemId: string, patch: Partial<EditableRowDraft>) {
    setDrafts((prev) => {
      const existing = prev[itemId];
      if (!existing) return prev;
      return { ...prev, [itemId]: { ...existing, ...patch } };
    });
  }

  async function handleApplySelectedBulkAction(explicitAvailability?: boolean) {
    if (selectedItemIds.length === 0) {
      setErrorMsg("Select rows using checkboxes first.");
      return;
    }
    setErrorMsg("");
    try {
      const pct = bulkPricePct.trim() ? Number(bulkPricePct.trim()) : null;
      const majorDelta = bulkPriceMajorDelta.trim() ? Math.round(Number(bulkPriceMajorDelta.trim()) * 100) : null;
      const res = await apiCall<{ affectedCount: number }>("/api/outlet/menu/bulk-edit", {
        method: "POST",
        body: JSON.stringify({
          targetItemIds: selectedItemIds,
          priceAdjustPercent: pct !== null && !Number.isNaN(pct) ? pct : null,
          priceAdjustMinor: majorDelta !== null && !Number.isNaN(majorDelta) ? majorDelta : null,
          setCategory: bulkSetCategory.trim() || null,
          setDietaryTag: bulkSetDietary.trim() || null,
          setKitchenStation: bulkSetStation.trim() || null,
          setIsAvailable: explicitAvailability ?? null
        })
      });
      await loadCatalog();
      setBulkPricePct("");
      setBulkPriceMajorDelta("");
      setBulkSetCategory("");
      setBulkSetDietary("");
      setBulkSetStation("");
      setStatusMsg(`Updated ${res.affectedCount} selected menu item(s).`);
    } catch (err) {
      setErrorMsg(err instanceof Error ? err.message : "Bulk update failed.");
    }
  }

  async function handleSaveInlineEdits() {
    setErrorMsg("");
    try {
      const patches = items.map((it) => {
        const d = drafts[it.itemId];
        const parsedMajor = Number(d?.priceMajor ?? formatMoneyMajor(it.unitPriceMinor));
        const parsedTax = Number(d?.taxPercent ?? "5");
        return {
          itemId: it.itemId,
          sku: it.sku,
          name: d?.name ?? it.name,
          category: d?.category ?? it.category,
          unitPriceMinor: Number.isNaN(parsedMajor) ? it.unitPriceMinor : Math.max(0, Math.round(parsedMajor * 100)),
          taxRateBps: Number.isNaN(parsedTax) ? it.taxRateBps : Math.max(0, Math.round(parsedTax * 100)),
          dietaryTag: d?.dietaryTag ?? it.dietaryTag,
          kitchenStation: d?.kitchenStation ?? it.kitchenStation,
          is86Available: d?.is86Available ?? it.is86Available
        };
      });
      const res = await apiCall<{ affectedCount: number }>("/api/outlet/menu/bulk-edit", {
        method: "POST",
        body: JSON.stringify({ itemPatches: patches })
      });
      await loadCatalog();
      setInlineEditMode(false);
      setStatusMsg(`Saved spreadsheet edits across ${res.affectedCount} item(s).`);
    } catch (err) {
      setErrorMsg(err instanceof Error ? err.message : "Failed saving edits.");
    }
  }

  async function handleRemoveSelected() {
    if (selectedItemIds.length === 0) return;
    if (!window.confirm(`Remove ${selectedItemIds.length} selected menu item(s)?`)) return;
    setErrorMsg("");
    try {
      const res = await apiCall<{ affectedCount: number; totalMenuItems: number }>("/api/outlet/menu/bulk-remove", {
        method: "POST",
        body: JSON.stringify({ itemIds: selectedItemIds })
      });
      setSelectedIds({});
      await loadCatalog();
      setStatusMsg(`Removed ${res.affectedCount} item(s). Remaining: ${res.totalMenuItems}.`);
    } catch (err) {
      setErrorMsg(err instanceof Error ? err.message : "Removal failed.");
    }
  }

  async function handleRemoveBySkuList() {
    if (!removeSkuText.trim()) return;
    if (!window.confirm("Remove all menu items matching these SKUs?")) return;
    setErrorMsg("");
    try {
      const res = await apiCall<{ affectedCount: number; totalMenuItems: number }>("/api/outlet/menu/bulk-remove", {
        method: "POST",
        body: JSON.stringify({ skuListText: removeSkuText })
      });
      setRemoveSkuText("");
      setShowRemoveBySkuPanel(false);
      await loadCatalog();
      setStatusMsg(`Removed ${res.affectedCount} item(s). Remaining: ${res.totalMenuItems}.`);
    } catch (err) {
      setErrorMsg(err instanceof Error ? err.message : "SKU removal failed.");
    }
  }

  async function handleClearAllMenu() {
    setErrorMsg("");
    try {
      const res = await apiCall<{ affectedCount: number }>("/api/outlet/menu/bulk-remove", {
        method: "POST",
        body: JSON.stringify({ clearAll: true, confirmPhrase: clearConfirmText.trim() })
      });
      setClearConfirmText("");
      setShowDangerClear(false);
      setSelectedIds({});
      await loadCatalog();
      setStatusMsg(`Cleared ${res.affectedCount} item(s).`);
    } catch {
      setErrorMsg('Type "DELETE_ALL_MENU" exactly to confirm wiping the menu.');
    }
  }

  if (!unlocked) {
    return (
      <section className="pnc-card pnc-animate-in" style={{ maxWidth: 460, margin: "32px auto" }}>
        <span className="pnc-badge pnc-badge-accent">RESTAURANT OWNER MENU STUDIO</span>
        <h2 style={{ marginTop: 12, marginBottom: 6 }}>Unlock Bulk Menu Studio</h2>
        <p style={{ fontSize: 13.5, color: "var(--pnc-text-muted)", lineHeight: 1.55, marginTop: 0 }}>
          Enter your Owner Menu PIN to bulk upload, download Excel CSVs, batch-edit prices, or remove items.
        </p>
        {errorMsg && <div className="pnc-toast pnc-toast-danger">{errorMsg}</div>}
        <form onSubmit={handleUnlock} style={{ display: "grid", gap: 10 }}>
          <input className="pnc-input" type="password" placeholder="Enter Owner Menu PIN" value={pinInput} onChange={(e) => setPinInput(e.target.value)} required />
          <button type="submit" className="pnc-btn pnc-btn-accent">Unlock Menu Studio</button>
        </form>
      </section>
    );
  }

  return (
    <div className="pnc-animate-in">
      {statusMsg && <div className="pnc-toast">{statusMsg}</div>}
      {errorMsg && <div className="pnc-toast pnc-toast-danger">{errorMsg}</div>}

      {/* 1. Bulk Menu Download */}
      <section className="pnc-card pnc-card-interactive">
        <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", flexWrap: "wrap", gap: 12 }}>
          <div>
            <h2 style={{ margin: 0, fontSize: 18 }}>1. Bulk Menu Download (Excel CSV &amp; JSON Backup)</h2>
            <p style={{ margin: "4px 0 0 0", fontSize: 13, color: "var(--pnc-text-muted)" }}>
              Export your menu to edit in Microsoft Excel or Google Sheets. Total menu items: <strong>{items.length}</strong>
            </p>
          </div>
          <div style={{ display: "flex", gap: 8, flexWrap: "wrap" }}>
            <button type="button" className="pnc-btn pnc-btn-accent" onClick={() => void handleDownloadFile("/api/outlet/menu/download.csv", "pinnacle-menu.csv")}>
              Download Full Menu (.csv)
            </button>
            {selectedItemIds.length > 0 && (
              <button
                type="button"
                className="pnc-btn"
                onClick={() => {
                  const skus = items.filter((i) => selectedIds[i.itemId]).map((i) => encodeURIComponent(i.sku)).join(",");
                  void handleDownloadFile(`/api/outlet/menu/download.csv?skus=${skus}`, "pinnacle-menu-selected.csv");
                }}
              >
                Download Selected ({selectedItemIds.length})
              </button>
            )}
            <a href="/api/outlet/menu/template.csv" download="pinnacle-menu-template.csv" className="pnc-btn">
              Sample Excel Template
            </a>
            <button type="button" className="pnc-btn" onClick={() => void handleDownloadFile("/api/outlet/menu/download.json", "pinnacle-menu-backup.json")}>
              JSON Backup
            </button>
          </div>
        </div>
      </section>

      {/* 2. Bulk Menu Upload */}
      <section className="pnc-card">
        <h2 style={{ marginTop: 0, fontSize: 18 }}>2. Bulk Menu Upload (Add New Items or Update Prices by SKU)</h2>
        {isRevoked ? (
          <div className="pnc-toast pnc-toast-danger">
            Upload &amp; Edit locked while license is REVOKED by PINNACLE Admin (CSV Download remains available for data safety).
          </div>
        ) : (
          <>
            <div style={{ display: "flex", gap: 10, alignItems: "center", flexWrap: "wrap", marginBottom: 10 }}>
              <input type="file" accept=".csv,.tsv,.txt" onChange={handleCsvFileSelected} style={{ fontSize: 13 }} />
              <button type="button" className="pnc-btn" onClick={() => void handlePreviewUpload()} disabled={!uploadCsvText.trim()}>
                Step A: Preview Changes
              </button>
              <button type="button" className="pnc-btn pnc-btn-accent" onClick={() => void handleCommitUpload()} disabled={!previewResult?.canCommit}>
                Step B: Confirm &amp; Upload
              </button>
            </div>

            <textarea
              className="pnc-textarea"
              rows={4}
              placeholder={"sku,name,category,price_major,tax_rate_percent,dietary_tag,allergens,kitchen_station,is_available\nPAN-01,Smoked Paneer Tikka,Starters,345.00,5,VEG,CONTAINS_DAIRY,Tandoor,true"}
              value={uploadCsvText}
              onChange={(e) => {
                setUploadCsvText(e.target.value);
                setPreviewResult(null);
              }}
              style={{ fontFamily: "monospace" }}
            />
          </>
        )}

        {previewResult && (
          <div style={{ marginTop: 12, padding: 14, borderRadius: 12, background: "var(--pnc-surface-muted)", border: "1px solid var(--pnc-border)" }}>
            <div style={{ fontSize: 13, fontWeight: 700, marginBottom: 6 }}>
              Dry-Run Preview: {previewResult.toInsertCount} New | {previewResult.toUpdateCount} Update | {previewResult.errors.length} Errors
            </div>
            {previewResult.errors.map((err, idx) => (
              <div key={idx} style={{ color: "var(--pnc-danger)", fontSize: 12 }}>
                Line {err.lineNumber} ({err.errorCode}): {err.detail}
              </div>
            ))}
            {previewResult.previewRows.length > 0 && (
              <div style={{ maxHeight: 180, overflowY: "auto", marginTop: 8 }}>
                <table className="pnc-table">
                  <thead>
                    <tr><th>SKU</th><th>Name</th><th>Category</th><th>Price</th><th>Diet</th><th>Stock</th></tr>
                  </thead>
                  <tbody>
                    {previewResult.previewRows.map((r) => (
                      <tr key={r.sku}>
                        <td>{r.sku}</td>
                        <td>{r.name}</td>
                        <td>{r.category}</td>
                        <td>{formatMoneyMajor(r.priceMinor)}</td>
                        <td>{r.dietaryTag}</td>
                        <td>{r.isAvailable ? "In Stock" : "86 / Out"}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
          </div>
        )}

        {batches.filter((b) => b.canUndo).length > 0 && (
          <div style={{ marginTop: 12, fontSize: 12.5, color: "var(--pnc-text-secondary)", display: "flex", gap: 10, flexWrap: "wrap", alignItems: "center" }}>
            <strong>Recent Uploads:</strong>
            {batches.filter((b) => b.canUndo).slice(0, 3).map((b) => (
              <button
                key={b.importBatchId}
                type="button"
                className="pnc-btn"
                style={{ padding: "5px 10px", fontSize: 12 }}
                onClick={() => void handleUndoBatch(b.importBatchId)}
                disabled={isRevoked}
              >
                Undo +{b.insertedCount}/~{b.updatedCount}
              </button>
            ))}
          </div>
        )}
      </section>

      {/* 3. Bulk Menu Edit & Remove */}
      <section className="pnc-card">
        <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", flexWrap: "wrap", gap: 10, marginBottom: 14 }}>
          <h2 style={{ margin: 0, fontSize: 18 }}>3. Bulk Menu Edit &amp; Bulk Remove ({visibleItems.length} shown)</h2>
          <div style={{ display: "flex", gap: 8, flexWrap: "wrap" }}>
            <button
              type="button"
              className={`pnc-btn ${inlineEditMode ? "pnc-btn-accent" : ""}`}
              onClick={() => setInlineEditMode(!inlineEditMode)}
              disabled={isRevoked}
            >
              {inlineEditMode ? "Cancel Spreadsheet Mode" : "Edit Multiple Rows"}
            </button>
            {inlineEditMode && (
              <button type="button" className="pnc-btn pnc-btn-accent" onClick={() => void handleSaveInlineEdits()} disabled={isRevoked}>
                Save All Edits
              </button>
            )}
            <button type="button" className="pnc-btn" onClick={() => setShowRemoveBySkuPanel(!showRemoveBySkuPanel)} disabled={isRevoked}>
              Remove by SKU / CSV
            </button>
            <button type="button" className="pnc-btn pnc-btn-danger" onClick={() => setShowDangerClear(!showDangerClear)} disabled={isRevoked}>
              Remove Entire Menu
            </button>
          </div>
        </div>

        {showRemoveBySkuPanel && !isRevoked && (
          <div className="pnc-toast pnc-toast-danger" style={{ display: "grid", gap: 8 }}>
            <div>Upload a CSV with a <code>sku</code> column or paste SKUs to remove:</div>
            <input type="file" accept=".csv,.tsv,.txt" onChange={handleRemovalCsvSelected} />
            <textarea className="pnc-textarea" rows={3} value={removeSkuText} onChange={(e) => setRemoveSkuText(e.target.value)} placeholder="PAN-01, BIR-02" />
            <button type="button" className="pnc-btn pnc-btn-danger" onClick={() => void handleRemoveBySkuList()}>
              Delete Listed SKUs
            </button>
          </div>
        )}

        {showDangerClear && !isRevoked && (
          <div className="pnc-toast pnc-toast-danger" style={{ display: "flex", gap: 10, flexWrap: "wrap", alignItems: "center" }}>
            <span>Type <strong>DELETE_ALL_MENU</strong> to clear all {items.length} items:</span>
            <input className="pnc-input" style={{ maxWidth: 220 }} value={clearConfirmText} onChange={(e) => setClearConfirmText(e.target.value)} placeholder="DELETE_ALL_MENU" />
            <button type="button" className="pnc-btn pnc-btn-danger" onClick={() => void handleClearAllMenu()}>
              Confirm Wipe
            </button>
          </div>
        )}

        <div style={{ display: "flex", gap: 10, flexWrap: "wrap", marginBottom: 14 }}>
          <input className="pnc-input" style={{ maxWidth: 280 }} placeholder="Search dish name, SKU, category..." value={searchText} onChange={(e) => setSearchText(e.target.value)} />
          <select className="pnc-select" style={{ maxWidth: 200 }} value={filterCategory} onChange={(e) => setFilterCategory(e.target.value)}>
            <option value="ALL">All Categories</option>
            {categories.map((c) => <option key={c} value={c}>{c}</option>)}
          </select>
        </div>

        {selectedItemIds.length > 0 && !isRevoked && (
          <div style={{ padding: 14, marginBottom: 14, borderRadius: 12, background: "var(--pnc-accent-soft)", border: "1px solid var(--pnc-border-strong)", display: "grid", gap: 10 }}>
            <div style={{ fontSize: 13, fontWeight: 700 }}>Batch Changes for {selectedItemIds.length} Selected Item(s):</div>
            <div style={{ display: "flex", gap: 8, flexWrap: "wrap" }}>
              <input className="pnc-input" style={{ maxWidth: 155 }} placeholder="Price % (e.g. 10)" value={bulkPricePct} onChange={(e) => setBulkPricePct(e.target.value)} />
              <input className="pnc-input" style={{ maxWidth: 165 }} placeholder="Price +/- Amount" value={bulkPriceMajorDelta} onChange={(e) => setBulkPriceMajorDelta(e.target.value)} />
              <input className="pnc-input" style={{ maxWidth: 145 }} placeholder="Set Category" value={bulkSetCategory} onChange={(e) => setBulkSetCategory(e.target.value)} />
              <select className="pnc-select" style={{ maxWidth: 135 }} value={bulkSetDietary} onChange={(e) => setBulkSetDietary(e.target.value)}>
                <option value="">Keep Diet</option>
                <option value="VEG">VEG</option>
                <option value="NON_VEG">NON_VEG</option>
                <option value="VEGAN">VEGAN</option>
                <option value="EGG">EGG</option>
              </select>
              <input className="pnc-input" style={{ maxWidth: 145 }} placeholder="Set Station" value={bulkSetStation} onChange={(e) => setBulkSetStation(e.target.value)} />
              <button type="button" className="pnc-btn pnc-btn-accent" onClick={() => void handleApplySelectedBulkAction()}>Apply</button>
              <button type="button" className="pnc-btn" onClick={() => void handleApplySelectedBulkAction(true)}>In Stock</button>
              <button type="button" className="pnc-btn" onClick={() => void handleApplySelectedBulkAction(false)}>Out (86)</button>
              <button type="button" className="pnc-btn pnc-btn-danger" onClick={() => void handleRemoveSelected()}>Remove Selected</button>
            </div>
          </div>
        )}

        <div style={{ overflowX: "auto" }}>
          <table className="pnc-table">
            <thead>
              <tr>
                <th><input type="checkbox" checked={visibleItems.length > 0 && visibleItems.every((i) => selectedIds[i.itemId])} onChange={toggleSelectAllVisible} /></th>
                <th>SKU</th>
                <th>Dish Name</th>
                <th>Category</th>
                <th>Price</th>
                <th>Tax</th>
                <th>Diet</th>
                <th>Station</th>
                <th>Status</th>
              </tr>
            </thead>
            <tbody>
              {visibleItems.map((item) => {
                const draft = drafts[item.itemId];
                return (
                  <tr key={item.itemId}>
                    <td>
                      <input type="checkbox" checked={Boolean(selectedIds[item.itemId])} onChange={(e) => setSelectedIds({ ...selectedIds, [item.itemId]: e.target.checked })} />
                    </td>
                    <td style={{ fontFamily: "monospace", fontWeight: 700 }}>{item.sku}</td>
                    <td>
                      {inlineEditMode && draft ? (
                        <input className="pnc-input" style={{ minWidth: 150, padding: "5px 8px" }} value={draft.name} onChange={(e) => updateDraft(item.itemId, { name: e.target.value })} />
                      ) : item.name}
                    </td>
                    <td>
                      {inlineEditMode && draft ? (
                        <input className="pnc-input" style={{ minWidth: 100, padding: "5px 8px" }} value={draft.category} onChange={(e) => updateDraft(item.itemId, { category: e.target.value })} />
                      ) : item.category}
                    </td>
                    <td>
                      {inlineEditMode && draft ? (
                        <input className="pnc-input" style={{ maxWidth: 85, padding: "5px 8px" }} value={draft.priceMajor} onChange={(e) => updateDraft(item.itemId, { priceMajor: e.target.value })} />
                      ) : formatMoneyMajor(item.unitPriceMinor)}
                    </td>
                    <td>
                      {inlineEditMode && draft ? (
                        <input className="pnc-input" style={{ maxWidth: 65, padding: "5px 8px" }} value={draft.taxPercent} onChange={(e) => updateDraft(item.itemId, { taxPercent: e.target.value })} />
                      ) : `${(item.taxRateBps / 100).toFixed(0)}%`}
                    </td>
                    <td>
                      {inlineEditMode && draft ? (
                        <select className="pnc-select" style={{ padding: "5px 8px" }} value={draft.dietaryTag} onChange={(e) => updateDraft(item.itemId, { dietaryTag: e.target.value })}>
                          <option value="VEG">VEG</option>
                          <option value="NON_VEG">NON_VEG</option>
                          <option value="VEGAN">VEGAN</option>
                          <option value="EGG">EGG</option>
                        </select>
                      ) : item.dietaryTag}
                    </td>
                    <td>
                      {inlineEditMode && draft ? (
                        <input className="pnc-input" style={{ maxWidth: 105, padding: "5px 8px" }} value={draft.kitchenStation} onChange={(e) => updateDraft(item.itemId, { kitchenStation: e.target.value })} />
                      ) : item.kitchenStation}
                    </td>
                    <td>
                      {inlineEditMode && draft ? (
                        <input type="checkbox" checked={draft.is86Available} onChange={(e) => updateDraft(item.itemId, { is86Available: e.target.checked })} />
                      ) : (
                        <span className={`pnc-badge ${item.is86Available ? "pnc-badge-active" : "pnc-badge-revoked"}`}>
                          {item.is86Available ? "Available" : "Out (86)"}
                        </span>
                      )}
                    </td>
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
