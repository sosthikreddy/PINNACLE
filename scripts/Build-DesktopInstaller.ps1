<#
.SYNOPSIS
    Builds the self-contained PINNACLE Native Desktop Application (PinnacleDesktop.exe),
    the One-Click Windows Setup Wizard (PINNACLE-Desktop-Setup.exe), and the portable
    PINNACLE-Restaurant-Client-Setup.zip bundle for distribution in the Customer Portal Download Pack.
#>
[CmdletBinding()]
param(
    [string]$OutputDownloadsDir = "",
    [switch]$RebuildSpa = $false,
    [switch]$SkipPortableZip = $false
)

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
if ([string]::IsNullOrWhiteSpace($OutputDownloadsDir)) {
    $OutputDownloadsDir = Join-Path $env:LOCALAPPDATA "PINNACLE\Live\artifacts\downloads"
}
if (-not (Test-Path $OutputDownloadsDir)) {
    New-Item -ItemType Directory -Path $OutputDownloadsDir -Force | Out-Null
}

$env:DOTNET_CLI_DO_NOT_USE_MSBUILD_SERVER = "1"
$env:MSBUILDDISABLENODEREUSE = "1"

$stageRoot = Join-Path $env:TEMP ("pinnacle-desktop-stage-" + [Guid]::NewGuid().ToString("N"))
$payloadRoot = Join-Path $stageRoot "payload"
$desktopAppStage = $payloadRoot
$qrHostStage = Join-Path $payloadRoot "services\local-qr-host"
$outletHubStage = Join-Path $payloadRoot "services\outlet-hub"
$installerOutStage = Join-Path $stageRoot "installer-out"
$embeddedPayloadDir = Join-Path $repoRoot "src\windows\Pinnacle.DesktopInstaller\Payload"
$embeddedPayloadZip = Join-Path $embeddedPayloadDir "desktop-payload.zip"

foreach ($d in @($stageRoot, $payloadRoot, $qrHostStage, $outletHubStage, $installerOutStage, $embeddedPayloadDir)) {
    New-Item -ItemType Directory -Path $d -Force | Out-Null
}

