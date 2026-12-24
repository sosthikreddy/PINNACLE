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

import { useEffect, useMemo, useState, type ChangeEvent, type FormEvent } from "react";
import { downloadAuthenticatedPosFile, formatRsFromMinor } from "./posHelpers";
import {
  formatMoneyMajor,
  type BulkUploadBatchSummary,
  type BulkUploadPreviewResponse,
  type LocalLicenseStatus,
  type OutletMenuItem,
  type OutletMenuSnapshotResponse
} from "./types";

const PIN_STORAGE_KEY = "pinnacle_owner_menu_pin";

export function MenuStudioView({ license, embeddedPin }: { license?: LocalLicenseStatus | null; embeddedPin?: string }) {
  const [ownerPin, setOwnerPin] = useState<string>(() => embeddedPin || sessionStorage.getItem(PIN_STORAGE_KEY) || "");
  const [pinInput, setPinInput] = useState<string>("");
  const [unlocked, setUnlocked] = useState<boolean>(Boolean(embeddedPin || sessionStorage.getItem(PIN_STORAGE_KEY)));

  const [statusMsg, setStatusMsg] = useState<string>("");
  const [errorMsg, setErrorMsg] = useState<string>("");

  const [items, setItems] = useState<OutletMenuItem[]>([]);
  const [categories, setCategories] = useState<string[]>([]);
  const [batches, setBatches] = useState<BulkUploadBatchSummary[]>([]);

  // Single-Dish Add/Edit Editor
  const [editItemId, setEditItemId] = useState<string | null>(null);
  const [sku, setSku] = useState("");
  const [dishName, setDishName] = useState("");
  const [dishCategory, setDishCategory] = useState("Starters");
  const [priceRupees, setPriceRupees] = useState("345.00");
  const [taxPct, setTaxPct] = useState("5");
  const [hsnCode, setHsnCode] = useState("996331");
  const [dietaryTag, setDietaryTag] = useState("VEG");
  const [station, setStation] = useState("Tandoor");
  const [is86Available, setIs86Available] = useState(true);

  const [searchText, setSearchText] = useState<string>("");
  const [filterCategory, setFilterCategory] = useState<string>("ALL");
  const [filterDietary, setFilterDietary] = useState<string>("ALL");
  const [selectedIds, setSelectedIds] = useState<Record<string, boolean>>({});
  const [bulkPricePct, setBulkPricePct] = useState<string>("");

  const [uploadCsvText, setUploadCsvText] = useState<string>("");
  const [previewResult, setPreviewResult] = useState<BulkUploadPreviewResponse | null>(null);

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
    if (!activePin) return;
    const snap = await apiCall<OutletMenuSnapshotResponse>("/api/outlet/menu", undefined, activePin);
    setItems(snap.items);
    setCategories(snap.categories);
    setBatches(snap.batches);
  }

  useEffect(() => {
    const p = embeddedPin || ownerPin;
    if (p) {
      setOwnerPin(p);
      setUnlocked(true);
      void loadCatalog(p).catch(() => { /* wait manual pin if invalid */ });
    }
  }, [embeddedPin]);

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
      setStatusMsg("Owner Menu Studio unlocked cleanly.");
    } catch {
      setErrorMsg("Incorrect PIN. On Windows, check %LOCALAPPDATA%\\PINNACLE\\outlet-data\\owner-pin.txt.");
    }
  }

  async function handleSaveSingleDish(e: FormEvent) {
    e.preventDefault();
    setErrorMsg("");
    setStatusMsg("");
    try {
      const priceMinor = Math.round(Number(priceRupees || "0") * 100);
      const taxRateBps = Math.round(Number(taxPct || "5") * 100);
      const res = await apiCall<{ item: OutletMenuItem; totalCount: number }>("/api/outlet/menu/items", {
        method: "POST",
        body: JSON.stringify({
          itemId: editItemId,
          sku: sku.trim(),
          name: dishName.trim(),
          category: dishCategory.trim(),
          unitPriceMinor: priceMinor,
          taxRateBps,
          hsnSacCode: hsnCode.trim() || "996331",
          dietaryTag,
          kitchenStation: station,
          is86Available
        })
      });
      setStatusMsg(`${editItemId ? "Updated" : "Added"} ${res.item.sku} (${res.item.name}) • Total SKUs: ${res.totalCount}`);
      resetSingleEditor();
      await loadCatalog();
    } catch (ex) {
      setErrorMsg(ex instanceof Error ? ex.message : String(ex));
    }
  }

  function resetSingleEditor() {
    setEditItemId(null);
    setSku("");
    setDishName("");
    setDishCategory("Starters");
    setPriceRupees("345.00");
    setTaxPct("5");
    setHsnCode("996331");
    setDietaryTag("VEG");
    setStation("Tandoor");
    setIs86Available(true);
  }

  function startEditItem(it: OutletMenuItem) {
    setEditItemId(it.itemId);
    setSku(it.sku);
    setDishName(it.name);
    setDishCategory(it.category || "Mains");
    setPriceRupees(formatMoneyMajor(it.unitPriceMinor));
    setTaxPct((it.taxRateBps / 100).toString());
    setHsnCode(it.hsnSacCode || "996331");
    setDietaryTag(it.dietaryTag || "VEG");
    setStation(it.kitchenStation || "Main Kitchen");
    setIs86Available(it.is86Available);
  }

  async function handleToggle86(it: OutletMenuItem) {
    setErrorMsg("");
    await apiCall("/api/outlet/menu/bulk-edit", {
      method: "POST",
      body: JSON.stringify({ targetItemIds: [it.itemId], setIsAvailable: !it.is86Available })
    });
    await loadCatalog();
  }

  async function handleDeleteSingleItem(itemId: string) {
    setErrorMsg("");
    await apiCall(`/api/outlet/menu/items/${itemId}`, { method: "DELETE" });
    setStatusMsg("Dish deleted cleanly.");
    await loadCatalog();
  }

  async function handleSeedStarterMenu() {
    setErrorMsg("");
    setStatusMsg("");
    try {
      const r = await apiCall<{ addedMenuItems: number; totalMenuItems: number }>("/api/outlet/menu/seed-starter", { method: "POST" });
      await loadCatalog();
      setStatusMsg(`Starter Hospitality Menu Ready (+${r.addedMenuItems} added • ${r.totalMenuItems} total SKUs).`);
    } catch (ex) {
      setErrorMsg(ex instanceof Error ? ex.message : String(ex));
    }
  }

  async function handleDownloadAuth(path: string, filename: string) {
    const res = await downloadAuthenticatedPosFile(path, filename, ownerPin);
    if (!res.ok) setErrorMsg(res.error || `Failed downloading ${filename}`);
    else setStatusMsg(`Downloaded ${filename} cleanly.`);
  }

  function handleCsvFileSelected(e: ChangeEvent<HTMLInputElement>) {
    const file = e.target.files?.[0];
    if (!file) return;
    const reader = new FileReader();
    reader.onload = () => {
      setUploadCsvText(String(reader.result ?? ""));
      setPreviewResult(null);
      setStatusMsg(`Loaded "${file.name}". Click "Step A: Preview Changes".`);
    };
    reader.readAsText(file);
  }

  async function handlePreviewUpload() {
    setErrorMsg("");
    try {
      const resp = await fetch("/api/outlet/menu/bulk-upload/preview", {
        method: "POST",
        headers: { "Content-Type": "application/json", "X-Owner-Pin": ownerPin },
        body: JSON.stringify({ csvContent: uploadCsvText })
      });
      const data = (await resp.json()) as BulkUploadPreviewResponse;
      setPreviewResult(data);
    } catch (ex) {
      setErrorMsg(ex instanceof Error ? ex.message : String(ex));
    }
  }

  async function handleCommitUpload() {
    setErrorMsg("");
    try {
      const res = await apiCall<{ insertedCount: number; updatedCount: number }>("/api/outlet/menu/bulk-upload/commit", {
        method: "POST",
        body: JSON.stringify({ csvContent: uploadCsvText })
      });
      setStatusMsg(`Committed CSV upload: ${res.insertedCount} inserted, ${res.updatedCount} updated.`);
      setPreviewResult(null);
      setUploadCsvText("");
      await loadCatalog();
    } catch (ex) {
      setErrorMsg(ex instanceof Error ? ex.message : String(ex));
    }
  }

  async function handleUndoBatch(batchId: string) {
    await apiCall(`/api/outlet/menu/batches/${batchId}/undo`, { method: "POST" });
    setStatusMsg("Rolled back import batch.");
    await loadCatalog();
  }

  const filteredItems = useMemo(() => {
    const q = searchText.trim().toLowerCase();
    return items.filter((it) => {
      if (filterCategory !== "ALL" && it.category !== filterCategory) return false;
      if (filterDietary !== "ALL" && it.dietaryTag !== filterDietary) return false;
      if (q && !it.name.toLowerCase().includes(q) && !it.sku.toLowerCase().includes(q) && !it.hsnSacCode.toLowerCase().includes(q)) return false;
      return true;
    });
  }, [items, searchText, filterCategory, filterDietary]);

  const selectedList = Object.entries(selectedIds).filter(([, on]) => on).map(([id]) => id);

  if (!unlocked) {
    return (
      <section className="pnc-card" style={{ maxWidth: 460, margin: "24px auto" }}>
        <span className="pnc-badge pnc-badge-gold">LOCAL HUB OWNER AUTH</span>
        <h2 style={{ marginTop: 10 }}>Unlock Menu &amp; CSV Studio</h2>
        <p style={{ fontSize: 13, color: "var(--pnc-text-muted)" }}>
          Enter your local Outlet Owner PIN (stored in <code>%LOCALAPPDATA%\PINNACLE\outlet-data\owner-pin.txt</code> on Windows).
        </p>
        {errorMsg && <div className="pnc-toast pnc-toast-danger">{errorMsg}</div>}
        <form onSubmit={handleUnlock} style={{ display: "grid", gap: 10 }}>
          <input className="pnc-input pnc-mono" type="password" placeholder="6-digit Owner PIN" value={pinInput} onChange={(e) => setPinInput(e.target.value)} required />
          <button type="submit" className="pnc-btn pnc-btn-primary">Unlock Menu Studio</button>
        </form>
      </section>
    );
  }

  return (
    <div style={{ display: "grid", gap: 16 }}>
      {errorMsg && <div className="pnc-toast pnc-toast-danger">{errorMsg}</div>}
      {statusMsg && <div className="pnc-toast">{statusMsg}</div>}

      {/* Header Action Toolbar */}
      <section className="pnc-card">
        <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", flexWrap: "wrap", gap: 10 }}>
          <div>
            <h2 style={{ margin: 0, fontSize: 20 }}>Menu &amp; CSV Studio ({items.length} SKUs)</h2>
            <small style={{ color: "var(--pnc-text-muted)" }}>
              Single-dish GST/HSN editor, 86 stock toggles, bulk CSV imports &amp; rollback history.
            </small>
          </div>
          <div style={{ display: "flex", gap: 8, flexWrap: "wrap" }}>
            <button type="button" className="pnc-btn pnc-btn-sm pnc-btn-primary" onClick={() => void handleSeedStarterMenu()} disabled={isRevoked}>
              Load Starter Hospitality Menu
            </button>
            <button type="button" className="pnc-btn pnc-btn-sm" onClick={() => void handleDownloadAuth("/api/outlet/menu/template.csv", "pinnacle-menu-template.csv")}>
              CSV Template
            </button>
            <button type="button" className="pnc-btn pnc-btn-sm" onClick={() => void handleDownloadAuth("/api/outlet/menu/download.csv", "pinnacle-menu-export.csv")}>
              Export CSV
            </button>
            <button type="button" className="pnc-btn pnc-btn-sm" onClick={() => void handleDownloadAuth("/api/outlet/menu/download.json", "pinnacle-menu-export.json")}>
              Export JSON
            </button>
          </div>
        </div>
      </section>

      {/* Single-Dish Editor + Bulk CSV Upload Split */}
      <div className="pnc-grid-2">
        <section className="pnc-card">
          <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", marginBottom: 10 }}>
            <h3 style={{ margin: 0 }}>{editItemId ? `Edit Dish: ${sku}` : "Single-Dish Quick Add / Edit"}</h3>
            <span className="pnc-badge pnc-badge-emerald">HSN/GST Ready</span>
          </div>
          <form onSubmit={handleSaveSingleDish} style={{ display: "grid", gap: 10 }}>
            <div className="pnc-grid-2">
              <div>
                <label className="pnc-label">SKU</label>
                <input className="pnc-input pnc-input-sm pnc-mono" placeholder="SKU-101" value={sku} onChange={(e) => setSku(e.target.value)} required />
              </div>
              <div>
                <label className="pnc-label">Dish Name</label>
                <input className="pnc-input pnc-input-sm" placeholder="Paneer Tikka Angara" value={dishName} onChange={(e) => setDishName(e.target.value)} required />
              </div>
            </div>
            <div className="pnc-grid-4">
              <div>
                <label className="pnc-label">Category</label>
                <input className="pnc-input pnc-input-sm" value={dishCategory} onChange={(e) => setDishCategory(e.target.value)} />
              </div>
              <div>
                <label className="pnc-label">Price (₹ INR)</label>
                <input className="pnc-input pnc-input-sm pnc-mono" type="number" step="0.01" value={priceRupees} onChange={(e) => setPriceRupees(e.target.value)} required />
              </div>
              <div>
                <label className="pnc-label">GST %</label>
                <input className="pnc-input pnc-input-sm pnc-mono" type="number" step="0.5" value={taxPct} onChange={(e) => setTaxPct(e.target.value)} />
              </div>
              <div>
                <label className="pnc-label">HSN/SAC</label>
                <input className="pnc-input pnc-input-sm pnc-mono" value={hsnCode} onChange={(e) => setHsnCode(e.target.value)} />
              </div>
            </div>
            <div className="pnc-grid-3" style={{ alignItems: "end" }}>
              <div>
                <label className="pnc-label">Dietary Tag</label>
                <div style={{ display: "flex", gap: 6 }}>
                  {["VEG", "NON_VEG", "EGG"].map((t) => (
                    <button key={t} type="button" className={`pnc-tab ${dietaryTag === t ? "is-active" : ""}`} style={{ whiteSpace: "nowrap", minHeight: 36, fontSize: 11.5 }} onClick={() => setDietaryTag(t)}>
                      {t}
                    </button>
                  ))}
                </div>
              </div>
              <div>
                <label className="pnc-label">Kitchen Station</label>
                <input className="pnc-input pnc-input-sm" value={station} onChange={(e) => setStation(e.target.value)} />
              </div>
              <label style={{ display: "inline-flex", alignItems: "center", gap: 6, minHeight: 36, fontSize: 13 }}>
                <input type="checkbox" checked={is86Available} onChange={(e) => setIs86Available(e.target.checked)} />
                In Stock (86 Available)
              </label>
            </div>
            <div style={{ display: "flex", justifyContent: "flex-end", gap: 8 }}>
              <button type="button" className="pnc-btn pnc-btn-sm" onClick={resetSingleEditor}>Reset</button>
              <button type="submit" className="pnc-btn pnc-btn-sm pnc-btn-primary" disabled={isRevoked}>
                {editItemId ? "Save Changes" : "Save Dish"}
              </button>
            </div>
          </form>
        </section>

        <section className="pnc-card">
          <h3 style={{ marginTop: 0 }}>Bulk CSV Upload &amp; Batch Rollback</h3>
          <input type="file" accept=".csv,.tsv,.txt" onChange={handleCsvFileSelected} style={{ marginBottom: 8 }} />
          <textarea className="pnc-textarea" placeholder="Or paste CSV lines: sku,name,category,price_major,tax_pct,hsn,dietary,allergens,kitchen_station,available" value={uploadCsvText} onChange={(e) => setUploadCsvText(e.target.value)} />
          <div style={{ display: "flex", gap: 8, marginTop: 8, flexWrap: "wrap" }}>
            <button type="button" className="pnc-btn pnc-btn-sm" onClick={() => void handlePreviewUpload()} disabled={!uploadCsvText.trim()}>Step A: Preview Changes</button>
            <button type="button" className="pnc-btn pnc-btn-sm pnc-btn-primary" onClick={() => void handleCommitUpload()} disabled={!previewResult?.canCommit || isRevoked}>
              Step B: Commit Upload
            </button>
          </div>
          {previewResult && (
            <div style={{ marginTop: 8, fontSize: 12.5 }}>
              Preview: <strong>{previewResult.toInsertCount}</strong> insert &bull; <strong>{previewResult.toUpdateCount}</strong> update
              {previewResult.errors.length > 0 && <span style={{ color: "var(--pnc-danger)" }}> &bull; {previewResult.errors.length} row errors</span>}
            </div>
          )}
          {batches.length > 0 && (
            <div style={{ marginTop: 10, display: "grid", gap: 6 }}>
              {batches.slice(0, 3).map((b) => (
                <div key={b.importBatchId} style={{ display: "flex", justifyContent: "space-between", fontSize: 12, padding: 6, background: "var(--pnc-surface-low)", borderRadius: 6 }}>
                  <span>{new Date(b.committedAtUtc).toLocaleTimeString()} (+{b.insertedCount} / ~{b.updatedCount})</span>
                  {b.canUndo && <button type="button" className="pnc-btn pnc-btn-sm" style={{ minHeight: 26, padding: "2px 8px" }} onClick={() => void handleUndoBatch(b.importBatchId)}>Undo Batch</button>}
                </div>
              ))}
            </div>
          )}
        </section>
      </div>

      {/* Search & Full Menu Catalog Grid */}
      <section className="pnc-card">
        <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", flexWrap: "wrap", gap: 10, marginBottom: 12 }}>
          <div style={{ display: "flex", gap: 8, flex: 1, minWidth: 240, flexWrap: "wrap" }}>
            <input className="pnc-input pnc-input-sm" style={{ flex: 1, minWidth: 180 }} placeholder="Search by SKU, dish name, HSN or station..." value={searchText} onChange={(e) => setSearchText(e.target.value)} />
            <select className="pnc-select pnc-select-sm" style={{ width: 150 }} value={filterCategory} onChange={(e) => setFilterCategory(e.target.value)}>
              <option value="ALL">All Categories</option>
              {categories.map((c) => <option key={c} value={c}>{c}</option>)}
            </select>
            <select className="pnc-select pnc-select-sm" style={{ width: 130 }} value={filterDietary} onChange={(e) => setFilterDietary(e.target.value)}>
              <option value="ALL">All Dietary</option>
              <option value="VEG">VEG</option>
              <option value="NON_VEG">NON_VEG</option>
            </select>
          </div>
          {selectedList.length > 0 && (
            <div style={{ display: "flex", gap: 6, alignItems: "center" }}>
              <input className="pnc-input pnc-input-sm" style={{ width: 90 }} type="number" placeholder="+/- %" value={bulkPricePct} onChange={(e) => setBulkPricePct(e.target.value)} />
              <button
                type="button"
                className="pnc-btn pnc-btn-sm pnc-btn-accent"
                onClick={async () => {
                  await apiCall("/api/outlet/menu/bulk-edit", {
                    method: "POST",
                    body: JSON.stringify({ targetItemIds: selectedList, priceAdjustPercent: Number(bulkPricePct || "0") })
                  });
                  setSelectedIds({});
                  await loadCatalog();
                }}
              >
                Adjust {selectedList.length} Prices
              </button>
              <button
                type="button"
                className="pnc-btn pnc-btn-sm pnc-btn-danger"
                onClick={async () => {
                  await apiCall("/api/outlet/menu/bulk-remove", { method: "POST", body: JSON.stringify({ itemIds: selectedList }) });
                  setSelectedIds({});
                  await loadCatalog();
                }}
              >
                Delete ({selectedList.length})
              </button>
            </div>
          )}
        </div>

        <div className="pnc-table-wrap">
          <table className="pnc-table">
            <thead>
              <tr><th></th><th>SKU</th><th>Dish Name</th><th>Category</th><th>Price</th><th>GST% / HSN</th><th>Dietary</th><th>Station</th><th>86 Stock</th><th>Actions</th></tr>
            </thead>
            <tbody>
              {filteredItems.map((it) => (
                <tr key={it.itemId}>
                  <td><input type="checkbox" checked={Boolean(selectedIds[it.itemId])} onChange={(e) => setSelectedIds((p) => ({ ...p, [it.itemId]: e.target.checked }))} /></td>
                  <td className="pnc-mono">{it.sku}</td>
                  <td><strong>{it.name}</strong></td>
                  <td>{it.category}</td>
                  <td className="pnc-mono">{formatRsFromMinor(it.unitPriceMinor)}</td>
                  <td className="pnc-mono">{(it.taxRateBps / 100).toFixed(0)}% / {it.hsnSacCode}</td>
                  <td><span className={`pnc-badge ${it.dietaryTag === "VEG" ? "pnc-badge-emerald" : "pnc-badge-danger"}`}>{it.dietaryTag}</span></td>
                  <td>{it.kitchenStation}</td>
                  <td>
                    <button type="button" className={`pnc-btn pnc-btn-sm ${it.is86Available ? "pnc-badge-emerald" : "pnc-badge-danger"}`} onClick={() => void handleToggle86(it)}>
                      {it.is86Available ? "IN STOCK" : "86'D"}
                    </button>
                  </td>
                  <td>
                    <div style={{ display: "flex", gap: 6 }}>
                      <button type="button" className="pnc-btn pnc-btn-sm" onClick={() => startEditItem(it)}>Edit</button>
                      <button type="button" className="pnc-btn pnc-btn-sm pnc-btn-danger" onClick={() => void handleDeleteSingleItem(it.itemId)}>Del</button>
                    </div>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </section>
    </div>
  );
}
