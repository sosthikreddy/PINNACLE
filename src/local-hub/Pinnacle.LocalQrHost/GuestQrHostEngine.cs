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

using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Pinnacle.Data.Importing;
using Pinnacle.Domain.Enums;
using Pinnacle.Domain.Security;

namespace Pinnacle.LocalQrHost;

public sealed record GuestMenuCatalogItem(
    Guid ItemId,
    string Name,
    long UnitPriceMinor,
    string DietaryTag,
    IReadOnlyList<string> Allergens,
    string FssaiLicenseRef,
    string Card400Url,
    string Hero1080Url,
    bool Is86Available,
    string Sku = "",
    string Category = "Mains",
    int TaxRateBps = 500,
    string HsnSacCode = "996331",
    string KitchenStation = "Main Kitchen",
    Guid? ImportBatchId = null);

public sealed record BulkMenuPreviewResult(
    bool CanCommit,
    int TotalRows,
    int ToInsertCount,
    int ToUpdateCount,
    IReadOnlyList<MenuBulkRow> PreviewRows,
    IReadOnlyList<ImportValidationError> Errors);

public sealed record BulkMenuBatchSummary(
    Guid ImportBatchId,
    DateTimeOffset CommittedAtUtc,
    string ActorLabel,
    int InsertedCount,
    int UpdatedCount,
    bool CanUndo);

public sealed record BulkMenuCommitResult(
    bool Committed,
    Guid ImportBatchId,
    int InsertedCount,
    int UpdatedCount,
    int TotalMenuItems,
    IReadOnlyList<ImportValidationError> Errors);

public sealed record BulkMenuItemPatch(
    Guid? ItemId = null,
    string? Sku = null,
    string? Name = null,
    string? Category = null,
    long? UnitPriceMinor = null,
    int? TaxRateBps = null,
    string? HsnSacCode = null,
    string? DietaryTag = null,
    IReadOnlyList<string>? Allergens = null,
    string? KitchenStation = null,
    bool? Is86Available = null);

public sealed record BulkMenuEditCommand(
    IReadOnlyList<BulkMenuItemPatch>? ItemPatches = null,
    IReadOnlyList<Guid>? TargetItemIds = null,
    IReadOnlyList<string>? TargetSkus = null,
    decimal? PriceAdjustPercent = null,
    long? PriceAdjustMinor = null,
    string? SetCategory = null,
    string? SetDietaryTag = null,
    string? SetKitchenStation = null,
    int? SetTaxRateBps = null,
    bool? SetIsAvailable = null);

public sealed record BulkMenuRemoveCommand(
    IReadOnlyList<Guid>? ItemIds = null,
    IReadOnlyList<string>? Skus = null,
    string? SkuListText = null,
    Guid? ImportBatchId = null,
    bool ClearAll = false,
    string? ConfirmPhrase = null);

public sealed record BulkMenuMutationResult(
    bool Success,
    int HttpStatus,
    string Code,
    int AffectedCount,
    int TotalMenuItems);

public sealed record SingleMenuItemUpsertRequest(
    Guid? ItemId,
    string Sku,
    string Name,
    string Category,
    long UnitPriceMinor,
    int TaxRateBps = 500,
    string? HsnSacCode = null,
    string? DietaryTag = null,
    IReadOnlyList<string>? Allergens = null,
    string? KitchenStation = null,
    bool Is86Available = true);

public sealed record GuestTableQrSession(
    string TokenId,
    Guid TenantId,
    Guid OutletId,
    Guid TableId,
    string TableLabel,
    string HmacSignature,
    bool IsClosedOrRevoked,
    DateTimeOffset IssuedAtUtc);

public sealed record GuestCartLineInput(Guid ItemId, int Quantity, string? SpecialNotes);

public sealed record GuestCartSubmission(
    Guid CartId,
    string TokenId,
    Guid OutletId,
    Guid TableId,
    string Status,
    IReadOnlyList<GuestCartLineInput> Lines,
    long EstimatedSubtotalMinor,
    DateTimeOffset SubmittedAtUtc);

public sealed record GuestFeedbackSubmission(
    int StarRating,
    string? Comment,
    string? GoogleReviewUrl);

