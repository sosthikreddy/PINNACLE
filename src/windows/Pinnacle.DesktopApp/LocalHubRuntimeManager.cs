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

using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Pinnacle.Ui.ViewModels;

namespace Pinnacle.DesktopApp;

public sealed record NativeMenuItem(
    Guid ItemId,
    string Sku,
    string Name,
    string Category,
    long UnitPriceMinor,
    int TaxRateBps,
    string DietaryTag,
    string KitchenStation,
    bool Is86Available)
{
    public string PriceDisplay => $"Rs. {UnitPriceMinor / 100m:0.00}";
    public string AvailabilityLabel => Is86Available ? "AVAILABLE" : "86'D";
}

public sealed record NativeOrderRecord(
    string LocalOrderRef,
    string TableOrTokenLabel,
    string Channel,
    long OrderTotalMinor,
    long TaxMinor,
    int ItemCount,
    string Status,
    DateTimeOffset OccurredAtUtc,
    bool SyncedToCloud)
{
    public string TotalDisplay => $"Rs. {OrderTotalMinor / 100m:0.00}";
    public string SyncBadge => SyncedToCloud ? "CLOUD SYNCED" : "LOCAL OUTBOX";
    public string TimeDisplay => OccurredAtUtc.ToLocalTime().ToString("HH:mm:ss");
}

public sealed record HubStatusSnapshot(
    bool Online,
    bool IsActivated,
    string HubStateLabel,
    string LicenseStatus,
    string PosProfile,
    string? OutletName,
    int MenuCount,
    int TodayOrdersCount,
    long TodayGrossSalesMinor,
    int PendingUnsyncedCount,
    DateTimeOffset? ValidUntilUtc,
    DateTimeOffset? LastCloudSyncUtc,
    IReadOnlyList<NativeOrderRecord> RecentOrders,
    string? ErrorMessage = null);

