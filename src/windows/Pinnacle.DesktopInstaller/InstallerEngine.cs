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
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Pinnacle.Ui.ViewModels;

namespace Pinnacle.DesktopInstaller;

public sealed record InstallOptions(
    string InstallDir,
    string CloudUrl,
    string? OwnerPin,
    bool CreateDesktopShortcut,
    bool CreateStartMenuShortcut,
    bool LaunchAfterInstall,
    string? PayloadZipOverride = null);

public static class InstallerEngine
{
    public const string EmbeddedPayloadResourceName = "Pinnacle.DesktopInstaller.Payload.zip";
    private const string UninstallRegKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\PINNACLEDesktop";
    private const string DesktopAppExeName = "PinnacleDesktop.exe";

    public static bool HasEmbeddedPayload() =>
        typeof(InstallerEngine).Assembly.GetManifestResourceInfo(EmbeddedPayloadResourceName) is not null;

    public static async Task InstallAsync(
        InstallOptions opts,
        IProgress<(int Percent, string Message)> progress,
        CancellationToken ct = default)
    {
        progress.Report((5, "Stopping running PINNACLE desktop services..."));
        StopRunningProcesses();

        var installDir = Path.GetFullPath(opts.InstallDir);
        Directory.CreateDirectory(installDir);

        progress.Report((15, "Opening PINNACLE Desktop installation package..."));
        using var archive = OpenPayloadArchive(opts.PayloadZipOverride);
        var entries = archive.Entries.Where(e => !string.IsNullOrEmpty(e.Name)).ToList();
        var rootWithSep = installDir.EndsWith(Path.DirectorySeparatorChar) ? installDir : installDir + Path.DirectorySeparatorChar;

        for (var i = 0; i < entries.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var entry = entries[i];
            var targetPath = Path.GetFullPath(Path.Combine(installDir, entry.FullName));
            if (!targetPath.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Unsafe archive path detected: {entry.FullName}");
            }

            var targetParent = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrWhiteSpace(targetParent))
            {
                Directory.CreateDirectory(targetParent);
            }

            entry.ExtractToFile(targetPath, overwrite: true);

            if (i % 8 == 0 || i == entries.Count - 1)
            {
                var pct = 15 + (int)Math.Round(65.0 * (i + 1) / Math.Max(1, entries.Count));
                progress.Report((pct, $"Installing runtime files ({i + 1}/{entries.Count})..."));
            }
        }

        progress.Report((84, "Saving restaurant outlet configuration & Owner PIN..."));
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var dataDir = DesktopLauncherConfig.ResolveDefaultDataDirectory(localAppData);
        var cfgFile = DesktopLauncherConfig.ResolveDefaultConfigFile(localAppData);

        var settings = new DesktopLauncherSettings(
            CloudControlPlaneUrl: DesktopLauncherConfig.NormalizeCloudUrl(opts.CloudUrl),
            LocalPosPort: 5080,
            OutletHubPort: 5443,
            OutletDataDir: dataDir,
            DefaultWorkspace: "CounterPos");
        DesktopLauncherConfig.SaveAtomic(cfgFile, settings);
        DesktopLauncherConfig.ReadOrInitializeOwnerPin(dataDir, opts.OwnerPin);

        var desktopExe = Path.Combine(installDir, DesktopAppExeName);
        if (!File.Exists(desktopExe))
        {
            throw new FileNotFoundException("Main executable missing from installation payload.", desktopExe);
        }