public sealed record GuestHostConfig(
    int RateLimitMaxRequestsPerWindow = 10,
    int RateLimitWindowSeconds = 60,
    string FssaiNumber = "11223344556677");

/// <summary>
/// Step 4.1 Local Wi-Fi Zero-Internet Guest QR Host Engine (per-IP/per-token 429 rate limiter, revocable 401 tokens, PENDING_APPROVAL carts).
/// </summary>
public sealed class GuestQrHostEngine
{
    private readonly GuestHostConfig _config;
    private readonly byte[] _qrSigningKey = RandomNumberGenerator.GetBytes(32);
    private readonly ConcurrentDictionary<string, GuestTableQrSession> _sessions = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<Guid, GuestMenuCatalogItem> _catalog = new();
    private readonly ConcurrentDictionary<Guid, GuestCartSubmission> _pendingCarts = new();
    private readonly ConcurrentDictionary<string, string> _eBills = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Queue<DateTimeOffset>> _rateBuckets = new(StringComparer.Ordinal);
    private readonly object _rateLock = new();
    private readonly object _catalogLock = new();
    private readonly string? _persistDirectory;
    private readonly Dictionary<Guid, (BulkMenuBatchSummary Summary, Dictionary<string, GuestMenuCatalogItem?> PreviousBySku)> _batchHistory = new();

    public GuestQrHostEngine(GuestHostConfig? config = null, string? persistDirectory = null)
    {
        _config = config ?? new GuestHostConfig();
        _persistDirectory = string.IsNullOrWhiteSpace(persistDirectory) ? null : persistDirectory;
        if (_persistDirectory is not null)
        {
            Directory.CreateDirectory(_persistDirectory);
            if (!TryLoadPersistedCatalog())
            {
                SeedDefaultDemoMenu();
                PersistCatalogLocked();
            }
        }
        else
        {
            SeedDefaultDemoMenu();
        }
    }

    public GuestTableQrSession IssueTableQrSession(Guid tenantId, Guid outletId, Guid tableId, string tableLabel)
    {
        var tokenId = $"qr_{Guid.NewGuid():N}";
        var sig = ComputeSignature(tokenId, outletId, tableId);
        var session = new GuestTableQrSession(tokenId, tenantId, outletId, tableId, tableLabel, sig, false, DateTimeOffset.UtcNow);
        _sessions[tokenId] = session;
        return session;
    }

    public bool CloseOrRevokeTableToken(string tokenId)
    {
        if (!_sessions.TryGetValue(tokenId, out var current))
        {
            return false;
        }
        _sessions[tokenId] = current with { IsClosedOrRevoked = true };
        return true;
    }

    public void RegisterMenuItem(GuestMenuCatalogItem item)
    {
        lock (_catalogLock)
        {
            _catalog[item.ItemId] = item;
            PersistCatalogLocked();
        }
    }

    public string DemoQrTokenId { get; private set; } = string.Empty;

    public void SetDemoQrTokenId(string tokenId) => DemoQrTokenId = tokenId;

    public void AttachEBill(string tokenId, string ebillSummary) => _eBills[tokenId] = ebillSummary;