public sealed class LocalHubRuntimeManager : IDisposable
{
    private static readonly JsonSerializerOptions JsonWeb = new(JsonSerializerDefaults.Web);
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(6) };

    private Process? _qrHostProc;
    private Process? _outletHubProc;
    private bool _disposed;

    public DesktopLauncherSettings Settings { get; private set; }
    public string ConfigFilePath { get; }
    public string OwnerPin { get; private set; }
    public bool ManagedByThisApp => _qrHostProc is { HasExited: false };

    public LocalHubRuntimeManager(string? overrideDataDir = null)
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        ConfigFilePath = DesktopLauncherConfig.ResolveDefaultConfigFile(localAppData);
        var defaultDataDir = string.IsNullOrWhiteSpace(overrideDataDir)
            ? DesktopLauncherConfig.ResolveDefaultDataDirectory(localAppData)
            : overrideDataDir;

        Settings = DesktopLauncherConfig.LoadOrDefault(ConfigFilePath, defaultDataDir);
        if (!string.IsNullOrWhiteSpace(overrideDataDir))
        {
            Settings = Settings with { OutletDataDir = overrideDataDir };
        }

        OwnerPin = DesktopLauncherConfig.ReadOrInitializeOwnerPin(Settings.OutletDataDir);
    }

    public async Task<HubStatusSnapshot> EnsureStartedAsync(CancellationToken ct = default)
    {
        var existing = await FetchStatusAsync(ct);
        if (existing.Online)
        {
            return existing;
        }

        var (qrExe, qrWorkDir, hubExe, hubWorkDir) = ResolveServiceExecutables();
        if (qrExe is null)
        {
            return new HubStatusSnapshot(
                Online: false,
                IsActivated: false,
                HubStateLabel: "LOCAL HUB MISSING",
                LicenseStatus: "UNINSTALLED",
                PosProfile: "UNCONFIGURED",
                OutletName: null,
                MenuCount: 0,
                TodayOrdersCount: 0,
                TodayGrossSalesMinor: 0,
                PendingUnsyncedCount: 0,
                ValidUntilUtc: null,
                LastCloudSyncUtc: null,
                RecentOrders: [],
                ErrorMessage: "Pinnacle.LocalQrHost.exe could not be found. Run PINNACLE-Desktop-Setup.exe to install the local outlet hub.");
        }

        Directory.CreateDirectory(Settings.OutletDataDir);
        OwnerPin = DesktopLauncherConfig.ReadOrInitializeOwnerPin(Settings.OutletDataDir);

        var (pgAdminConn, outletPgConn) = ResolvePostgresConnections();

        if (hubExe is not null && !IsTcpPortOpen("127.0.0.1", Settings.OutletHubPort))
        {
            var hubPsi = new ProcessStartInfo
            {
                FileName = hubExe,
                WorkingDirectory = hubWorkDir!,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            hubPsi.Environment["PINNACLE_HUB_BIND_ANY"] = "true";
            hubPsi.Environment["PINNACLE_HUB_PORT"] = Settings.OutletHubPort.ToString();
            hubPsi.Environment["PINNACLE_HUB_DATA_DIR"] = Settings.OutletDataDir;
            hubPsi.Environment["PINNACLE_MENU_DATA_DIR"] = Settings.OutletDataDir;
            if (!string.IsNullOrWhiteSpace(outletPgConn)) hubPsi.Environment["PINNACLE_OUTLET_PG_CONN"] = outletPgConn;
            if (!string.IsNullOrWhiteSpace(pgAdminConn)) hubPsi.Environment["PINNACLE_PG_ADMIN_CONN"] = pgAdminConn;
            _outletHubProc = Process.Start(hubPsi);
        }

        var qrPsi = new ProcessStartInfo
        {
            FileName = qrExe,
            Arguments = $"--urls http://0.0.0.0:{Settings.LocalPosPort}",
            WorkingDirectory = qrWorkDir!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true
        };
        qrPsi.Environment["ASPNETCORE_URLS"] = $"http://0.0.0.0:{Settings.LocalPosPort}";
        qrPsi.Environment["PINNACLE_MENU_DATA_DIR"] = Settings.OutletDataDir;
        qrPsi.Environment["PINNACLE_CONTROLPLANE_URL"] = Settings.CloudControlPlaneUrl;
        qrPsi.Environment["PINNACLE_OWNER_PIN"] = OwnerPin;
        if (!string.IsNullOrWhiteSpace(outletPgConn)) qrPsi.Environment["PINNACLE_OUTLET_PG_CONN"] = outletPgConn;
        if (!string.IsNullOrWhiteSpace(pgAdminConn)) qrPsi.Environment["PINNACLE_PG_ADMIN_CONN"] = pgAdminConn;

        _qrHostProc = Process.Start(qrPsi);

        for (var i = 0; i < 40 && !ct.IsCancellationRequested; i++)
        {
            if (_qrHostProc is { HasExited: true })
            {
                var err = await _qrHostProc.StandardError.ReadToEndAsync(ct);
                return new HubStatusSnapshot(
                    Online: false,
                    IsActivated: false,
                    HubStateLabel: "HUB EXITED",
                    LicenseStatus: "ERROR",
                    PosProfile: "UNKNOWN",
                    OutletName: null,
                    MenuCount: 0,
                    TodayOrdersCount: 0,
                    TodayGrossSalesMinor: 0,
                    PendingUnsyncedCount: 0,
                    ValidUntilUtc: null,
                    LastCloudSyncUtc: null,
                    RecentOrders: [],
                    ErrorMessage: string.IsNullOrWhiteSpace(err) ? $"Pinnacle.LocalQrHost exited with code {_qrHostProc.ExitCode}." : err.Trim());
            }

            var probe = await FetchStatusAsync(ct);
            if (probe.Online)
            {
                return probe;
            }

            await Task.Delay(250, ct);
        }

        return new HubStatusSnapshot(
            Online: false,
            IsActivated: false,
            HubStateLabel: "STARTUP TIMEOUT",
            LicenseStatus: "OFFLINE",
            PosProfile: "UNKNOWN",
            OutletName: null,
            MenuCount: 0,
            TodayOrdersCount: 0,
            TodayGrossSalesMinor: 0,
            PendingUnsyncedCount: 0,
            ValidUntilUtc: null,
            LastCloudSyncUtc: null,
            RecentOrders: [],
            ErrorMessage: $"Local Hub did not respond at http://127.0.0.1:{Settings.LocalPosPort}/health.");
    }

    public async Task<HubStatusSnapshot> FetchStatusAsync(CancellationToken ct = default)
    {
        try
        {
            var healthResp = await Http.GetAsync($"http://127.0.0.1:{Settings.LocalPosPort}/health", ct);
            if (!healthResp.IsSuccessStatusCode)
            {
                return OfflineSnapshot("OFFLINE");
            }

            int menuCount = 0;
            using (var doc = JsonDocument.Parse(await healthResp.Content.ReadAsStringAsync(ct)))
            {
                if (doc.RootElement.TryGetProperty("menuCount", out var mc) && mc.TryGetInt32(out var parsed))
                {
                    menuCount = parsed;
                }
            }

            bool isActivated = false;
            string licenseStatus = "UNACTIVATED";
            string posProfile = "FULL_DINE_IN_TABLE";
            string? outletName = null;
            int todayOrders = 0;
            long todaySales = 0;
            int pendingUnsynced = 0;
            DateTimeOffset? validUntil = null;
            DateTimeOffset? lastSync = null;
            var recentOrders = new List<NativeOrderRecord>();

            using var statusReq = CreatePinRequest(HttpMethod.Get, "/api/outlet/license/status");
            var licResp = await Http.SendAsync(statusReq, ct);
            if (licResp.IsSuccessStatusCode)
            {
                using var doc = JsonDocument.Parse(await licResp.Content.ReadAsStringAsync(ct));
                if (doc.RootElement.TryGetProperty("license", out var lic))
                {
                    isActivated = lic.TryGetProperty("isActivated", out var ia) && ia.GetBoolean();
                    licenseStatus = lic.TryGetProperty("licenseStatus", out var ls) ? (ls.GetString() ?? "ACTIVE") : "ACTIVE";
                    if (!isActivated)
                    {
                        licenseStatus = "AWAITING_ACTIVATION";
                    }

                    posProfile = lic.TryGetProperty("posProfile", out var pp) ? (pp.GetString() ?? posProfile) : posProfile;
                    outletName = lic.TryGetProperty("outletName", out var on) ? on.GetString() : null;
                    if (lic.TryGetProperty("validUntilUtc", out var vu) && vu.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(vu.GetString(), out var parsedVu))
                    {
                        validUntil = parsedVu;
                    }
                    if (lic.TryGetProperty("lastCloudSyncUtc", out var lcs) && lcs.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(lcs.GetString(), out var parsedSync))
                    {
                        lastSync = parsedSync;
                    }
                }

                if (doc.RootElement.TryGetProperty("compactOutbox", out var ob) && ob.ValueKind == JsonValueKind.Object)
                {
                    todayOrders = ob.TryGetProperty("todayOrdersCount", out var toc) ? toc.GetInt32() : 0;
                    todaySales = ob.TryGetProperty("todayGrossSalesMinor", out var tgs) ? tgs.GetInt64() : 0;
                    pendingUnsynced = ob.TryGetProperty("pendingUnsyncedCount", out var puc) ? puc.GetInt32() : 0;
                    if (ob.TryGetProperty("recentLocalOrders", out var recArr) && recArr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var el in recArr.EnumerateArray())
                        {
                            var orderRec = JsonSerializer.Deserialize<NativeOrderRecord>(el.GetRawText(), JsonWeb);
                            if (orderRec is not null)
                            {
                                recentOrders.Add(orderRec);
                            }
                        }
                    }
                }
            }

            var label = ManagedByThisApp
                ? $"HUB ONLINE • :{Settings.LocalPosPort}"
                : $"HUB ATTACHED • :{Settings.LocalPosPort}";

            return new HubStatusSnapshot(
                true, isActivated, label, licenseStatus, posProfile, outletName,
                menuCount, todayOrders, todaySales, pendingUnsynced,
                validUntil, lastSync, recentOrders);
        }
        catch
        {
            return OfflineSnapshot("OFFLINE");
        }
    }

    public async Task<IReadOnlyList<NativeMenuItem>> FetchMenuAsync(CancellationToken ct = default)
    {
        using var req = CreatePinRequest(HttpMethod.Get, "/api/outlet/menu");
        var resp = await Http.SendAsync(req, ct);
        if (!resp.IsSuccessStatusCode)
        {
            return [];
        }

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        if (!doc.RootElement.TryGetProperty("items", out var arr) || arr.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var list = new List<NativeMenuItem>();
        foreach (var el in arr.EnumerateArray())
        {
            var item = JsonSerializer.Deserialize<NativeMenuItem>(el.GetRawText(), JsonWeb);
            if (item is not null)
            {
                list.Add(item);
            }
        }
        return list;
    }

    public async Task<(bool Ok, string Message)> SubmitCounterOrderAsync(
        string tableOrTokenLabel,
        string channel,
        IReadOnlyDictionary<Guid, int> cartQuantities,
        CancellationToken ct = default)
    {
        if (cartQuantities.Count == 0)
        {
            return (false, "Add at least one menu item to the ticket before settling.");
        }

        var lines = cartQuantities
            .Where(kv => kv.Value > 0)
            .Select(kv => new { itemId = kv.Key, quantity = kv.Value, specialNotes = (string?)null })
            .ToArray();

        using var req = CreatePinRequest(HttpMethod.Post, "/api/outlet/pos/orders");
        req.Content = new StringContent(
            JsonSerializer.Serialize(new { tableOrTokenLabel, channel, lines }),
            Encoding.UTF8,
            "application/json");

        var resp = await Http.SendAsync(req, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
        {
            return (false, ExtractErrorMessage(body, $"Order failed ({(int)resp.StatusCode})."));
        }

        try
        {
            using var doc = JsonDocument.Parse(body);
            var orderRef = doc.RootElement.GetProperty("order").GetProperty("localOrderRef").GetString() ?? "ORD";
            var synced = doc.RootElement.TryGetProperty("syncedToCloud", out var sc) && sc.GetBoolean();
            return (true, synced
                ? $"Settled {orderRef} and synced to PINNACLE Cloud!"
                : $"Settled {orderRef} cleanly in Local Outbox (offline-safe).");
        }
        catch
        {
            return (true, "Order settled cleanly.");
        }
    }

    public async Task<(bool Ok, string Message)> ActivateWithCloudLicenseAsync(
        string emailOrUsername,
        string password,
        string licenseKey,
        string deviceName,
        CancellationToken ct = default)
    {
        var payload = new
        {
            cloudUrl = Settings.CloudControlPlaneUrl,
            emailOrUsername = emailOrUsername.Trim(),
            password,
            licenseKey = licenseKey.Trim().ToUpperInvariant(),
            deviceName = string.IsNullOrWhiteSpace(deviceName) ? Environment.MachineName : deviceName.Trim()
        };

        using var req = CreatePinRequest(HttpMethod.Post, "/api/outlet/license/master-activate");
        req.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

        var resp = await Http.SendAsync(req, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
        {
            return (false, ExtractErrorMessage(body, $"Activation failed ({(int)resp.StatusCode})."));
        }

        return (true, "License key activated! Local Counter POS & offline entitlement bundle are ready.");
    }

    public async Task<(bool Reachable, string Message)> SyncNowAsync(CancellationToken ct = default)
    {
        using var req = CreatePinRequest(HttpMethod.Post, "/api/outlet/license/sync-now");
        var resp = await Http.SendAsync(req, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
        {
            return (false, ExtractErrorMessage(body, "Sync failed."));
        }

        using var doc = JsonDocument.Parse(body);
        var reachable = doc.RootElement.TryGetProperty("cloudReachable", out var cr) && cr.GetBoolean();
        return (reachable, reachable
            ? "Synced license lease and pending outbox with PINNACLE Cloud."
            : "Cloud ControlPlane unreachable — continuing seamlessly in offline LAN mode.");
    }

    public async Task<string> ExportMenuCsvAsync(CancellationToken ct = default)
    {
        using var req = CreatePinRequest(HttpMethod.Get, "/api/outlet/menu/download.csv");
        var resp = await Http.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsStringAsync(ct);
    }

    public async Task<(bool Ok, string Message)> ImportMenuCsvAsync(string csvContent, CancellationToken ct = default)
    {
        using var req = CreatePinRequest(HttpMethod.Post, "/api/outlet/menu/bulk-upload/commit");
        req.Content = new StringContent(JsonSerializer.Serialize(new { csvContent }), Encoding.UTF8, "application/json");
        var resp = await Http.SendAsync(req, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
        {
            return (false, ExtractErrorMessage(body, $"CSV import rejected ({(int)resp.StatusCode})."));
        }

        try
        {
            using var doc = JsonDocument.Parse(body);
            var ins = doc.RootElement.TryGetProperty("insertedCount", out var ic) ? ic.GetInt32() : 0;
            var upd = doc.RootElement.TryGetProperty("updatedCount", out var uc) ? uc.GetInt32() : 0;
            var tot = doc.RootElement.TryGetProperty("totalMenuItems", out var tc) ? tc.GetInt32() : 0;
            return (true, $"Imported CSV: {ins} added, {upd} updated ({tot} total menu items).");
        }
        catch
        {
            return (true, "Menu CSV imported cleanly.");
        }
    }

    public async Task<HubStatusSnapshot> RestartManagedServicesAsync(
        DesktopLauncherSettings newSettings,
        string? newOwnerPin,
        CancellationToken ct = default)
    {
        DesktopLauncherConfig.SaveAtomic(ConfigFilePath, newSettings);
        Settings = newSettings;

        if (!string.IsNullOrWhiteSpace(newOwnerPin) && DesktopLauncherConfig.ValidatePin(newOwnerPin, out _))
        {
            OwnerPin = DesktopLauncherConfig.ReadOrInitializeOwnerPin(Settings.OutletDataDir, newOwnerPin);
        }

        StopManagedProcesses();
        return await EnsureStartedAsync(ct);
    }

    public string GetPrimaryLanUrl()
    {
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up ||
                    ni.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                    ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel)
                {
                    continue;
                }

                foreach (var ip in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ip.Address.AddressFamily == AddressFamily.InterNetwork &&
                        !System.Net.IPAddress.IsLoopback(ip.Address))
                    {
                        return $"http://{ip.Address}:{Settings.LocalPosPort}";
                    }
                }
            }
        }
        catch
        {
            // Fallback below
        }

        return $"http://127.0.0.1:{Settings.LocalPosPort}";
    }

    public string BuildDesktopPosUrl(string workspacePath = "/local-pos/", bool includeDesktopPin = true)
    {
        var cleanPath = string.IsNullOrWhiteSpace(workspacePath) ? "/local-pos/" : workspacePath;
        if (!cleanPath.StartsWith('/')) cleanPath = "/" + cleanPath;
        var baseUri = $"http://127.0.0.1:{Settings.LocalPosPort}{cleanPath}";
        return includeDesktopPin && !string.IsNullOrWhiteSpace(OwnerPin)
            ? $"{baseUri}?desktopPin={Uri.EscapeDataString(OwnerPin)}"
            : baseUri;
    }

    private static (string? PgAdminConn, string? OutletPgConn) ResolvePostgresConnections()
    {
        static string? FindEnv(string name)
        {
            foreach (var scope in new[] { EnvironmentVariableTarget.Process, EnvironmentVariableTarget.User, EnvironmentVariableTarget.Machine })
            {
                try
                {
                    var v = Environment.GetEnvironmentVariable(name, scope);
                    if (!string.IsNullOrWhiteSpace(v)) return v.Trim();
                }
                catch
                {
                    // Ignore inaccessible registry scope
                }
            }
            return null;
        }

        var pgAdmin = FindEnv("PINNACLE_PG_ADMIN_CONN");
        var outlet = FindEnv("PINNACLE_OUTLET_PG_CONN");
        if (string.IsNullOrWhiteSpace(outlet) && !string.IsNullOrWhiteSpace(pgAdmin))
        {
            // Derive outlet connection string pointing to pinnacle_outlet using Npgsql syntax
            var parts = pgAdmin.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var replaced = false;
            for (var i = 0; i < parts.Length; i++)
            {
                if (parts[i].StartsWith("Database=", StringComparison.OrdinalIgnoreCase))
                {
                    parts[i] = "Database=pinnacle_outlet";
                    replaced = true;
                }
            }
            outlet = replaced ? string.Join(";", parts) + ";" : pgAdmin.TrimEnd(';') + ";Database=pinnacle_outlet;";
        }

        return (pgAdmin, outlet);
    }

    private HttpRequestMessage CreatePinRequest(HttpMethod method, string relativePath)
    {
        var req = new HttpRequestMessage(method, $"http://127.0.0.1:{Settings.LocalPosPort}{relativePath}");
        req.Headers.Add("X-Owner-Pin", OwnerPin);
        return req;
    }

    private static HubStatusSnapshot OfflineSnapshot(string label) =>
        new(false, false, label, "OFFLINE", "UNKNOWN", null, 0, 0, 0, 0, null, null, []);

    private static string ExtractErrorMessage(string json, string fallback)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String)
            {
                return m.GetString() ?? fallback;
            }
            if (doc.RootElement.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String)
            {
                return e.GetString() ?? fallback;
            }
        }
        catch
        {
            // Non-JSON payload
        }

        return string.IsNullOrWhiteSpace(json) ? fallback : json;
    }

    private static bool IsTcpPortOpen(string host, int port)
    {
        try
        {
            using var tcp = new TcpClient();
            var task = tcp.ConnectAsync(host, port);
            return task.Wait(250) && tcp.Connected;
        }
        catch
        {
            return false;
        }
    }

    private static (string? QrExe, string? QrDir, string? HubExe, string? HubDir) ResolveServiceExecutables()
    {
        var appBase = AppContext.BaseDirectory;
        var parentDir = Directory.GetParent(appBase.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))?.FullName;

        var qrCandidates = new List<string>
        {
            Path.Combine(appBase, "services", "local-qr-host", "Pinnacle.LocalQrHost.exe"),
            Path.Combine(appBase, "LocalQrHost", "Pinnacle.LocalQrHost.exe"),
            Path.Combine(appBase, "Pinnacle.LocalQrHost.exe")
        };

        if (!string.IsNullOrWhiteSpace(parentDir))
        {
            qrCandidates.Add(Path.Combine(parentDir, "local-qr-host", "Pinnacle.LocalQrHost.exe"));
        }

        var walk = new DirectoryInfo(appBase);
        for (var i = 0; i < 8 && walk is not null; i++, walk = walk.Parent)
        {
            qrCandidates.Add(Path.Combine(walk.FullName, "src", "local-hub", "Pinnacle.LocalQrHost", "bin", "Release", "net8.0", "Pinnacle.LocalQrHost.exe"));
            qrCandidates.Add(Path.Combine(walk.FullName, "src", "local-hub", "Pinnacle.LocalQrHost", "bin", "Debug", "net8.0", "Pinnacle.LocalQrHost.exe"));
        }

        var qrExe = qrCandidates.FirstOrDefault(File.Exists);
        var qrDir = qrExe is null ? null : Path.GetDirectoryName(qrExe);

        var hubCandidates = new List<string>
        {
            Path.Combine(appBase, "services", "outlet-hub", "Pinnacle.OutletService.exe"),
            Path.Combine(appBase, "OutletService", "Pinnacle.OutletService.exe"),
            Path.Combine(appBase, "Pinnacle.OutletService.exe")
        };

        if (!string.IsNullOrWhiteSpace(parentDir))
        {
            hubCandidates.Add(Path.Combine(parentDir, "outlet-hub", "Pinnacle.OutletService.exe"));
        }

        walk = new DirectoryInfo(appBase);
        for (var i = 0; i < 8 && walk is not null; i++, walk = walk.Parent)
        {
            hubCandidates.Add(Path.Combine(walk.FullName, "src", "local-hub", "Pinnacle.OutletService", "bin", "Release", "net8.0", "Pinnacle.OutletService.exe"));
            hubCandidates.Add(Path.Combine(walk.FullName, "src", "local-hub", "Pinnacle.OutletService", "bin", "Debug", "net8.0", "Pinnacle.OutletService.exe"));
        }

        var hubExe = hubCandidates.FirstOrDefault(File.Exists);
        var hubDir = hubExe is null ? null : Path.GetDirectoryName(hubExe);
        return (qrExe, qrDir, hubExe, hubDir);
    }

    public void StopManagedProcesses()
    {
        TryKillProcess(_qrHostProc);
        _qrHostProc = null;
        TryKillProcess(_outletHubProc);
        _outletHubProc = null;
    }

    private static void TryKillProcess(Process? proc)
    {
        if (proc is null)
        {
            return;
        }

        try
        {
            if (!proc.HasExited)
            {
                proc.Kill(entireProcessTree: true);
                proc.WaitForExit(2000);
            }
        }
        catch
        {
            // Ignore shutdown races
        }
        finally
        {
            proc.Dispose();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        StopManagedProcesses();
    }
}