try {
    # 1. Ensure Guest QR / Local Hub web assets exist for LocalQrHost
    $guestQrDir = Join-Path $repoRoot "src\guest-qr"
    $guestDist = Join-Path $guestQrDir "dist"
    if ($RebuildSpa -or -not (Test-Path (Join-Path $guestDist "index.html"))) {
        Write-Host "[1/5] Building LocalQrHost web bundle (src/guest-qr)..." -ForegroundColor Cyan
        Push-Location $guestQrDir
        try {
            if (-not (Test-Path (Join-Path $guestQrDir "node_modules"))) {
                & npm ci --no-audit --no-fund
                if ($LASTEXITCODE -ne 0) { throw "npm ci failed in src/guest-qr" }
            }
            & npm run build
            if ($LASTEXITCODE -ne 0) { throw "npm run build failed in src/guest-qr" }
        } finally {
            Pop-Location
        }
    }

    # 2. Publish Self-Contained Local Services + Native WPF Desktop App (win-x64)
    Write-Host "[2/5] Publishing Pinnacle.LocalQrHost (win-x64 self-contained)..." -ForegroundColor Cyan
    & dotnet publish (Join-Path $repoRoot "src\local-hub\Pinnacle.LocalQrHost\Pinnacle.LocalQrHost.csproj") `
        -c Release -r win-x64 --self-contained true --disable-build-servers -m:1 `
        -p:TreatWarningsAsErrors=false -p:DebugType=None -p:DebugSymbols=false -p:SatelliteResourceLanguages=en `
        -o $qrHostStage
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish Pinnacle.LocalQrHost failed" }
    $qrWwwroot = Join-Path $qrHostStage "wwwroot"
    if (Test-Path $qrWwwroot) { Remove-Item -Recurse -Force $qrWwwroot }
    Copy-Item -Recurse -Force $guestDist $qrWwwroot

    Write-Host "[3/5] Publishing Pinnacle.OutletService (win-x64 self-contained)..." -ForegroundColor Cyan
    & dotnet publish (Join-Path $repoRoot "src\local-hub\Pinnacle.OutletService\Pinnacle.OutletService.csproj") `
        -c Release -r win-x64 --self-contained true --disable-build-servers -m:1 `
        -p:TreatWarningsAsErrors=false -p:DebugType=None -p:DebugSymbols=false -p:SatelliteResourceLanguages=en `
        -o $outletHubStage
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish Pinnacle.OutletService failed" }

    Write-Host "[4/5] Publishing Pinnacle.DesktopApp -> PinnacleDesktop.exe (win-x64 self-contained)..." -ForegroundColor Cyan
    & dotnet publish (Join-Path $repoRoot "src\windows\Pinnacle.DesktopApp\Pinnacle.DesktopApp.csproj") `
        -c Release -r win-x64 --self-contained true --disable-build-servers -m:1 `
        -p:DebugType=None -p:DebugSymbols=false -p:SatelliteResourceLanguages=en `
        -o $desktopAppStage
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish Pinnacle.DesktopApp failed" }

    # Pack compressed desktop payload & embed directly into single-file Setup.exe
    if (Test-Path $embeddedPayloadZip) { Remove-Item -Force $embeddedPayloadZip }
    [System.IO.Compression.ZipFile]::CreateFromDirectory($payloadRoot, $embeddedPayloadZip, [System.IO.Compression.CompressionLevel]::Optimal, $false)

    Write-Host "[5/5] Building Single-File Native Installer -> PINNACLE-Desktop-Setup.exe..." -ForegroundColor Cyan
    & dotnet publish (Join-Path $repoRoot "src\windows\Pinnacle.DesktopInstaller\Pinnacle.DesktopInstaller.csproj") `
        -c Release -r win-x64 --self-contained true --disable-build-servers -m:1 `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
        -p:DebugType=None -p:DebugSymbols=false -p:SatelliteResourceLanguages=en `
        -o $installerOutStage
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish Pinnacle.DesktopInstaller failed" }

    $builtExe = Join-Path $installerOutStage "PINNACLE-Desktop-Setup.exe"
    if (-not (Test-Path $builtExe)) {
        throw "Expected installer executable not produced at $builtExe"
    }

    $destExe = Join-Path $OutputDownloadsDir "PINNACLE-Desktop-Setup.exe"
    Copy-Item -Force $builtExe $destExe

    if (-not $SkipPortableZip) {
        $portableReadme = @"
PINNACLE Master POS - Portable Windows Bundle (64-bit Self-Contained)
=====================================================================
1. Double-click PinnacleDesktop.exe to launch the Native Windows Counter POS & Hub directly.
2. For zero-config Desktop + Start Menu installation, use PINNACLE-Desktop-Setup.exe instead.
"@
        [System.IO.File]::WriteAllText((Join-Path $payloadRoot "README-PINNACLE-DESKTOP.txt"), $portableReadme, [System.Text.Encoding]::UTF8)
        $destZip = Join-Path $OutputDownloadsDir "PINNACLE-Restaurant-Client-Setup.zip"
        if (Test-Path $destZip) { Remove-Item -Force $destZip }
        [System.IO.Compression.ZipFile]::CreateFromDirectory($payloadRoot, $destZip, [System.IO.Compression.CompressionLevel]::Optimal, $false)
    }

    $exeHash = (Get-FileHash -Path $destExe -Algorithm SHA256).Hash.ToLowerInvariant()
    $exeSize = (Get-Item $destExe).Length
    Write-Host "Built: $destExe ($exeSize bytes, sha256=$exeHash)" -ForegroundColor Green
}
finally {
    if (Test-Path $embeddedPayloadZip) {
        Remove-Item -Force $embeddedPayloadZip -ErrorAction SilentlyContinue
    }
    if (Test-Path $stageRoot) {
        Remove-Item -Recurse -Force $stageRoot -ErrorAction SilentlyContinue
    }
}