    public (int HttpStatus, string Code, GuestTableQrSession? Session) ValidateAndConsumeRateLimit(
        string tokenId,
        string clientIp,
        DateTimeOffset utcNow)
    {
        // Per-IP + per-token flood rate limiting (Rule 0.2 / Threat #6)
        if (!TryAcquireRateSlot($"ip:{clientIp}", utcNow) || !TryAcquireRateSlot($"tok:{tokenId}", utcNow))
        {
            return (429, "RATE_LIMIT_EXCEEDED", null);
        }

        if (!_sessions.TryGetValue(tokenId, out var session) || session.IsClosedOrRevoked)
        {
            return (401, "TOKEN_CLOSED_OR_REVOKED", null);
        }

        var expectedSig = ComputeSignature(session.TokenId, session.OutletId, session.TableId);
        if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expectedSig), Encoding.UTF8.GetBytes(session.HmacSignature)))
        {
            return (401, "TOKEN_SIGNATURE_INVALID", null);
        }

        return (200, "OK", session);
    }

    public IReadOnlyList<GuestMenuCatalogItem> GetPublicMenu() =>
        _catalog.Values.OrderBy(i => i.Category, StringComparer.Ordinal).ThenBy(i => i.Name, StringComparer.Ordinal).ToList();

    public IReadOnlyList<BulkMenuBatchSummary> GetRecentUploadBatches()
    {
        lock (_catalogLock)
        {
            return _batchHistory.Values
                .Select(b => b.Summary)
                .OrderByDescending(b => b.CommittedAtUtc)
                .Take(20)
                .ToList();
        }
    }

    public BulkMenuPreviewResult PreviewBulkMenuUpload(string csvOrTsvContent)
    {
        var parsed = MenuBulkCsvCodec.ParseMenuSpreadsheet(csvOrTsvContent);
        lock (_catalogLock)
        {
            var existingSkus = new HashSet<string>(
                _catalog.Values.Select(GetEffectiveSku),
                StringComparer.OrdinalIgnoreCase);

            int toUpdate = parsed.ValidRows.Count(r => existingSkus.Contains(r.Sku));
            int toInsert = parsed.ValidRows.Count - toUpdate;
            bool canCommit = parsed.Errors.Count == 0 && parsed.ValidRows.Count > 0;
            return new BulkMenuPreviewResult(canCommit, parsed.ValidRows.Count, toInsert, toUpdate, parsed.ValidRows, parsed.Errors);
        }
    }

    public BulkMenuCommitResult CommitBulkMenuUpload(string csvOrTsvContent, string actorLabel = "Owner")
    {
        var parsed = MenuBulkCsvCodec.ParseMenuSpreadsheet(csvOrTsvContent);
        if (parsed.Errors.Count > 0 || parsed.ValidRows.Count == 0)
        {
            return new BulkMenuCommitResult(false, Guid.Empty, 0, 0, _catalog.Count, parsed.Errors);
        }

        lock (_catalogLock)
        {
            var batchId = UuidV7.NewGuid();
            var bySku = _catalog.Values.ToDictionary(GetEffectiveSku, v => v, StringComparer.OrdinalIgnoreCase);
            var previousSnapshot = new Dictionary<string, GuestMenuCatalogItem?>(StringComparer.OrdinalIgnoreCase);
            int inserted = 0;
            int updated = 0;

            foreach (var row in parsed.ValidRows)
            {
                if (bySku.TryGetValue(row.Sku, out var existing))
                {
                    previousSnapshot[row.Sku] = existing;
                    var merged = ToCatalogItem(row, existing.ItemId, existing, batchId);
                    _catalog[merged.ItemId] = merged;
                    updated++;
                }
                else
                {
                    previousSnapshot[row.Sku] = null;
                    var itemId = row.ItemId ?? UuidV7.NewGuid();
                    var created = ToCatalogItem(row, itemId, null, batchId);
                    _catalog[created.ItemId] = created;
                    bySku[row.Sku] = created;
                    inserted++;
                }
            }

            var summary = new BulkMenuBatchSummary(batchId, DateTimeOffset.UtcNow, actorLabel, inserted, updated, true);
            _batchHistory[batchId] = (summary, previousSnapshot);
            PersistCatalogLocked();
            return new BulkMenuCommitResult(true, batchId, inserted, updated, _catalog.Count, []);
        }
    }

    public BulkMenuMutationResult UndoUploadBatch(Guid batchId)
    {
        lock (_catalogLock)
        {
            if (!_batchHistory.TryGetValue(batchId, out var batch) || !batch.Summary.CanUndo)
            {
                return new BulkMenuMutationResult(false, 404, "BATCH_NOT_FOUND_OR_ALREADY_UNDONE", 0, _catalog.Count);
            }

            int affected = 0;
            foreach (var (sku, prev) in batch.PreviousBySku)
            {
                var current = _catalog.Values.FirstOrDefault(x => string.Equals(GetEffectiveSku(x), sku, StringComparison.OrdinalIgnoreCase));
                if (prev is null)
                {
                    if (current is not null && _catalog.TryRemove(current.ItemId, out _))
                    {
                        affected++;
                    }
                }
                else
                {
                    if (current is not null && current.ItemId != prev.ItemId)
                    {
                        _catalog.TryRemove(current.ItemId, out _);
                    }
                    _catalog[prev.ItemId] = prev;
                    affected++;
                }
            }

            _batchHistory[batchId] = (batch.Summary with { CanUndo = false }, batch.PreviousBySku);
            PersistCatalogLocked();
            return new BulkMenuMutationResult(true, 200, "BATCH_UNDONE", affected, _catalog.Count);
        }
    }

    public string ExportCatalogCsv(IReadOnlyCollection<string>? filterSkus = null, bool includeUtf8Bom = true)
    {
        HashSet<string>? skuFilter = filterSkus is { Count: > 0 }
            ? new HashSet<string>(filterSkus, StringComparer.OrdinalIgnoreCase)
            : null;

        lock (_catalogLock)
        {
            var rows = _catalog.Values
                .Where(item => skuFilter is null || skuFilter.Contains(GetEffectiveSku(item)))
                .OrderBy(i => i.Category, StringComparer.Ordinal)
                .ThenBy(i => i.Name, StringComparer.Ordinal)
                .Select(i => new MenuBulkRow(
                    Sku: GetEffectiveSku(i),
                    Name: i.Name,
                    Category: i.Category,
                    PriceMinor: i.UnitPriceMinor,
                    TaxRateBps: i.TaxRateBps,
                    HsnSacCode: i.HsnSacCode,
                    DietaryTag: i.DietaryTag,
                    Allergens: i.Allergens,
                    KitchenStation: i.KitchenStation,
                    IsAvailable: i.Is86Available,
                    ItemId: i.ItemId))
                .ToList();

            return MenuBulkCsvCodec.FormatMenuCsv(rows, includeUtf8Bom);
        }
    }

    public BulkMenuMutationResult BulkEditMenu(BulkMenuEditCommand cmd)
    {
        lock (_catalogLock)
        {
            int edited = 0;

            if (cmd.ItemPatches is { Count: > 0 })
            {
                foreach (var patch in cmd.ItemPatches)
                {
                    if (patch.UnitPriceMinor is < 0)
                    {
                        return new BulkMenuMutationResult(false, 422, "NEGATIVE_PRICE_REJECTED", 0, _catalog.Count);
                    }

                    GuestMenuCatalogItem? existing = null;
                    if (patch.ItemId.HasValue && _catalog.TryGetValue(patch.ItemId.Value, out var byId))
                    {
                        existing = byId;
                    }
                    else if (!string.IsNullOrWhiteSpace(patch.Sku))
                    {
                        existing = _catalog.Values.FirstOrDefault(x =>
                            string.Equals(GetEffectiveSku(x), patch.Sku.Trim(), StringComparison.OrdinalIgnoreCase));
                    }

                    if (existing is null) continue;

                    var updated = existing with
                    {
                        Sku = string.IsNullOrWhiteSpace(patch.Sku) ? GetEffectiveSku(existing) : patch.Sku.Trim(),
                        Name = string.IsNullOrWhiteSpace(patch.Name) ? existing.Name : patch.Name.Trim(),
                        Category = string.IsNullOrWhiteSpace(patch.Category) ? existing.Category : patch.Category.Trim(),
                        UnitPriceMinor = patch.UnitPriceMinor ?? existing.UnitPriceMinor,
                        TaxRateBps = patch.TaxRateBps ?? existing.TaxRateBps,
                        HsnSacCode = string.IsNullOrWhiteSpace(patch.HsnSacCode) ? existing.HsnSacCode : patch.HsnSacCode.Trim(),
                        DietaryTag = string.IsNullOrWhiteSpace(patch.DietaryTag) ? existing.DietaryTag : patch.DietaryTag.Trim().ToUpperInvariant(),
                        Allergens = patch.Allergens ?? existing.Allergens,
                        KitchenStation = string.IsNullOrWhiteSpace(patch.KitchenStation) ? existing.KitchenStation : patch.KitchenStation.Trim(),
                        Is86Available = patch.Is86Available ?? existing.Is86Available
                    };

                    _catalog[updated.ItemId] = updated;
                    edited++;
                }
            }

            var targetIdSet = new HashSet<Guid>(cmd.TargetItemIds ?? []);
            var targetSkuSet = new HashSet<string>(cmd.TargetSkus ?? [], StringComparer.OrdinalIgnoreCase);

            if (targetIdSet.Count > 0 || targetSkuSet.Count > 0)
            {
                foreach (var item in _catalog.Values.ToList())
                {
                    if (!targetIdSet.Contains(item.ItemId) && !targetSkuSet.Contains(GetEffectiveSku(item)))
                    {
                        continue;
                    }

                    long newPrice = item.UnitPriceMinor;
                    if (cmd.PriceAdjustPercent.HasValue)
                    {
                        newPrice = (long)Math.Round(newPrice * (1m + (cmd.PriceAdjustPercent.Value / 100m)), MidpointRounding.AwayFromZero);
                    }
                    if (cmd.PriceAdjustMinor.HasValue)
                    {
                        newPrice += cmd.PriceAdjustMinor.Value;
                    }
                    newPrice = Math.Max(0, newPrice);

                    var updated = item with
                    {
                        UnitPriceMinor = newPrice,
                        Category = string.IsNullOrWhiteSpace(cmd.SetCategory) ? item.Category : cmd.SetCategory.Trim(),
                        DietaryTag = string.IsNullOrWhiteSpace(cmd.SetDietaryTag) ? item.DietaryTag : cmd.SetDietaryTag.Trim().ToUpperInvariant(),
                        KitchenStation = string.IsNullOrWhiteSpace(cmd.SetKitchenStation) ? item.KitchenStation : cmd.SetKitchenStation.Trim(),
                        TaxRateBps = cmd.SetTaxRateBps ?? item.TaxRateBps,
                        Is86Available = cmd.SetIsAvailable ?? item.Is86Available
                    };

                    _catalog[updated.ItemId] = updated;
                    edited++;
                }
            }

            PersistCatalogLocked();
            return new BulkMenuMutationResult(true, 200, "BULK_EDITED", edited, _catalog.Count);
        }
    }

    public BulkMenuMutationResult BulkRemoveMenu(BulkMenuRemoveCommand cmd)
    {
        lock (_catalogLock)
        {
            if (cmd.ClearAll)
            {
                if (!string.Equals(cmd.ConfirmPhrase, "DELETE_ALL_MENU", StringComparison.Ordinal))
                {
                    return new BulkMenuMutationResult(false, 400, "CONFIRMATION_REQUIRED_DELETE_ALL_MENU", 0, _catalog.Count);
                }

                int total = _catalog.Count;
                _catalog.Clear();
                PersistCatalogLocked();
                return new BulkMenuMutationResult(true, 200, "CLEARED_ALL_MENU", total, 0);
            }

            int removed = 0;
            if (cmd.ImportBatchId.HasValue)
            {
                foreach (var kv in _catalog.Where(k => k.Value.ImportBatchId == cmd.ImportBatchId.Value).ToList())
                {
                    if (_catalog.TryRemove(kv.Key, out _)) removed++;
                }
            }

            if (cmd.ItemIds is { Count: > 0 })
            {
                foreach (var id in cmd.ItemIds)
                {
                    if (_catalog.TryRemove(id, out _)) removed++;
                }
            }

            var targetSkus = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (cmd.Skus is { Count: > 0 })
            {
                foreach (var s in cmd.Skus)
                {
                    if (!string.IsNullOrWhiteSpace(s)) targetSkus.Add(s.Trim());
                }
            }
            if (!string.IsNullOrWhiteSpace(cmd.SkuListText))
            {
                foreach (var s in MenuBulkCsvCodec.ParseSkuRemovalList(cmd.SkuListText))
                {
                    targetSkus.Add(s);
                }
            }

            if (targetSkus.Count > 0)
            {
                foreach (var kv in _catalog.Where(k => targetSkus.Contains(GetEffectiveSku(k.Value))).ToList())
                {
                    if (_catalog.TryRemove(kv.Key, out _)) removed++;
                }
            }

            PersistCatalogLocked();
            return new BulkMenuMutationResult(true, 200, "BULK_REMOVED", removed, _catalog.Count);
        }
    }

    public GuestMenuCatalogItem UpsertSingleMenuItem(SingleMenuItemUpsertRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.Name)) throw new ArgumentException("Dish name is required.", nameof(req));
        if (string.IsNullOrWhiteSpace(req.Sku)) throw new ArgumentException("SKU is required.", nameof(req));
        if (req.UnitPriceMinor < 0) throw new ArgumentOutOfRangeException(nameof(req.UnitPriceMinor), "Unit price cannot be negative.");

        lock (_catalogLock)
        {
            var sku = req.Sku.Trim().ToUpperInvariant();
            GuestMenuCatalogItem? existing = null;
            if (req.ItemId.HasValue && _catalog.TryGetValue(req.ItemId.Value, out var byId))
            {
                existing = byId;
            }
            else
            {
                existing = _catalog.Values.FirstOrDefault(x => string.Equals(GetEffectiveSku(x), sku, StringComparison.OrdinalIgnoreCase));
            }

            var itemId = existing?.ItemId ?? (req.ItemId is { } rid && rid != Guid.Empty ? rid : UuidV7.NewGuid());
            var slug = sku.ToLowerInvariant().Replace(' ', '-');
            var dietary = string.IsNullOrWhiteSpace(req.DietaryTag) ? "VEG" : req.DietaryTag.Trim().ToUpperInvariant();
            var hsn = string.IsNullOrWhiteSpace(req.HsnSacCode) ? "996331" : req.HsnSacCode.Trim();
            var category = string.IsNullOrWhiteSpace(req.Category) ? "Mains" : req.Category.Trim();
            var station = string.IsNullOrWhiteSpace(req.KitchenStation) ? "Main Kitchen" : req.KitchenStation.Trim();
            var allergens = req.Allergens is { Count: > 0 } ? req.Allergens : (existing?.Allergens ?? Array.Empty<string>());

            var saved = new GuestMenuCatalogItem(
                ItemId: itemId,
                Name: req.Name.Trim(),
                UnitPriceMinor: req.UnitPriceMinor,
                DietaryTag: dietary,
                Allergens: allergens,
                FssaiLicenseRef: existing?.FssaiLicenseRef ?? $"FSSAI {_config.FssaiNumber}",
                Card400Url: existing?.Card400Url ?? $"/media/{slug}/card_400.webp",
                Hero1080Url: existing?.Hero1080Url ?? $"/media/{slug}/hero_1080.webp",
                Is86Available: req.Is86Available,
                Sku: sku,
                Category: category,
                TaxRateBps: req.TaxRateBps is >= 0 and <= 4000 ? req.TaxRateBps : 500,
                HsnSacCode: hsn,
                KitchenStation: station,
                ImportBatchId: existing?.ImportBatchId);

            _catalog[saved.ItemId] = saved;
            PersistCatalogLocked();
            return saved;
        }
    }

    public bool DeleteMenuItem(Guid itemId)
    {
        lock (_catalogLock)
        {
            var removed = _catalog.TryRemove(itemId, out _);
            if (removed) PersistCatalogLocked();
            return removed;
        }
    }

    public (int Added, int Total) SeedStarterHospitalityMenu()
    {
        var starters = new (string Sku, string Name, string Category, long PriceMinor, int TaxBps, string Hsn, string Dietary, string Station)[]
        {
            ("PAN-01", "Smoked Paneer Tikka", "Starters", 34500, 500, "996331", "VEG", "Tandoor"),
            ("STR-102", "Crispy Chilli Babycorn", "Starters", 26500, 500, "996331", "VEG", "Wok"),
            ("MNS-204", "Old Delhi Butter Chicken", "Mains", 42500, 500, "996331", "NON_VEG", "Main Kitchen"),
            ("MNS-208", "Slow-Simmered Dal Makhani", "Mains", 31000, 500, "996331", "VEG", "Main Kitchen"),
            ("MNS-215", "Hyderabadi Dum Biryani", "Mains", 39500, 500, "996331", "NON_VEG", "Main Kitchen"),
            ("BRD-301", "Butter Garlic Naan", "Breads", 8500, 500, "996331", "VEG", "Tandoor"),
            ("BRD-302", "Whole Wheat Tandoori Roti", "Breads", 4500, 500, "996331", "VEG", "Tandoor"),
            ("BEV-401", "Kadak Masala Chai", "Beverages", 6500, 500, "996331", "VEG", "Beverages"),
            ("BEV-408", "Alphonso Mango Lassi", "Beverages", 14000, 500, "996331", "VEG", "Beverages"),
            ("DES-501", "Warm Gulab Jamun (2 Pcs)", "Desserts", 12000, 500, "996331", "VEG", "Bakery")
        };

        lock (_catalogLock)
        {
            int added = 0;
            var existingBySku = new HashSet<string>(_catalog.Values.Select(GetEffectiveSku), StringComparer.OrdinalIgnoreCase);
            foreach (var s in starters)
            {
                if (existingBySku.Contains(s.Sku)) continue;
                var slug = s.Sku.ToLowerInvariant();
                var itemId = s.Sku == "PAN-01" ? Guid.Parse("11111111-1111-7111-8111-111111111101") : UuidV7.NewGuid();
                if (_catalog.ContainsKey(itemId)) itemId = UuidV7.NewGuid();
                _catalog[itemId] = new GuestMenuCatalogItem(
                    ItemId: itemId,
                    Name: s.Name,
                    UnitPriceMinor: s.PriceMinor,
                    DietaryTag: s.Dietary,
                    Allergens: Array.Empty<string>(),
                    FssaiLicenseRef: $"FSSAI {_config.FssaiNumber}",
                    Card400Url: $"/media/{slug}/card_400.webp",
                    Hero1080Url: $"/media/{slug}/hero_1080.webp",
                    Is86Available: true,
                    Sku: s.Sku,
                    Category: s.Category,
                    TaxRateBps: s.TaxBps,
                    HsnSacCode: s.Hsn,
                    KitchenStation: s.Station);
                existingBySku.Add(s.Sku);
                added++;
            }
            if (added > 0) PersistCatalogLocked();
            return (added, _catalog.Count);
        }
    }

    public GuestCartSubmission SubmitPendingCart(GuestTableQrSession session, IReadOnlyList<GuestCartLineInput> lines)
    {
        long subtotal = 0;
        foreach (var l in lines)
        {
            if (_catalog.TryGetValue(l.ItemId, out var item))
            {
                subtotal += item.UnitPriceMinor * Math.Max(1, l.Quantity);
            }
        }
        var cart = new GuestCartSubmission(
            UuidV7.NewGuid(),
            session.TokenId,
            session.OutletId,
            session.TableId,
            "PENDING_APPROVAL",
            lines,
            subtotal,
            DateTimeOffset.UtcNow);
        _pendingCarts[cart.CartId] = cart;
        return cart;
    }

    public string? GetEBill(string tokenId) => _eBills.TryGetValue(tokenId, out var text) ? text : null;

    public GuestFeedbackSubmission SubmitZeroGatedFeedback(int starRating, string? comment, string googleReviewUrl)
    {
        int clamped = Math.Clamp(starRating, 1, 5);
        // Zero Google Review Gating: every rating 1..5 receives the identical review link without suppression!
        return new GuestFeedbackSubmission(clamped, comment, googleReviewUrl);
    }

    public AuthorizationDecision ValidateStaffEndpointAccess(string tokenAudience, StaffRole? role, Guid tenantId, Guid outletId)
    {
        var subject = new AuthorizationSubject(
            tokenAudience,
            Guid.NewGuid(),
            tenantId,
            role,
            new HashSet<Guid> { outletId },
            new HashSet<string>());
        return RbacPolicyEngine.Evaluate(subject, outletId, Permissions.OrderVoidPostKot, DateTimeOffset.UtcNow);
    }

    private bool TryAcquireRateSlot(string bucketKey, DateTimeOffset now)
    {
        var cutoff = now.AddSeconds(-_config.RateLimitWindowSeconds);
        lock (_rateLock)
        {
            if (!_rateBuckets.TryGetValue(bucketKey, out var queue))
            {
                queue = new Queue<DateTimeOffset>();
                _rateBuckets[bucketKey] = queue;
            }
            while (queue.Count > 0 && queue.Peek() < cutoff)
            {
                queue.Dequeue();
            }
            if (queue.Count >= _config.RateLimitMaxRequestsPerWindow)
            {
                return false;
            }
            queue.Enqueue(now);
            return true;
        }
    }

    private string ComputeSignature(string tokenId, Guid outletId, Guid tableId)
    {
        using var hmac = new HMACSHA256(_qrSigningKey);
        return Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes($"{tokenId}|{outletId}|{tableId}")));
    }

    private void SeedDefaultDemoMenu()
    {
        var paneerId = Guid.Parse("11111111-1111-7111-8111-111111111101");
        _catalog[paneerId] = new GuestMenuCatalogItem(
            paneerId,
            "Smoked Paneer Tikka",
            34500,
            "VEG",
            ["CONTAINS_DAIRY", "CASHEW_TRACES"],
            $"FSSAI {_config.FssaiNumber}",
            "/media/paneer-tikka/card_400.webp",
            "/media/paneer-tikka/hero_1080.webp",
            true,
            Sku: "PAN-01",
            Category: "Starters",
            TaxRateBps: 500,
            HsnSacCode: "996331",
            KitchenStation: "Tandoor");
    }

    private GuestMenuCatalogItem ToCatalogItem(MenuBulkRow row, Guid itemId, GuestMenuCatalogItem? existing, Guid batchId)
    {
        var slug = row.Sku.ToLowerInvariant().Replace(' ', '-');
        return new GuestMenuCatalogItem(
            ItemId: itemId,
            Name: row.Name,
            UnitPriceMinor: row.PriceMinor,
            DietaryTag: row.DietaryTag,
            Allergens: row.Allergens,
            FssaiLicenseRef: existing?.FssaiLicenseRef ?? $"FSSAI {_config.FssaiNumber}",
            Card400Url: existing?.Card400Url ?? $"/media/{slug}/card_400.webp",
            Hero1080Url: existing?.Hero1080Url ?? $"/media/{slug}/hero_1080.webp",
            Is86Available: row.IsAvailable,
            Sku: row.Sku,
            Category: row.Category,
            TaxRateBps: row.TaxRateBps,
            HsnSacCode: row.HsnSacCode,
            KitchenStation: row.KitchenStation,
            ImportBatchId: batchId);
    }

    private static string GetEffectiveSku(GuestMenuCatalogItem item) =>
        string.IsNullOrWhiteSpace(item.Sku) ? $"SKU-{item.ItemId.ToString("N")[..6].ToUpperInvariant()}" : item.Sku.Trim();

    private bool TryLoadPersistedCatalog()
    {
        if (_persistDirectory is null) return false;
        var file = Path.Combine(_persistDirectory, "outlet-menu.json");
        if (!File.Exists(file)) return false;

        try
        {
            var json = File.ReadAllText(file);
            var items = JsonSerializer.Deserialize<List<GuestMenuCatalogItem>>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            if (items is null) return false;

            _catalog.Clear();
            foreach (var item in items)
            {
                _catalog[item.ItemId] = item;
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void PersistCatalogLocked()
    {
        if (_persistDirectory is null) return;
        Directory.CreateDirectory(_persistDirectory);
        var file = Path.Combine(_persistDirectory, "outlet-menu.json");
        var tempFile = Path.Combine(_persistDirectory, $"outlet-menu.{Guid.NewGuid():N}.tmp");
        var snapshot = _catalog.Values.OrderBy(i => i.Category, StringComparer.Ordinal).ThenBy(i => i.Name, StringComparer.Ordinal).ToList();
        var json = JsonSerializer.Serialize(snapshot, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true });
        File.WriteAllText(tempFile, json, Encoding.UTF8);
        File.Move(tempFile, file, overwrite: true);
    }
}
