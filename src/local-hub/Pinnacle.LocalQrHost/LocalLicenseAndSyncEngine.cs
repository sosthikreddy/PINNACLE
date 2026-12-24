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

using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Pinnacle.Domain.Pos;
using Pinnacle.Domain.Security;

namespace Pinnacle.LocalQrHost;

public sealed record MasterLoginActivateRequest(
    string? CloudUrl,
    string EmailOrUsername,
    string Password,
    string LicenseKey,
    string? DeviceName = null,
    string? MachineFingerprint = null);

public sealed record ActivationKitPayload(
    Guid TenantId,
    Guid OutletId,
    string? BrandName,
    string? OutletName,
    string? PosProfile,
    string? CloudControlPlaneUrl,
    string? CloudSyncToken,
    IReadOnlyList<string>? EnabledModules,
    int OfflineMaxDays = 7);

public sealed record LocalPosOrderRequest(
    string? TableOrTokenLabel,
    string? Channel,
    IReadOnlyList<GuestCartLineInput> Lines);

public sealed class LocalOutboxOrderRecord
{
    public string LocalOrderRef { get; set; } = string.Empty;
    public string TableOrTokenLabel { get; set; } = string.Empty;
    public string Channel { get; set; } = "DINE_IN";
    public long OrderTotalMinor { get; set; }
    public long TaxMinor { get; set; }
    public int ItemCount { get; set; }
    public string Status { get; set; } = "SETTLED";
    public DateTimeOffset OccurredAtUtc { get; set; }
    public bool SyncedToCloud { get; set; }
}

public sealed class LocalLicensePersistedState
{
    public bool IsActivated { get; set; }
    public string LicenseStatus { get; set; } = "ACTIVE";
    public string? RevocationReason { get; set; }
    public string PosProfile { get; set; } = "FULL_DINE_IN_TABLE";
    public List<string> EnabledModules { get; set; } = ["pos_core", "kds", "menu_media", "qr_ordering", "ebill", "inventory_bom", "khata", "loyalty_crm", "staff_attendance", "aggregator_gateway", "forecasting", "payments_dynamic_qr_edc", "petty_cash_vouchers", "lan_multi_terminal_failover", "staff_pin_nfc_switch", "menu_pricing_depth", "vendors_po_grn", "prep_sub_recipes", "inter_outlet_transfers", "gst_accounting_exports", "owner_remote_approvals", "kds_expo_throttling", "qr_pay_at_table", "whatsapp_automation", "direct_ordering_logistics", "waitlist_deposit_reservations", "gift_cards_meal_packs", "staff_training_sandbox"];
    public Guid TenantId { get; set; }
    public Guid OutletId { get; set; }
    public string OutletName { get; set; } = "Primary Outlet";
    public string? CloudControlPlaneUrl { get; set; }
    public string? CloudSyncToken { get; set; }
    public int OfflineMaxDays { get; set; } = 7;
    public DateTimeOffset? ValidUntilUtc { get; set; }
    public DateTimeOffset LastCloudCheckUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastCloudSyncUtc { get; set; }
    public StoreProfileConfigSpec StoreProfile { get; set; } = StoreProfilePresetCatalog.DefaultFullDining;
}

public sealed class LocalOutboxPersistedState
{
    public int TodayOrdersCount { get; set; }
    public long TodayGrossSalesMinor { get; set; }
    public long TodayTaxMinor { get; set; }
    public List<LocalOutboxOrderRecord> Records { get; set; } = [];
}

public sealed record LicenseGateDecision(bool Allowed, int HttpStatus, string Code, string Message);