        progress.Report((90, "Registering Windows shortcuts and uninstaller..."));
        var uninstallerPath = Path.Combine(installDir, "Uninstall.exe");
        var currentExe = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(currentExe) &&
            File.Exists(currentExe) &&
            !string.Equals(Path.GetFullPath(currentExe), Path.GetFullPath(uninstallerPath), StringComparison.OrdinalIgnoreCase))
        {
            File.Copy(currentExe, uninstallerPath, overwrite: true);
        }

        if (opts.CreateDesktopShortcut)
        {
            var desk = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            CreateShortcut(Path.Combine(desk, "PINNACLE Master POS.lnk"), desktopExe, installDir, "PINNACLE Native Windows Master POS");
        }

        if (opts.CreateStartMenuShortcut)
        {
            var startDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "PINNACLE");
            Directory.CreateDirectory(startDir);
            CreateShortcut(Path.Combine(startDir, "PINNACLE Master POS.lnk"), desktopExe, installDir, "PINNACLE Native Windows Master POS");
            if (File.Exists(uninstallerPath))
            {
                CreateShortcut(Path.Combine(startDir, "Uninstall PINNACLE Desktop.lnk"), uninstallerPath, installDir, "Uninstall PINNACLE Master POS", "--uninstall");
            }
        }

        RegisterUninstallEntry(installDir, desktopExe, uninstallerPath);
        progress.Report((100, "PINNACLE Master POS Desktop installed cleanly!"));

        if (opts.LaunchAfterInstall)
        {
            await Task.Delay(150, ct);
            Process.Start(new ProcessStartInfo(desktopExe) { WorkingDirectory = installDir, UseShellExecute = true });
        }
    }

    public static Task UninstallAsync(
        string installDir,
        bool removeOutletData,
        IProgress<(int Percent, string Message)> progress)
    {
        progress.Report((15, "Stopping PINNACLE Desktop & Local Hub..."));
        StopRunningProcesses();

        progress.Report((45, "Removing Desktop and Start Menu shortcuts..."));
        TryDeleteFile(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "PINNACLE Master POS.lnk"));
        var startDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "PINNACLE");
        if (Directory.Exists(startDir))
        {
            TryDeleteDirectory(startDir);
        }

        Registry.CurrentUser.DeleteSubKeyTree(UninstallRegKeyPath, throwOnMissingSubKey: false);

        progress.Report((75, "Removing installed program binaries..."));
        var fullInstall = Path.GetFullPath(installDir);
        var currentExe = Environment.ProcessPath is { } p ? Path.GetFullPath(p) : string.Empty;
        if (Directory.Exists(fullInstall))
        {
            foreach (var entry in Directory.GetFileSystemEntries(fullInstall))
            {
                if (!string.IsNullOrEmpty(currentExe) &&
                    string.Equals(Path.GetFullPath(entry), currentExe, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (Directory.Exists(entry)) TryDeleteDirectory(entry);
                else TryDeleteFile(entry);
            }
        }

        if (removeOutletData)
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            TryDeleteDirectory(Path.Combine(localAppData, "PINNACLE"));
        }

        progress.Report((100, "PINNACLE Desktop removed cleanly."));
        return Task.CompletedTask;
    }

    private static ZipArchive OpenPayloadArchive(string? overridePath)
    {
        if (!string.IsNullOrWhiteSpace(overridePath) && File.Exists(overridePath))
        {
            return ZipFile.OpenRead(overridePath);
        }

        var stream = typeof(InstallerEngine).Assembly.GetManifestResourceStream(EmbeddedPayloadResourceName);
        if (stream is not null)
        {
            return new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);
        }

        var adjacent = Path.Combine(AppContext.BaseDirectory, "desktop-payload.zip");
        if (File.Exists(adjacent))
        {
            return ZipFile.OpenRead(adjacent);
        }

        throw new FileNotFoundException("Embedded installation payload not found. Build using scripts/Build-DesktopInstaller.ps1.");
    }

    private static void RegisterUninstallEntry(string installDir, string displayIconExe, string uninstallerExe)
    {
        using var key = Registry.CurrentUser.CreateSubKey(UninstallRegKeyPath);
        key.SetValue("DisplayName", "PINNACLE Master POS Desktop");
        key.SetValue("DisplayVersion", "2026.2.1");
        key.SetValue("Publisher", "PINNACLE Software Technologies Pvt. Ltd.");
        key.SetValue("InstallLocation", installDir);
        key.SetValue("DisplayIcon", displayIconExe);
        key.SetValue("UninstallString", $"\"{uninstallerExe}\" --uninstall");
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
    }

    private static void CreateShortcut(string lnkPath, string targetExe, string workDir, string description, string arguments = "")
    {
        var shellType = Type.GetTypeFromProgID("WScript.Shell");
        if (shellType is null)
        {
            return;
        }

        object? shellObj = null;
        object? shortcutObj = null;
        try
        {
            shellObj = Activator.CreateInstance(shellType);
            if (shellObj is null) return;

            shortcutObj = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shellObj, [lnkPath]);
            if (shortcutObj is null) return;

            var scType = shortcutObj.GetType();
            scType.InvokeMember("TargetPath", BindingFlags.SetProperty, null, shortcutObj, [targetExe]);
            scType.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, shortcutObj, [workDir]);
            scType.InvokeMember("Description", BindingFlags.SetProperty, null, shortcutObj, [description]);
            scType.InvokeMember("IconLocation", BindingFlags.SetProperty, null, shortcutObj, [$"{targetExe},0"]);
            if (!string.IsNullOrEmpty(arguments))
            {
                scType.InvokeMember("Arguments", BindingFlags.SetProperty, null, shortcutObj, [arguments]);
            }
            scType.InvokeMember("Save", BindingFlags.InvokeMethod, null, shortcutObj, null);
        }
        finally
        {
            if (shortcutObj is not null && Marshal.IsComObject(shortcutObj)) Marshal.ReleaseComObject(shortcutObj);
            if (shellObj is not null && Marshal.IsComObject(shellObj)) Marshal.ReleaseComObject(shellObj);
        }
    }

    private static void StopRunningProcesses()
    {
        foreach (var name in new[] { "PinnacleDesktop", "Pinnacle.LocalQrHost", "Pinnacle.OutletService" })
        {
            foreach (var p in Process.GetProcessesByName(name))
            {
                try
                {
                    p.Kill(entireProcessTree: true);
                    p.WaitForExit(3000);
                }
                catch
                {
                    // Ignore already-exited race
                }
                finally
                {
                    p.Dispose();
                }
            }
        }
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); } catch { }
    }
}
