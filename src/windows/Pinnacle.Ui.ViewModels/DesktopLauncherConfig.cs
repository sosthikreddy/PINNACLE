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

using System.Security.Cryptography;
using System.Text.Json;

namespace Pinnacle.Ui.ViewModels;

public enum DesktopWorkspace
{
    CounterPos,
    TokenDisplay,
    MenuStudio,
    GuestQr,
    AndroidApps,
    OwnerPortal
}

public sealed record DesktopLauncherSettings(
    string CloudControlPlaneUrl = "http://127.0.0.1:5000",
    int LocalPosPort = 5080,
    int OutletHubPort = 5443,
    string OutletDataDir = "",
    string DefaultWorkspace = "CounterPos");

public static class DesktopLauncherConfig
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    public static string NormalizeCloudUrl(string? raw, string fallback = "http://127.0.0.1:5000")
    {
        var candidate = string.IsNullOrWhiteSpace(raw) ? fallback : raw.Trim();
        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri) ||
            (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
             !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)))
        {
            return fallback.TrimEnd('/');
        }

        return candidate.TrimEnd('/');
    }

    public static bool ValidatePin(string? pin, out string error)
    {
        if (string.IsNullOrWhiteSpace(pin))
        {
            error = "Owner PIN cannot be empty.";
            return false;
        }

        var trimmed = pin.Trim();
        if (trimmed.Length < 6 || trimmed.Length > 12)
        {
            error = "Owner PIN must be between 6 and 12 characters.";
            return false;
        }

        if (trimmed.Any(char.IsWhiteSpace))
        {
            error = "Owner PIN cannot contain spaces.";
            return false;
        }

        error = string.Empty;
        return true;
    }

    public static string GenerateRandomOwnerPin() =>
        RandomNumberGenerator.GetInt32(100000, 999999).ToString();

    public static string BuildWorkspaceUrl(DesktopLauncherSettings settings, DesktopWorkspace workspace)
    {
        var port = settings.LocalPosPort is >= 1024 and <= 65535 ? settings.LocalPosPort : 5080;
        var localBase = $"http://127.0.0.1:{port}";
        var cloudBase = NormalizeCloudUrl(settings.CloudControlPlaneUrl);

        return workspace switch
        {
            DesktopWorkspace.CounterPos => $"{localBase}/local-pos/",
            DesktopWorkspace.TokenDisplay => $"{localBase}/local-pos/token-display",
            DesktopWorkspace.MenuStudio => $"{localBase}/menu-studio/",
            DesktopWorkspace.GuestQr => $"{localBase}/guest/",
            DesktopWorkspace.AndroidApps => $"{localBase}/?view=apps",
            DesktopWorkspace.OwnerPortal => $"{cloudBase}/portal/dashboard",
            _ => $"{localBase}/local-pos/"
        };
    }

    public static string ResolveDefaultInstallDirectory(string localAppData) =>
        Path.Combine(localAppData, "Programs", "PINNACLE Desktop");

    public static string ResolveDefaultDataDirectory(string localAppData) =>
        Path.Combine(localAppData, "PINNACLE", "outlet-data");

    public static string ResolveDefaultConfigFile(string localAppData) =>
        Path.Combine(localAppData, "PINNACLE", "client-config", "desktop-settings.json");

    public static DesktopLauncherSettings LoadOrDefault(string configFilePath, string defaultDataDir)
    {
        var fallback = new DesktopLauncherSettings(
            CloudControlPlaneUrl: NormalizeCloudUrl(Environment.GetEnvironmentVariable("PINNACLE_CONTROLPLANE_URL")),
            LocalPosPort: 5080,
            OutletHubPort: 5443,
            OutletDataDir: defaultDataDir,
            DefaultWorkspace: "CounterPos");

        if (!File.Exists(configFilePath))
        {
            return fallback;
        }

        try
        {
            var loaded = JsonSerializer.Deserialize<DesktopLauncherSettings>(File.ReadAllText(configFilePath), JsonOpts);
            if (loaded is null)
            {
                return fallback;
            }

            return loaded with
            {
                CloudControlPlaneUrl = NormalizeCloudUrl(loaded.CloudControlPlaneUrl, fallback.CloudControlPlaneUrl),
                LocalPosPort = loaded.LocalPosPort is >= 1024 and <= 65535 ? loaded.LocalPosPort : 5080,
                OutletHubPort = loaded.OutletHubPort is >= 1024 and <= 65535 ? loaded.OutletHubPort : 5443,
                OutletDataDir = string.IsNullOrWhiteSpace(loaded.OutletDataDir) ? defaultDataDir : loaded.OutletDataDir
            };
        }
        catch
        {
            return fallback;
        }
    }

    public static void SaveAtomic(string configFilePath, DesktopLauncherSettings settings)
    {
        var dir = Path.GetDirectoryName(configFilePath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var normalized = settings with
        {
            CloudControlPlaneUrl = NormalizeCloudUrl(settings.CloudControlPlaneUrl),
            LocalPosPort = settings.LocalPosPort is >= 1024 and <= 65535 ? settings.LocalPosPort : 5080,
            OutletHubPort = settings.OutletHubPort is >= 1024 and <= 65535 ? settings.OutletHubPort : 5443
        };

        var tmp = $"{configFilePath}.{Guid.NewGuid():N}.tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(normalized, JsonOpts));
        File.Move(tmp, configFilePath, overwrite: true);
    }

    public static string ReadOrInitializeOwnerPin(string dataDir, string? preferredPin = null)
    {
        Directory.CreateDirectory(dataDir);
        var pinFile = Path.Combine(dataDir, "owner-pin.txt");
        if (!string.IsNullOrWhiteSpace(preferredPin) && ValidatePin(preferredPin, out _))
        {
            var clean = preferredPin.Trim();
            var tmp = $"{pinFile}.{Guid.NewGuid():N}.tmp";
            File.WriteAllText(tmp, clean);
            File.Move(tmp, pinFile, overwrite: true);
            return clean;
        }

        if (File.Exists(pinFile))
        {
            var existing = File.ReadAllText(pinFile).Trim();
            if (!string.IsNullOrWhiteSpace(existing))
            {
                return existing;
            }
        }

        var generated = GenerateRandomOwnerPin();
        var tmpGen = $"{pinFile}.{Guid.NewGuid():N}.tmp";
        File.WriteAllText(tmpGen, generated);
        File.Move(tmpGen, pinFile, overwrite: true);
        return generated;
    }
}