/// <summary>
/// Local restaurant license enforcement (instant SaaS Admin revocation kill-switch &amp; feature/POS gating)
/// paired with a compact rolling outbox that pushes live sales to the shared Cloud DB and prunes synced rows.
/// </summary>
public sealed class LocalLicenseAndSyncEngine
{
    private const int CompactHotWindowMaxRows = 25;
    private static readonly JsonSerializerOptions CompactJson = new(JsonSerializerDefaults.Web);
    private static readonly HttpClient SharedHttp = new(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(2) }) { Timeout = TimeSpan.FromSeconds(10) };
    private readonly object _lock = new();
    private readonly string? _dataDir;
    private readonly GuestQrHostEngine _menuEngine;
    private readonly HttpClient _http;
    private LocalLicensePersistedState _license = new();
    private LocalOutboxPersistedState _outbox = new();

    public LocalLicenseAndSyncEngine(GuestQrHostEngine menuEngine, string? dataDir = null, HttpClient? httpClient = null)
    {
        _menuEngine = menuEngine;
        _dataDir = string.IsNullOrWhiteSpace(dataDir) ? null : dataDir;
        _http = httpClient ?? SharedHttp;

        if (_dataDir is not null)
        {
            Directory.CreateDirectory(_dataDir);
            LoadState();
        }

        ApplyEnvBootstrapIfConfigured();
    }

    public LocalLicensePersistedState GetStatusSnapshot()
    {
        lock (_lock)
        {
            return new LocalLicensePersistedState
            {
                IsActivated = _license.IsActivated,
                LicenseStatus = _license.LicenseStatus,
                RevocationReason = _license.RevocationReason,
                PosProfile = _license.PosProfile,
                EnabledModules = [.. _license.EnabledModules],
                TenantId = _license.TenantId,
                OutletId = _license.OutletId,
                OutletName = _license.OutletName,
                CloudControlPlaneUrl = _license.CloudControlPlaneUrl,
                CloudSyncToken = string.IsNullOrWhiteSpace(_license.CloudSyncToken) ? null : "CONFIGURED",
                OfflineMaxDays = _license.OfflineMaxDays,
                ValidUntilUtc = _license.ValidUntilUtc,
                LastCloudCheckUtc = _license.LastCloudCheckUtc,
                LastCloudSyncUtc = _license.LastCloudSyncUtc,
                StoreProfile = _license.StoreProfile
            };
        }
    }

    public object GetCompactStorageStats()
    {
        lock (_lock)
        {
            return new
            {
                todayOrdersCount = _outbox.TodayOrdersCount,
                todayGrossSalesMinor = _outbox.TodayGrossSalesMinor,
                todayTaxMinor = _outbox.TodayTaxMinor,
                pendingUnsyncedCount = _outbox.Records.Count(r => !r.SyncedToCloud),
                localRetainedRowCount = _outbox.Records.Count,
                compactCap = CompactHotWindowMaxRows,
                recentLocalOrders = _outbox.Records.OrderByDescending(r => r.OccurredAtUtc).Take(15).ToList()
            };
        }
    }

    public LicenseGateDecision EvaluateAccess(string? requiredModule = null)
    {
        lock (_lock)
        {
            if (string.Equals(_license.LicenseStatus, "REVOKED", StringComparison.OrdinalIgnoreCase))
            {
                return new LicenseGateDecision(
                    false,
                    StatusCodes.Status403Forbidden,
                    "LICENSE_REVOKED_BY_ADMIN",
                    string.IsNullOrWhiteSpace(_license.RevocationReason)
                        ? "Software access was revoked by the PINNACLE Administrator."
                        : $"License revoked by PINNACLE Admin: {_license.RevocationReason}");
            }

            if (_license.IsActivated && _license.ValidUntilUtc.HasValue && _license.ValidUntilUtc.Value < DateTimeOffset.UtcNow)
            {
                return new LicenseGateDecision(false, StatusCodes.Status403Forbidden, "LICENSE_EXPIRED", "Restaurant subscription period has ended.");
            }

            if (_license.IsActivated && _license.OfflineMaxDays > 0 &&
                _license.LastCloudCheckUtc.AddDays(_license.OfflineMaxDays) < DateTimeOffset.UtcNow)
            {
                return new LicenseGateDecision(
                    false,
                    StatusCodes.Status403Forbidden,
                    "OFFLINE_LEASE_EXPIRED",
                    "Connect this restaurant computer to the internet to verify active license status.");
            }

            if (!string.IsNullOrWhiteSpace(requiredModule) &&
                !_license.EnabledModules.Contains(requiredModule, StringComparer.OrdinalIgnoreCase))
            {
                return new LicenseGateDecision(
                    false,
                    StatusCodes.Status403Forbidden,
                    "FEATURE_NOT_APPROVED_BY_ADMIN",
                    $"Module '{requiredModule}' is not approved for your current license plan.");
            }

            return new LicenseGateDecision(true, StatusCodes.Status200OK, "ACTIVE", "Authorized");
        }
    }

    public async Task<(bool Activated, int HttpStatus, string Code, string Message, LocalLicensePersistedState State)> MasterActivateViaCloudAsync(
        MasterLoginActivateRequest req,
        CancellationToken ct = default)
    {
        var envUrl = Environment.GetEnvironmentVariable("PINNACLE_CONTROLPLANE_URL")?.Trim().TrimEnd('/');
        var candidate = !string.IsNullOrWhiteSpace(req.CloudUrl) ? req.CloudUrl.Trim().TrimEnd('/') : envUrl;
        if (!string.IsNullOrWhiteSpace(envUrl) &&
            (string.IsNullOrWhiteSpace(candidate) || candidate.Contains("127.0.0.1", StringComparison.OrdinalIgnoreCase) || candidate.Contains("localhost", StringComparison.OrdinalIgnoreCase)))
        {
            candidate = envUrl;
        }

        if (string.IsNullOrWhiteSpace(candidate))
        {
            return (false, StatusCodes.Status400BadRequest, "CLOUD_URL_REQUIRED", "Cloud Control Plane URL is required to activate.", GetStatusSnapshot());
        }

        try
        {
            var resp = await _http.PostAsJsonAsync($"{candidate}/api/v1/license/master-activate", new
            {
                emailOrUsername = req.EmailOrUsername,
                password = req.Password,
                licenseKey = req.LicenseKey,
                deviceName = string.IsNullOrWhiteSpace(req.DeviceName) ? Environment.MachineName : req.DeviceName.Trim(),
                machineFingerprint = req.MachineFingerprint
            }, ct);

            var rawText = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(rawText) ? "{}" : rawText);
            if (!resp.IsSuccessStatusCode)
            {
                var errCode = doc.RootElement.TryGetProperty("error", out var ep) ? ep.GetString() ?? "ACTIVATION_DENIED" : "ACTIVATION_DENIED";
                return (false, (int)resp.StatusCode, errCode, $"Cloud activation rejected ({errCode}).", GetStatusSnapshot());
            }

            var root = doc.RootElement;
            lock (_lock)
            {
                _license.IsActivated = true;
                _license.LicenseStatus = "ACTIVE";
                _license.RevocationReason = null;
                _license.TenantId = root.GetProperty("tenantId").GetGuid();
                _license.OutletId = root.GetProperty("outletId").GetGuid();
                _license.OutletName = root.TryGetProperty("outletName", out var on) ? on.GetString() ?? "Main Outlet" : "Main Outlet";
                _license.PosProfile = root.TryGetProperty("posProfile", out var pp) ? pp.GetString() ?? "FULL_DINE_IN_TABLE" : "FULL_DINE_IN_TABLE";
                _license.CloudControlPlaneUrl = candidate;
                _license.CloudSyncToken = root.GetProperty("cloudSyncToken").GetString();
                if (root.TryGetProperty("enabledModules", out var mp) && mp.ValueKind == JsonValueKind.Array)
                {
                    _license.EnabledModules = mp.EnumerateArray().Select(x => x.GetString()!).ToList();
                }
                if (root.TryGetProperty("validUntilUtc", out var vu) && DateTimeOffset.TryParse(vu.GetString(), out var parsedVu))
                {
                    _license.ValidUntilUtc = parsedVu;
                }
                else if (root.TryGetProperty("expiresAtUtc", out var ex) && DateTimeOffset.TryParse(ex.GetString(), out var parsedEx))
                {
                    _license.ValidUntilUtc = parsedEx;
                }
                if (root.TryGetProperty("storeProfileConfig", out var sp) && sp.ValueKind == JsonValueKind.Object)
                {
                    var parsed = JsonSerializer.Deserialize<StoreProfileConfigSpec>(sp.GetRawText(), CompactJson);
                    if (parsed is not null) _license.StoreProfile = parsed;
                }
                _license.LastCloudCheckUtc = DateTimeOffset.UtcNow;
                PersistLicenseLocked();
            }

            await SyncLeaseAndOutboxNowAsync(ct);
            return (true, StatusCodes.Status200OK, "ACTIVE", "Master App activated and connected to Cloud.", GetStatusSnapshot());
        }
        catch (Exception ex)
        {
            return (false, StatusCodes.Status502BadGateway, "CLOUD_UNREACHABLE", $"Could not reach Cloud Control Plane: {ex.Message}", GetStatusSnapshot());
        }
    }

    public void ActivateWithKit(ActivationKitPayload kit)
    {
        lock (_lock)
        {
            _license.IsActivated = true;
            _license.TenantId = kit.TenantId;
            _license.OutletId = kit.OutletId;
            _license.OutletName = string.IsNullOrWhiteSpace(kit.OutletName) ? (kit.BrandName ?? "Main Outlet") : kit.OutletName;
            if (!string.IsNullOrWhiteSpace(kit.PosProfile)) _license.PosProfile = kit.PosProfile.Trim().ToUpperInvariant();
            if (!string.IsNullOrWhiteSpace(kit.CloudControlPlaneUrl)) _license.CloudControlPlaneUrl = kit.CloudControlPlaneUrl.TrimEnd('/');
            if (!string.IsNullOrWhiteSpace(kit.CloudSyncToken)) _license.CloudSyncToken = kit.CloudSyncToken.Trim();
            if (kit.EnabledModules is { Count: > 0 }) _license.EnabledModules = [.. kit.EnabledModules];
            _license.OfflineMaxDays = Math.Max(1, kit.OfflineMaxDays);
            _license.LicenseStatus = "ACTIVE";
            _license.RevocationReason = null;
            _license.LastCloudCheckUtc = DateTimeOffset.UtcNow;
            PersistLicenseLocked();
        }
    }

    public (bool Accepted, int HttpStatus, string Code, LocalOutboxOrderRecord? Order) RecordLocalPosOrder(LocalPosOrderRequest req)
    {
        var gate = EvaluateAccess("pos_core");
        if (!gate.Allowed) return (false, gate.HttpStatus, gate.Code, null);

        var menuById = _menuEngine.GetPublicMenu().ToDictionary(m => m.ItemId);
        long subtotal = 0;
        long taxTotal = 0;
        int qtyTotal = 0;

        foreach (var line in req.Lines)
        {
            int qty = Math.Max(1, line.Quantity);
            qtyTotal += qty;
            if (menuById.TryGetValue(line.ItemId, out var item))
            {
                long lineSub = item.UnitPriceMinor * qty;
                subtotal += lineSub;
                taxTotal += (long)Math.Round(lineSub * (item.TaxRateBps / 10000m), MidpointRounding.AwayFromZero);
            }
        }

        if (subtotal == 0 && qtyTotal > 0) subtotal = 25000L * qtyTotal;

        var rec = new LocalOutboxOrderRecord
        {
            LocalOrderRef = $"ORD-{DateTime.UtcNow:yyyyMMddHHmmssfff}-{UuidV7.NewGuid().ToString("N")[^8..].ToUpperInvariant()}",
            TableOrTokenLabel = string.IsNullOrWhiteSpace(req.TableOrTokenLabel) ? "Counter" : req.TableOrTokenLabel.Trim(),
            Channel = string.IsNullOrWhiteSpace(req.Channel) ? GetDefaultChannelForPos(_license.PosProfile) : req.Channel.Trim().ToUpperInvariant(),
            OrderTotalMinor = subtotal + taxTotal,
            TaxMinor = taxTotal,
            ItemCount = Math.Max(1, qtyTotal),
            Status = "SETTLED",
            OccurredAtUtc = DateTimeOffset.UtcNow,
            SyncedToCloud = false
        };

        lock (_lock)
        {
            _outbox.TodayOrdersCount += 1;
            _outbox.TodayGrossSalesMinor += rec.OrderTotalMinor;
            _outbox.TodayTaxMinor += rec.TaxMinor;
            _outbox.Records.Add(rec);
            CompactOutboxLocked();
            PersistOutboxLocked();
        }

        return (true, 200, "ORDER_RECORDED", rec);
    }

    public async Task<(bool Reachable, LocalLicensePersistedState State)> SyncLeaseAndOutboxNowAsync(CancellationToken ct = default)
    {
        string? url, tok;
        Guid outletId;
        string posProfile, outletName;
        List<LocalOutboxOrderRecord> unsynced;
        int ordersCount;
        long grossMinor, taxMinor;

        lock (_lock)
        {
            url = _license.CloudControlPlaneUrl;
            tok = _license.CloudSyncToken;
            outletId = _license.OutletId;
            posProfile = _license.PosProfile;
            outletName = _license.OutletName;
            unsynced = _outbox.Records.Where(r => !r.SyncedToCloud).Take(50).ToList();
            ordersCount = _outbox.TodayOrdersCount;
            grossMinor = _outbox.TodayGrossSalesMinor;
            taxMinor = _outbox.TodayTaxMinor;
        }

        if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(tok) || outletId == Guid.Empty)
        {
            return (false, GetStatusSnapshot());
        }

        try
        {
            using var leaseReq = new HttpRequestMessage(HttpMethod.Post, $"{url}/api/v1/license/lease-check")
            {
                Content = JsonContent.Create(new { outletId, appVersion = "1.0.1-local-client" })
            };
            leaseReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tok);
            var leaseResp = await _http.SendAsync(leaseReq, ct);

            if (leaseResp.IsSuccessStatusCode)
            {
                var doc = await leaseResp.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
                var status = doc.GetProperty("status").GetString() ?? "ACTIVE";
                var reason = doc.TryGetProperty("revocationReason", out var rp) && rp.ValueKind == JsonValueKind.String ? rp.GetString() : null;
                var serverPos = doc.TryGetProperty("posProfile", out var pp) && pp.ValueKind == JsonValueKind.String ? pp.GetString() : null;
                var mods = doc.TryGetProperty("enabledModules", out var mp) && mp.ValueKind == JsonValueKind.Array
                    ? mp.EnumerateArray().Select(x => x.GetString()!).ToList()
                    : null;

                lock (_lock)
                {
                    _license.IsActivated = true;
                    _license.LicenseStatus = status;
                    _license.RevocationReason = reason;
                    if (!string.IsNullOrWhiteSpace(serverPos)) _license.PosProfile = serverPos;
                    if (mods is { Count: > 0 }) _license.EnabledModules = mods;
                    if (doc.TryGetProperty("offlineMaxDays", out var od) && od.TryGetInt32(out int offDays)) _license.OfflineMaxDays = offDays;
                    if (doc.TryGetProperty("validUntilUtc", out var vu) && DateTimeOffset.TryParse(vu.GetString(), out var parsedVu)) _license.ValidUntilUtc = parsedVu;
                    if (doc.TryGetProperty("storeProfileConfig", out var sp) && sp.ValueKind == JsonValueKind.Object)
                    {
                        var parsed = JsonSerializer.Deserialize<StoreProfileConfigSpec>(sp.GetRawText(), CompactJson);
                        if (parsed is not null) _license.StoreProfile = parsed;
                    }
                    _license.LastCloudCheckUtc = DateTimeOffset.UtcNow;
                    PersistLicenseLocked();
                }

                if (!string.Equals(status, "ACTIVE", StringComparison.OrdinalIgnoreCase))
                {
                    return (true, GetStatusSnapshot());
                }
            }

            // Push compact local outbox to Cloud Shared DB
            var menuCount = _menuEngine.GetPublicMenu().Count;
            using var syncReq = new HttpRequestMessage(HttpMethod.Post, $"{url}/api/v1/owner/cloud/sync")
            {
                Content = JsonContent.Create(new
                {
                    outletId,
                    outletName,
                    posProfile,
                    appVersion = "1.0.1-local-client",
                    menuItemCount = menuCount,
                    activeTablesCount = 4,
                    pendingOutboxCount = unsynced.Count,
                    todayOrdersCount = ordersCount,
                    todayGrossSalesMinor = grossMinor,
                    todayTaxMinor = taxMinor,
                    recentOrders = unsynced.Select(o => new
                    {
                        localOrderRef = o.LocalOrderRef,
                        channel = o.Channel,
                        orderTotalMinor = o.OrderTotalMinor,
                        taxMinor = o.TaxMinor,
                        itemCount = o.ItemCount,
                        status = o.Status,
                        occurredAtUtc = o.OccurredAtUtc
                    })
                })
            };
            syncReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tok);
            var syncResp = await _http.SendAsync(syncReq, ct);

            if ((int)syncResp.StatusCode == StatusCodes.Status403Forbidden)
            {
                lock (_lock)
                {
                    _license.LicenseStatus = "REVOKED";
                    _license.RevocationReason ??= "Revoked by PINNACLE Administrator during cloud sync.";
                    PersistLicenseLocked();
                }
                return (true, GetStatusSnapshot());
            }

            if (syncResp.IsSuccessStatusCode)
            {
                var syncedRefs = unsynced.Select(u => u.LocalOrderRef).ToHashSet(StringComparer.Ordinal);
                lock (_lock)
                {
                    foreach (var rec in _outbox.Records)
                    {
                        if (syncedRefs.Contains(rec.LocalOrderRef)) rec.SyncedToCloud = true;
                    }
                    CompactOutboxLocked();
                    _license.LastCloudSyncUtc = DateTimeOffset.UtcNow;
                    PersistOutboxLocked();
                    PersistLicenseLocked();
                }
            }

            return (true, GetStatusSnapshot());
        }
        catch
        {
            return (false, GetStatusSnapshot());
        }
    }

    private void CompactOutboxLocked()
    {
        var unsynced = _outbox.Records.Where(r => !r.SyncedToCloud).ToList();
        var syncedHotWindow = _outbox.Records
            .Where(r => r.SyncedToCloud)
            .OrderByDescending(r => r.OccurredAtUtc)
            .Take(CompactHotWindowMaxRows)
            .ToList();

        _outbox.Records = unsynced.Concat(syncedHotWindow).OrderByDescending(r => r.OccurredAtUtc).ToList();
    }

    public void UpdateLocalStoreProfileCache(StoreProfileConfigSpec config)
    {
        lock (_lock)
        {
            _license.StoreProfile = config;
            PersistLicenseLocked();
        }
    }

    private static string GetDefaultChannelForPos(string posProfile) => posProfile switch
    {
        "QUICK_SERVICE_COUNTER" => "COUNTER_QSR",
        "CLOUD_KITCHEN_AGGREGATOR" => "DELIVERY_AGGREGATOR",
        "CAFE_BAKERY_SCALE" => "COUNTER_CAFE",
        _ => "DINE_IN"
    };

    private void ApplyEnvBootstrapIfConfigured()
    {
        var cpUrl = Environment.GetEnvironmentVariable("PINNACLE_CONTROLPLANE_URL");
        var tok = Environment.GetEnvironmentVariable("PINNACLE_CLOUD_SYNC_TOKEN");
        var tidStr = Environment.GetEnvironmentVariable("PINNACLE_OUTLET_TENANT_ID");
        var oidStr = Environment.GetEnvironmentVariable("PINNACLE_OUTLET_ID");
        var oname = Environment.GetEnvironmentVariable("PINNACLE_OUTLET_NAME");

        lock (_lock)
        {
            if (!string.IsNullOrWhiteSpace(cpUrl)) _license.CloudControlPlaneUrl = cpUrl.TrimEnd('/');
            if (!string.IsNullOrWhiteSpace(tok)) _license.CloudSyncToken = tok.Trim();
            if (Guid.TryParse(tidStr, out var tid)) _license.TenantId = tid;
            if (Guid.TryParse(oidStr, out var oid)) _license.OutletId = oid;
            if (!string.IsNullOrWhiteSpace(oname)) _license.OutletName = oname.Trim();

            // Check optional pre-dropped pinnacle-license.json in dataDir
            if (_dataDir is not null)
            {
                var kitFile = Path.Combine(_dataDir, "pinnacle-license.json");
                if (File.Exists(kitFile))
                {
                    try
                    {
                        var doc = JsonSerializer.Deserialize<ActivationKitPayload>(File.ReadAllText(kitFile), new JsonSerializerOptions(JsonSerializerDefaults.Web));
                        if (doc is not null && doc.TenantId != Guid.Empty)
                        {
                            _license.IsActivated = true;
                            _license.TenantId = doc.TenantId;
                            _license.OutletId = doc.OutletId;
                            _license.OutletName = doc.OutletName ?? doc.BrandName ?? _license.OutletName;
                            if (!string.IsNullOrWhiteSpace(doc.PosProfile)) _license.PosProfile = doc.PosProfile;
                            if (!string.IsNullOrWhiteSpace(doc.CloudControlPlaneUrl)) _license.CloudControlPlaneUrl = doc.CloudControlPlaneUrl.TrimEnd('/');
                            if (!string.IsNullOrWhiteSpace(doc.CloudSyncToken)) _license.CloudSyncToken = doc.CloudSyncToken;
                            if (doc.EnabledModules is { Count: > 0 }) _license.EnabledModules = [.. doc.EnabledModules];
                        }
                    }
                    catch { /* ignore malformed drop file */ }
                }
            }
        }
    }

    private void LoadState()
    {
        if (_dataDir is null) return;
        var licFile = Path.Combine(_dataDir, "license-state.json");
        if (File.Exists(licFile))
        {
            try
            {
                var loaded = JsonSerializer.Deserialize<LocalLicensePersistedState>(File.ReadAllText(licFile), CompactJson);
                if (loaded is not null) _license = loaded;
            }
            catch { }
        }

        var boxFile = Path.Combine(_dataDir, "local-outbox.json");
        if (File.Exists(boxFile))
        {
            try
            {
                var loadedBox = JsonSerializer.Deserialize<LocalOutboxPersistedState>(File.ReadAllText(boxFile), CompactJson);
                if (loadedBox is not null) _outbox = loadedBox;
            }
            catch { }
        }
    }

    private void PersistLicenseLocked()
    {
        if (_dataDir is null) return;
        var path = Path.Combine(_dataDir, "license-state.json");
        var tmp = Path.Combine(_dataDir, $"license-state.{Guid.NewGuid():N}.tmp");
        File.WriteAllText(tmp, JsonSerializer.Serialize(_license, CompactJson), Encoding.UTF8);
        File.Move(tmp, path, overwrite: true);
    }

    private void PersistOutboxLocked()
    {
        if (_dataDir is null) return;
        var path = Path.Combine(_dataDir, "local-outbox.json");
        var tmp = Path.Combine(_dataDir, $"local-outbox.{Guid.NewGuid():N}.tmp");
        File.WriteAllText(tmp, JsonSerializer.Serialize(_outbox, CompactJson), Encoding.UTF8);
        File.Move(tmp, path, overwrite: true);
    }
}

public sealed class LicenseAndCloudSyncBackgroundService(LocalLicenseAndSyncEngine guard) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
        do
        {
            await guard.SyncLeaseAndOutboxNowAsync(stoppingToken);
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
