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
  STUDIO_STYLES,
  type BulkUploadBatchSummary,
  type BulkUploadPreviewResponse,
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

export function MenuStudioView() {
  const [ownerPin, setOwnerPin] = useState<string>(() => sessionStorage.getItem(PIN_STORAGE_KEY) ?? "");
  const [pinInput, setPinInput] = useState<string>("");
  const [unlocked, setUnlocked] = useState<boolean>(false);

  const [statusMsg, setStatusMsg] = useState<string>("");
  const [errorMsg, setErrorMsg] = useState<string>("");

  const [items, setItems] = useState<OutletMenuItem[]>([]);
  const [categories, setCategories] = useState<string[]>([]);
  const [batches, setBatches] = useState<BulkUploadBatchSummary[]>([]);

  // Filtering & selection state
  const [searchText, setSearchText] = useState<string>("");
  const [filterCategory, setFilterCategory] = useState<string>("ALL");
  const [selectedIds, setSelectedIds] = useState<Record<string, boolean>>({});

  // Bulk Upload state
  const [uploadCsvText, setUploadCsvText] = useState<string>("");
  const [previewResult, setPreviewResult] = useState<BulkUploadPreviewResponse | null>(null);

  // Bulk Action bar state (for selected items)
  const [bulkPricePct, setBulkPricePct] = useState<string>("");
  const [bulkPriceMajorDelta, setBulkPriceMajorDelta] = useState<string>("");
  const [bulkSetCategory, setBulkSetCategory] = useState<string>("");
  const [bulkSetDietary, setBulkSetDietary] = useState<string>("");
  const [bulkSetStation, setBulkSetStation] = useState<string>("");

  // Spreadsheet inline edit mode state
  const [inlineEditMode, setInlineEditMode] = useState<boolean>(false);
  const [drafts, setDrafts] = useState<Record<string, EditableRowDraft>>({});

  // Bulk Remove by SKU list / Clear All state
  const [removeSkuText, setRemoveSkuText] = useState<string>("");
  const [showRemoveBySkuPanel, setShowRemoveBySkuPanel] = useState<boolean>(false);
  const [clearConfirmText, setClearConfirmText] = useState<string>("");
  const [showDangerClear, setShowDangerClear] = useState<boolean>(false);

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
      setStatusMsg("Owner Menu Studio unlocked. You can upload, download, bulk edit, or remove menu items.");
    } catch {
      setErrorMsg("Incorrect Owner Menu PIN. Check your START_HERE_AND_CREDENTIALS.md file.");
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
      setStatusMsg(`Loaded "${file.name}" (${file.size} bytes). Click "Preview Upload" to check rows.`);
    };
    reader.readAsText(file);
  }

  function handleRemovalCsvSelected(e: ChangeEvent<HTMLInputElement>) {
    const file = e.target.files?.[0];
    if (!file) return;
    const reader = new FileReader();
    reader.onload = () => {
      setRemoveSkuText(String(reader.result ?? ""));
      setStatusMsg(`Loaded removal list "${file.name}". Click "Remove Listed SKUs" to delete them.`);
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
      setPreviewResult(data);
      if (data.canCommit) {
        setStatusMsg(`Preview ready: ${data.toInsertCount} new item(s) to add, ${data.toUpdateCount} existing item(s) to update.`);
      } else {
        setErrorMsg(`Found ${data.errors.length} problem(s) in your spreadsheet. Fix them before saving.`);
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
      setStatusMsg(`Saved! Added ${res.insertedCount} new item(s) and updated ${res.updatedCount} existing item(s). Total menu: ${res.totalMenuItems}.`);
    } catch (err) {
      setErrorMsg(err instanceof Error ? err.message : "Upload commit failed.");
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
      setStatusMsg(`Undid upload batch (${res.affectedCount} item(s) restored). Total menu: ${res.totalMenuItems}.`);
    } catch (err) {
      setErrorMsg(err instanceof Error ? err.message : "Could not undo upload batch.");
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
      setErrorMsg("Select one or more menu rows using the checkboxes first.");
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
      setStatusMsg(`Saved spreadsheet changes across ${res.affectedCount} menu item(s).`);
    } catch (err) {
      setErrorMsg(err instanceof Error ? err.message : "Failed to save table edits.");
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
      setStatusMsg(`Removed ${res.affectedCount} item(s). Remaining menu items: ${res.totalMenuItems}.`);
    } catch (err) {
      setErrorMsg(err instanceof Error ? err.message : "Failed to remove items.");
    }
  }

  async function handleRemoveBySkuList() {
    if (!removeSkuText.trim()) return;
    if (!window.confirm("Remove all menu items matching the pasted/uploaded SKUs?")) return;
    setErrorMsg("");
    try {
      const res = await apiCall<{ affectedCount: number; totalMenuItems: number }>("/api/outlet/menu/bulk-remove", {
        method: "POST",
        body: JSON.stringify({ skuListText: removeSkuText })
      });
      setRemoveSkuText("");
      setShowRemoveBySkuPanel(false);
      await loadCatalog();
      setStatusMsg(`Removed ${res.affectedCount} matching SKU item(s). Remaining: ${res.totalMenuItems}.`);
    } catch (err) {
      setErrorMsg(err instanceof Error ? err.message : "Bulk SKU removal failed.");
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
      setStatusMsg(`Cleared ${res.affectedCount} menu item(s). You can upload a fresh menu CSV anytime.`);
    } catch {
      setErrorMsg('Type "DELETE_ALL_MENU" exactly to confirm wiping the menu.');
    }
  }

  if (!unlocked) {
    return (
      <section style={{ ...STUDIO_STYLES.card, maxWidth: 460, margin: "28px auto" }}>
        <h2 style={{ marginTop: 0, color: "#D4AF37" }}>Owner Menu Studio Sign-In</h2>
        <p style={{ fontSize: 13, color: "#CBD5E1", lineHeight: 1.5 }}>
          Enter your Owner Menu PIN to bulk upload, download, edit, or remove menu items on this outlet.
          (Your PIN is saved in your setup guide: <code>START_HERE_AND_CREDENTIALS.md</code>).
        </p>
        {errorMsg && <p style={{ color: "#FCA5A5", fontSize: 13 }}>{errorMsg}</p>}
        <form onSubmit={handleUnlock} style={{ display: "grid", gap: 10 }}>
          <input
            type="password"
            placeholder="Enter Owner Menu PIN"
            value={pinInput}
            onChange={(e) => setPinInput(e.target.value)}
            required
            style={STUDIO_STYLES.input}
          />
          <button type="submit" style={STUDIO_STYLES.goldBtn}>Unlock Menu Studio</button>
        </form>
      </section>
    );
  }

  return (
    <div>
      {statusMsg && (
        <div style={{ padding: "10px 14px", marginBottom: 14, borderRadius: 8, background: "#052E16", border: "1px solid #22C55E", color: "#BBF7D0", fontSize: 13 }}>
          {statusMsg}
        </div>
      )}
      {errorMsg && (
        <div style={{ padding: "10px 14px", marginBottom: 14, borderRadius: 8, background: "#450A0A", border: "1px solid #EF4444", color: "#FECACA", fontSize: 13 }}>
          {errorMsg}
        </div>
      )}

      {/* 1. Bulk Menu Download Bar */}
      <section style={STUDIO_STYLES.card}>
        <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", flexWrap: "wrap", gap: 10 }}>
          <div>
            <h2 style={{ margin: 0, fontSize: 18, color: "#D4AF37" }}>1. Bulk Menu Download (Excel / CSV &amp; Backup)</h2>
            <p style={{ margin: "4px 0 0 0", fontSize: 13, color: "#94A3B8" }}>
              Download your full menu to edit in Microsoft Excel or Google Sheets, then re-upload below. Total items: <strong>{items.length}</strong>
            </p>
          </div>
          <div style={{ display: "flex", gap: 8, flexWrap: "wrap" }}>
            <button
              type="button"
              style={STUDIO_STYLES.goldBtn}
              onClick={() => handleDownloadFile("/api/outlet/menu/download.csv", "pinnacle-menu.csv")}
            >
              Download Full Menu (.csv)
            </button>
            {selectedItemIds.length > 0 && (
              <button
                type="button"
                style={STUDIO_STYLES.darkBtn}
                onClick={() => {
                  const skus = items.filter((i) => selectedIds[i.itemId]).map((i) => encodeURIComponent(i.sku)).join(",");
                  handleDownloadFile(`/api/outlet/menu/download.csv?skus=${skus}`, "pinnacle-menu-selected.csv");
                }}
              >
                Download Selected ({selectedItemIds.length}) (.csv)
              </button>
            )}
            <a
              href="/api/outlet/menu/template.csv"
              download="pinnacle-menu-template.csv"
              style={{ ...STUDIO_STYLES.darkBtn, textDecoration: "none", display: "inline-block" }}
            >
              Download Blank Excel Template (.csv)
            </a>
            <button
              type="button"
              style={STUDIO_STYLES.darkBtn}
              onClick={() => handleDownloadFile("/api/outlet/menu/download.json", "pinnacle-menu-backup.json")}
            >
              JSON Backup
            </button>
          </div>
        </div>
      </section>

      {/* 2. Bulk Menu Upload Bar */}
      <section style={STUDIO_STYLES.card}>
        <h2 style={{ marginTop: 0, fontSize: 18, color: "#D4AF37" }}>2. Bulk Menu Upload (Add New Items or Update Prices by SKU)</h2>
        <p style={{ marginTop: 0, fontSize: 13, color: "#94A3B8" }}>
          Choose a CSV/TSV file exported from Excel (or paste rows below). New SKUs are added automatically; matching SKUs are updated cleanly.
        </p>
        <div style={{ display: "flex", gap: 10, alignItems: "center", flexWrap: "wrap", marginBottom: 10 }}>
          <input type="file" accept=".csv,.tsv,.txt" onChange={handleCsvFileSelected} style={{ fontSize: 13 }} />
          <button type="button" style={STUDIO_STYLES.darkBtn} onClick={handlePreviewUpload} disabled={!uploadCsvText.trim()}>
            Step A: Preview Changes
          </button>
          <button
            type="button"
            style={{ ...STUDIO_STYLES.goldBtn, opacity: previewResult?.canCommit ? 1 : 0.6 }}
            onClick={handleCommitUpload}
            disabled={!previewResult?.canCommit}
          >
            Step B: Confirm &amp; Upload Menu
          </button>
        </div>

        <textarea
          rows={5}
          placeholder={"sku,name,category,price_major,tax_rate_percent,dietary_tag,allergens,kitchen_station,is_available\nPAN-01,Smoked Paneer Tikka,Starters,345.00,5,VEG,CONTAINS_DAIRY,Tandoor,true"}
          value={uploadCsvText}
          onChange={(e) => {
            setUploadCsvText(e.target.value);
            setPreviewResult(null);
          }}
          style={{ ...STUDIO_STYLES.input, width: "100%", boxSizing: "border-box", fontFamily: "monospace" }}
        />

        {previewResult && (
          <div style={{ marginTop: 12, padding: 12, borderRadius: 8, background: "#0F172A", border: "1px solid #334155" }}>
            <div style={{ fontSize: 13, fontWeight: 700, marginBottom: 6 }}>
              Dry-Run Summary: {previewResult.toInsertCount} New | {previewResult.toUpdateCount} Update | {previewResult.errors.length} Errors
            </div>
            {previewResult.errors.map((err, idx) => (
              <div key={idx} style={{ color: "#FCA5A5", fontSize: 12 }}>
                Line {err.lineNumber} ({err.errorCode}): {err.detail}
              </div>
            ))}
            {previewResult.previewRows.length > 0 && (
              <div style={{ maxHeight: 170, overflowY: "auto", marginTop: 8 }}>
                <table style={{ width: "100%", fontSize: 12, borderCollapse: "collapse" }}>
                  <thead>
                    <tr style={{ textAlign: "left", color: "#D4AF37", borderBottom: "1px solid #334155" }}>
                      <th>SKU</th><th>Name</th><th>Category</th><th>Price</th><th>Diet</th><th>Stock</th>
                    </tr>
                  </thead>
                  <tbody>
                    {previewResult.previewRows.map((r) => (
                      <tr key={r.sku} style={{ borderBottom: "1px solid #1E293B" }}>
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
          <div style={{ marginTop: 12, fontSize: 12, color: "#CBD5E1" }}>
            <strong>Recent Uploads:</strong>{" "}
            {batches.filter((b) => b.canUndo).slice(0, 3).map((b) => (
              <span key={b.importBatchId} style={{ marginRight: 12 }}>
                +{b.insertedCount}/~{b.updatedCount} items{" "}
                <button
                  type="button"
                  onClick={() => handleUndoBatch(b.importBatchId)}
                  style={{ ...STUDIO_STYLES.darkBtn, padding: "2px 8px", fontSize: 11 }}
                >
                  Undo Batch
                </button>
              </span>
            ))}
          </div>
        )}
      </section>

      {/* 3. Interactive Bulk Menu Edit & Remove Table */}
      <section style={STUDIO_STYLES.card}>
        <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", flexWrap: "wrap", gap: 10, marginBottom: 12 }}>
          <h2 style={{ margin: 0, fontSize: 18, color: "#D4AF37" }}>3. Bulk Menu Edit &amp; Bulk Remove ({visibleItems.length} shown)</h2>
          <div style={{ display: "flex", gap: 8, flexWrap: "wrap" }}>
            <button
              type="button"
              style={inlineEditMode ? STUDIO_STYLES.goldBtn : STUDIO_STYLES.darkBtn}
              onClick={() => setInlineEditMode(!inlineEditMode)}
            >
              {inlineEditMode ? "Cancel Spreadsheet Mode" : "Edit Multiple Rows (Spreadsheet Mode)"}
            </button>
            {inlineEditMode && (
              <button type="button" style={STUDIO_STYLES.goldBtn} onClick={handleSaveInlineEdits}>
                Save All Table Edits
              </button>
            )}
            <button type="button" style={STUDIO_STYLES.darkBtn} onClick={() => setShowRemoveBySkuPanel(!showRemoveBySkuPanel)}>
              Bulk Remove by SKU / CSV
            </button>
            <button type="button" style={STUDIO_STYLES.dangerBtn} onClick={() => setShowDangerClear(!showDangerClear)}>
              Remove Entire Menu
            </button>
          </div>
        </div>

        {showRemoveBySkuPanel && (
          <div style={{ padding: 12, marginBottom: 12, borderRadius: 8, background: "#0F172A", border: "1px solid #EF4444" }}>
            <div style={{ fontSize: 13, marginBottom: 6 }}>
              Upload a CSV containing a <code>sku</code> column or type SKUs to delete (e.g. <code>PAN-01, BIR-02</code>):
            </div>
            <input type="file" accept=".csv,.tsv,.txt" onChange={handleRemovalCsvSelected} style={{ marginBottom: 8, fontSize: 12 }} />
            <textarea
              rows={3}
              value={removeSkuText}
              onChange={(e) => setRemoveSkuText(e.target.value)}
              placeholder="PAN-01, BIR-02"
              style={{ ...STUDIO_STYLES.input, width: "100%", boxSizing: "border-box", marginBottom: 8 }}
            />
            <button type="button" style={STUDIO_STYLES.dangerBtn} onClick={handleRemoveBySkuList}>
              Remove Listed SKUs Now
            </button>
          </div>
        )}

        {showDangerClear && (
          <div style={{ padding: 12, marginBottom: 12, borderRadius: 8, background: "#450A0A", border: "1px solid #EF4444" }}>
            <div style={{ fontSize: 13, marginBottom: 8 }}>
              This deletes ALL {items.length} menu items. Type <strong>DELETE_ALL_MENU</strong> below to confirm:
            </div>
            <div style={{ display: "flex", gap: 8, flexWrap: "wrap" }}>
              <input
                value={clearConfirmText}
                onChange={(e) => setClearConfirmText(e.target.value)}
                placeholder="Type DELETE_ALL_MENU"
                style={STUDIO_STYLES.input}
              />
              <button type="button" style={STUDIO_STYLES.dangerBtn} onClick={handleClearAllMenu}>
                Confirm Clear Entire Menu
              </button>
            </div>
          </div>
        )}

        {/* Filter bar */}
        <div style={{ display: "flex", gap: 10, flexWrap: "wrap", marginBottom: 12 }}>
          <input
            placeholder="Search dish name, SKU, or category..."
            value={searchText}
            onChange={(e) => setSearchText(e.target.value)}
            style={{ ...STUDIO_STYLES.input, minWidth: 240 }}
          />
          <select value={filterCategory} onChange={(e) => setFilterCategory(e.target.value)} style={STUDIO_STYLES.input}>
            <option value="ALL">All Categories</option>
            {categories.map((c) => (
              <option key={c} value={c}>{c}</option>
            ))}
          </select>
        </div>

        {/* Selected Rows Batch Action Toolbar */}
        {selectedItemIds.length > 0 && (
          <div style={{ padding: 12, marginBottom: 12, borderRadius: 8, background: "#0F172A", border: "1px solid #D4AF37", display: "grid", gap: 8 }}>
            <div style={{ fontSize: 13, fontWeight: 700, color: "#D4AF37" }}>
              Bulk Actions for {selectedItemIds.length} Selected Item(s):
            </div>
            <div style={{ display: "flex", gap: 8, flexWrap: "wrap" }}>
              <input
                placeholder="Price % (e.g. 10 or -5)"
                value={bulkPricePct}
                onChange={(e) => setBulkPricePct(e.target.value)}
                style={{ ...STUDIO_STYLES.input, width: 155 }}
              />
              <input
                placeholder="Price +/- Amount (e.g. 20)"
                value={bulkPriceMajorDelta}
                onChange={(e) => setBulkPriceMajorDelta(e.target.value)}
                style={{ ...STUDIO_STYLES.input, width: 175 }}
              />
              <input
                placeholder="Set Category"
                value={bulkSetCategory}
                onChange={(e) => setBulkSetCategory(e.target.value)}
                style={{ ...STUDIO_STYLES.input, width: 135 }}
              />
              <select value={bulkSetDietary} onChange={(e) => setBulkSetDietary(e.target.value)} style={STUDIO_STYLES.input}>
                <option value="">Keep Diet</option>
                <option value="VEG">VEG</option>
                <option value="NON_VEG">NON_VEG</option>
                <option value="VEGAN">VEGAN</option>
                <option value="EGG">EGG</option>
              </select>
              <input
                placeholder="Set Station"
                value={bulkSetStation}
                onChange={(e) => setBulkSetStation(e.target.value)}
                style={{ ...STUDIO_STYLES.input, width: 130 }}
              />
              <button type="button" style={STUDIO_STYLES.goldBtn} onClick={() => handleApplySelectedBulkAction()}>
                Apply Changes
              </button>
              <button type="button" style={STUDIO_STYLES.darkBtn} onClick={() => handleApplySelectedBulkAction(true)}>
                Mark In Stock
              </button>
              <button type="button" style={STUDIO_STYLES.darkBtn} onClick={() => handleApplySelectedBulkAction(false)}>
                Mark Out (86)
              </button>
              <button type="button" style={STUDIO_STYLES.dangerBtn} onClick={handleRemoveSelected}>
                Remove Selected ({selectedItemIds.length})
              </button>
            </div>
          </div>
        )}

        {/* Menu Items Table */}
        <div style={{ overflowX: "auto" }}>
          <table style={{ width: "100%", borderCollapse: "collapse", fontSize: 13 }}>
            <thead>
              <tr style={{ textAlign: "left", borderBottom: "1px solid #334155", color: "#D4AF37" }}>
                <th style={{ padding: 8 }}>
                  <input
                    type="checkbox"
                    checked={visibleItems.length > 0 && visibleItems.every((i) => selectedIds[i.itemId])}
                    onChange={toggleSelectAllVisible}
                  />
                </th>
                <th style={{ padding: 8 }}>SKU</th>
                <th style={{ padding: 8 }}>Dish Name</th>
                <th style={{ padding: 8 }}>Category</th>
                <th style={{ padding: 8 }}>Price</th>
                <th style={{ padding: 8 }}>Tax %</th>
                <th style={{ padding: 8 }}>Diet</th>
                <th style={{ padding: 8 }}>Station</th>
                <th style={{ padding: 8 }}>Status</th>
              </tr>
            </thead>
            <tbody>
              {visibleItems.map((item) => {
                const draft = drafts[item.itemId];
                return (
                  <tr key={item.itemId} style={{ borderBottom: "1px solid #334155" }}>
                    <td style={{ padding: 8 }}>
                      <input
                        type="checkbox"
                        checked={Boolean(selectedIds[item.itemId])}
                        onChange={(e) => setSelectedIds({ ...selectedIds, [item.itemId]: e.target.checked })}
                      />
                    </td>
                    <td style={{ padding: 8, fontFamily: "monospace", color: "#F3D37A" }}>{item.sku}</td>
                    <td style={{ padding: 8 }}>
                      {inlineEditMode && draft ? (
                        <input
                          value={draft.name}
                          onChange={(e) => updateDraft(item.itemId, { name: e.target.value })}
                          style={{ ...STUDIO_STYLES.input, width: 170, padding: "5px 7px" }}
                        />
                      ) : item.name}
                    </td>
                    <td style={{ padding: 8 }}>
                      {inlineEditMode && draft ? (
                        <input
                          value={draft.category}
                          onChange={(e) => updateDraft(item.itemId, { category: e.target.value })}
                          style={{ ...STUDIO_STYLES.input, width: 105, padding: "5px 7px" }}
                        />
                      ) : item.category}
                    </td>
                    <td style={{ padding: 8 }}>
                      {inlineEditMode && draft ? (
                        <input
                          value={draft.priceMajor}
                          onChange={(e) => updateDraft(item.itemId, { priceMajor: e.target.value })}
                          style={{ ...STUDIO_STYLES.input, width: 75, padding: "5px 7px" }}
                        />
                      ) : formatMoneyMajor(item.unitPriceMinor)}
                    </td>
                    <td style={{ padding: 8 }}>
                      {inlineEditMode && draft ? (
                        <input
                          value={draft.taxPercent}
                          onChange={(e) => updateDraft(item.itemId, { taxPercent: e.target.value })}
                          style={{ ...STUDIO_STYLES.input, width: 55, padding: "5px 7px" }}
                        />
                      ) : `${(item.taxRateBps / 100).toFixed(0)}%`}
                    </td>
                    <td style={{ padding: 8 }}>
                      {inlineEditMode && draft ? (
                        <select
                          value={draft.dietaryTag}
                          onChange={(e) => updateDraft(item.itemId, { dietaryTag: e.target.value })}
                          style={{ ...STUDIO_STYLES.input, padding: "5px 7px" }}
                        >
                          <option value="VEG">VEG</option>
                          <option value="NON_VEG">NON_VEG</option>
                          <option value="VEGAN">VEGAN</option>
                          <option value="EGG">EGG</option>
                        </select>
                      ) : item.dietaryTag}
                    </td>
                    <td style={{ padding: 8 }}>
                      {inlineEditMode && draft ? (
                        <input
                          value={draft.kitchenStation}
                          onChange={(e) => updateDraft(item.itemId, { kitchenStation: e.target.value })}
                          style={{ ...STUDIO_STYLES.input, width: 105, padding: "5px 7px" }}
                        />
                      ) : item.kitchenStation}
                    </td>
                    <td style={{ padding: 8 }}>
                      {inlineEditMode && draft ? (
                        <input
                          type="checkbox"
                          checked={draft.is86Available}
                          onChange={(e) => updateDraft(item.itemId, { is86Available: e.target.checked })}
                        />
                      ) : (
                        <span style={{ color: item.is86Available ? "#22C55E" : "#F59E0B", fontWeight: 600 }}>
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
