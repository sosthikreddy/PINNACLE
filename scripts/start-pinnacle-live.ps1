<#
.SYNOPSIS
    Starts the complete PINNACLE system locally on Windows for live testing.
    Stages web assets, downloadable APKs/setup zip, cryptographic keys, PostgreSQL outlet schema,
    and launches ControlPlane, LocalQrHost, OutletService (mTLS), EdgeRelay, and the Local Gateway.
#>
[CmdletBinding()]
param(
    [switch]$SkipBuild,
    [string]$RuntimeRoot = ""
)

$ErrorActionPreference = "Stop"

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
if ([string]::IsNullOrWhiteSpace($RuntimeRoot)) {
    $RuntimeRoot = Join-Path $env:LOCALAPPDATA "PINNACLE\Live"
}

$dotnetExe = if (Get-Command dotnet -ErrorAction SilentlyContinue) { "dotnet" } else { "C:\Program Files\dotnet\dotnet.exe" }
$nodeExe = if (Get-Command node -ErrorAction SilentlyContinue) { "node" } else { "C:\Program Files\nodejs\node.exe" }
$psqlExe = if (Get-Command psql -ErrorAction SilentlyContinue) { "psql" } else { "C:\Program Files\PostgreSQL\16\bin\psql.exe" }

if (-not (Test-Path $psqlExe)) {
    throw "PostgreSQL 16 psql.exe not found at $psqlExe. Please install PostgreSQL 16 first."
}

# Load persisted User environment variables if current session lacks them
foreach ($varName in @("PINNACLE_PG_ADMIN_CONN", "PINNACLE_PG_APP_CONN", "PINNACLE_OUTLET_PG_CONN")) {
    $val = [Environment]::GetEnvironmentVariable($varName, "Process")
    if ([string]::IsNullOrWhiteSpace($val)) {
        $userVal = [Environment]::GetEnvironmentVariable($varName, "User")
        if (-not [string]::IsNullOrWhiteSpace($userVal)) {
            [Environment]::SetEnvironmentVariable($varName, $userVal, "Process")
        }
    }
}

$pgAdminConn = [Environment]::GetEnvironmentVariable("PINNACLE_PG_ADMIN_CONN", "Process")
$pgAppConn = [Environment]::GetEnvironmentVariable("PINNACLE_PG_APP_CONN", "Process")
if ([string]::IsNullOrWhiteSpace($pgAdminConn) -or [string]::IsNullOrWhiteSpace($pgAppConn)) {
    throw "PINNACLE_PG_ADMIN_CONN and PINNACLE_PG_APP_CONN are not set. Run './scripts/setup-postgres.ps1' first."
}

# Normalize Control Plane connections to pinnacle_control (instead of test DB) while preserving credentials
$adminBuilder = New-Object System.Data.Common.DbConnectionStringBuilder
$adminBuilder.ConnectionString = $pgAdminConn
$adminBuilder["Database"] = "pinnacle_control"
$cpAdminConn = $adminBuilder.ConnectionString

$appBuilder = New-Object System.Data.Common.DbConnectionStringBuilder
$appBuilder.ConnectionString = $pgAppConn
$appBuilder["Database"] = "pinnacle_control"
$cpAppConn = $appBuilder.ConnectionString

# Ensure pinnacle_outlet DB exists for LocalQrHost / OutletService Phase 1-3 + Vertical POS features
$pgUser = [string]$adminBuilder["Username"]
$pgPass = [string]$adminBuilder["Password"]
$pgHost = if ($adminBuilder.ContainsKey("Host")) { [string]$adminBuilder["Host"] } else { "localhost" }
$pgPort = if ($adminBuilder.ContainsKey("Port")) { [string]$adminBuilder["Port"] } else { "5432" }

$env:PGPASSWORD = $pgPass
try {
    $existsOutlet = & $psqlExe -h $pgHost -p $pgPort -U $pgUser -d postgres -tAc "SELECT 1 FROM pg_database WHERE datname = 'pinnacle_outlet'"
    if ($existsOutlet -ne "1") {
        & $psqlExe -h $pgHost -p $pgPort -U $pgUser -d postgres -v ON_ERROR_STOP=1 -c "CREATE DATABASE pinnacle_outlet;" | Out-Null
    }
}
finally {
    $env:PGPASSWORD = $null
}

$outletBuilder = New-Object System.Data.Common.DbConnectionStringBuilder
$outletBuilder.ConnectionString = $pgAdminConn
$outletBuilder["Database"] = "pinnacle_outlet"
$outletPgConn = $outletBuilder.ConnectionString

# Stop any prior live PINNACLE processes
$stopScript = Join-Path $PSScriptRoot "stop-pinnacle-live.ps1"
if (Test-Path $stopScript) {
    & powershell -NoProfile -ExecutionPolicy Bypass -File $stopScript | Out-Null
}

# Ensure builds exist
if (-not $SkipBuild) {
    Write-Host "Building .NET Release binaries..." -ForegroundColor Cyan
    & $dotnetExe build (Join-Path $repoRoot "Pinnacle.sln") --no-restore -c Release -m:1 | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "dotnet build failed." }

    foreach ($spa in @("src\cloud\admin-portal", "src\cloud\client-portal", "src\guest-qr")) {
        $spaDir = Join-Path $repoRoot $spa
        if (-not (Test-Path (Join-Path $spaDir "dist\index.html"))) {
            Write-Host "Building SPA in $spa..." -ForegroundColor Cyan
            Push-Location $spaDir
            try {
                & npm run build | Out-Host
                if ($LASTEXITCODE -ne 0) { throw "npm run build failed in $spa" }
            } finally {
                Pop-Location
            }
        }
    }
}

# Prepare runtime directories
$keysDir = Join-Path $RuntimeRoot "keys"
$dataDir = Join-Path $RuntimeRoot "outlet-data"
$logsDir = Join-Path $RuntimeRoot "logs"
$artifactsDir = Join-Path $RuntimeRoot "artifacts"
$apksDir = Join-Path $artifactsDir "apks"
$downloadsDir = Join-Path $artifactsDir "downloads"
$cpBin = Join-Path $repoRoot "src\cloud\Pinnacle.ControlPlane\bin\Release\net8.0"
$qrBin = Join-Path $repoRoot "src\local-hub\Pinnacle.LocalQrHost\bin\Release\net8.0"
$hubBin = Join-Path $repoRoot "src\local-hub\Pinnacle.OutletService\bin\Release\net8.0"
$relayBin = Join-Path $repoRoot "src\cloud\Pinnacle.EdgeRelay\bin\Release\net8.0"

foreach ($d in @($RuntimeRoot, $keysDir, $dataDir, $logsDir, $apksDir, $downloadsDir)) {
    New-Item -ItemType Directory -Path $d -Force | Out-Null
}

# Copy guest-qr SPA into LocalQrHost wwwroot and client-portal SPA into ControlPlane wwwroot
$qrWwwroot = Join-Path $qrBin "wwwroot"
if (Test-Path $qrWwwroot) { Remove-Item -Recurse -Force $qrWwwroot }
Copy-Item -Recurse -Force (Join-Path $repoRoot "src\guest-qr\dist") $qrWwwroot

$cpWwwroot = Join-Path $cpBin "wwwroot"
if (Test-Path $cpWwwroot) { Remove-Item -Recurse -Force $cpWwwroot }
Copy-Item -Recurse -Force (Join-Path $repoRoot "src\cloud\client-portal\dist") $cpWwwroot

# Stage Android APKs & Windows Master Client Setup ZIP for Stage 6 downloads
$apkMap = @{
    "app-captain"    = "app-captain-release-signed.apk"
    "app-kds"        = "app-kds-release-signed.apk"
    "app-owner"      = "app-owner-release-signed.apk"
    "app-manager"    = "app-manager-release-signed.apk"
    "app-attendance" = "app-attendance-release-signed.apk"
}
foreach ($kv in $apkMap.GetEnumerator()) {
    $srcApk = Join-Path $repoRoot "src\android\$($kv.Key)\build\outputs\apk\debug\$($kv.Key)-debug.apk"
    if (Test-Path $srcApk) {
        Copy-Item -Force $srcApk (Join-Path $apksDir $kv.Value)
    }
}

$clientZipPath = Join-Path $downloadsDir "PINNACLE-Restaurant-Client-Setup.zip"
$zipStage = Join-Path $RuntimeRoot "zip-stage"
if (Test-Path $zipStage) { Remove-Item -Recurse -Force $zipStage }
New-Item -ItemType Directory -Path (Join-Path $zipStage "LocalQrHost") -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $zipStage "OutletService") -Force | Out-Null
Copy-Item -Recurse -Force (Join-Path $qrBin "*") (Join-Path $zipStage "LocalQrHost")
Copy-Item -Recurse -Force (Join-Path $hubBin "*") (Join-Path $zipStage "OutletService")
@"
@echo off
title PINNACLE Local Outlet Master POS
start "PINNACLE LocalQrHost" cmd /k "cd /d %~dp0LocalQrHost && set ASPNETCORE_URLS=http://127.0.0.1:5080 && dotnet Pinnacle.LocalQrHost.dll"
timeout /t 2 /nobreak >nul
start http://127.0.0.1:5080/local-pos/
"@ | Set-Content (Join-Path $zipStage "Start-PINNACLE-Client.cmd") -Encoding ASCII
if (Test-Path $clientZipPath) { Remove-Item -Force $clientZipPath }
Compress-Archive -Path (Join-Path $zipStage "*") -DestinationPath $clientZipPath -Force
Remove-Item -Recurse -Force $zipStage

# Persist Control Plane EC-256 JWT PEM + Ed25519 licensing keypair across restarts
$jwtPemPath = Join-Path $keysDir "controlplane-jwt-ec256.pem"
if (-not (Test-Path $jwtPemPath)) {
    $ec = [System.Security.Cryptography.ECDsa]::Create([System.Security.Cryptography.ECCurve]::CreateFromFriendlyName("nistP256"))
    try {
        $pem = $ec.ExportECPrivateKeyPem()
        [System.IO.File]::WriteAllText($jwtPemPath, $pem, [System.Text.Encoding]::ASCII)
    } finally {
        $ec.Dispose()
    }
}

$edKeysFile = Join-Path $keysDir "ed25519-license.json"
if (-not (Test-Path $edKeysFile)) {
    $secDll = Join-Path $cpBin "Pinnacle.Security.dll"
    $bcDll = Join-Path $cpBin "BouncyCastle.Cryptography.dll"
    Add-Type -Path $bcDll
    Add-Type -Path (Join-Path $cpBin "Pinnacle.Domain.dll")
    Add-Type -Path $secDll
    $kp = [Pinnacle.Security.Licensing.Ed25519LicenseAuthority]::GenerateKeyPair()
    @{
        priv = [Convert]::ToBase64String($kp.PrivateKey32)
        pub  = [Convert]::ToBase64String($kp.PublicKey32)
    } | ConvertTo-Json | Set-Content -Path $edKeysFile -Encoding UTF8
}
$edKeys = Get-Content -Path $edKeysFile -Raw | ConvertFrom-Json

# Persist default Outlet Tenant & Outlet IDs
$identityFile = Join-Path $RuntimeRoot "outlet-identity.json"
if (-not (Test-Path $identityFile)) {
    @{
        tenantId = [Guid]::NewGuid().ToString()
        outletId = [Guid]::NewGuid().ToString()
    } | ConvertTo-Json | Set-Content -Path $identityFile -Encoding UTF8
}
$outletIdentity = Get-Content -Path $identityFile -Raw | ConvertFrom-Json

$pids = [System.Collections.Generic.List[hashtable]]::new()

function Start-BgProcess([string]$Name, [string]$FilePath, [string[]]$ArgumentList, [string]$WorkingDir, [hashtable]$EnvMap) {
    $outLog = Join-Path $logsDir "$Name.out.log"
    $errLog = Join-Path $logsDir "$Name.err.log"
    if (Test-Path $outLog) { Remove-Item -Force $outLog }
    if (Test-Path $errLog) { Remove-Item -Force $errLog }

    $oldEnv = @{}
    foreach ($k in $EnvMap.Keys) {
        $oldEnv[$k] = [Environment]::GetEnvironmentVariable($k, "Process")
        [Environment]::SetEnvironmentVariable($k, [string]$EnvMap[$k], "Process")
    }
    try {
        $p = Start-Process -FilePath $FilePath -ArgumentList $ArgumentList -WorkingDirectory $WorkingDir -RedirectStandardOutput $outLog -RedirectStandardError $errLog -WindowStyle Hidden -PassThru
        $pids.Add(@{ name = $Name; pid = $p.Id; outLog = $outLog; errLog = $errLog })
    }
    finally {
        foreach ($k in $EnvMap.Keys) {
            [Environment]::SetEnvironmentVariable($k, $oldEnv[$k], "Process")
        }
    }
}

Write-Host "Starting PINNACLE services..." -ForegroundColor Cyan

Start-BgProcess -Name "control-plane" -FilePath $dotnetExe -ArgumentList @("Pinnacle.ControlPlane.dll") -WorkingDir $cpBin -EnvMap @{
    ASPNETCORE_URLS                  = "http://127.0.0.1:5050"
    PINNACLE_PG_ADMIN_CONN           = $cpAdminConn
    PINNACLE_PG_APP_CONN             = $cpAppConn
    PINNACLE_CONTROLPLANE_JWT_PEM_FILE = $jwtPemPath
    PINNACLE_LICENSE_ED25519_PRIV_B64 = $edKeys.priv
    PINNACLE_LICENSE_ED25519_PUB_B64  = $edKeys.pub
    PINNACLE_ARTIFACTS_DIR           = $artifactsDir
}

Start-BgProcess -Name "local-qr-host" -FilePath $dotnetExe -ArgumentList @("Pinnacle.LocalQrHost.dll") -WorkingDir $qrBin -EnvMap @{
    ASPNETCORE_URLS           = "http://127.0.0.1:5080"
    PINNACLE_OUTLET_TENANT_ID = $outletIdentity.tenantId
    PINNACLE_OUTLET_ID        = $outletIdentity.outletId
    PINNACLE_MENU_DATA_DIR    = $dataDir
    PINNACLE_CONTROLPLANE_URL = "http://127.0.0.1:5050"
    PINNACLE_OUTLET_PG_CONN   = $outletPgConn
}

Start-BgProcess -Name "outlet-hub" -FilePath $dotnetExe -ArgumentList @("Pinnacle.OutletService.dll") -WorkingDir $hubBin -EnvMap @{
    PINNACLE_HUB_PORT         = "5443"
    PINNACLE_OUTLET_TENANT_ID = $outletIdentity.tenantId
    PINNACLE_OUTLET_ID        = $outletIdentity.outletId
    PINNACLE_OUTLET_PG_CONN   = $outletPgConn
}

Start-BgProcess -Name "edge-relay" -FilePath $dotnetExe -ArgumentList @("Pinnacle.EdgeRelay.dll") -WorkingDir $relayBin -EnvMap @{
    ASPNETCORE_URLS = "http://127.0.0.1:5090"
}

Start-BgProcess -Name "local-gateway" -FilePath $nodeExe -ArgumentList @((Join-Path $PSScriptRoot "local-gateway.mjs")) -WorkingDir $repoRoot -EnvMap @{
    PINNACLE_CLIENT_DIST              = (Join-Path $repoRoot "src\cloud\client-portal\dist")
    PINNACLE_ADMIN_DIST               = (Join-Path $repoRoot "src\cloud\admin-portal\dist")
    PINNACLE_CONTROLPLANE_INTERNAL_PORT = "5050"
    PINNACLE_LOCAL_QR_PORT            = "5080"
    PINNACLE_EDGE_RELAY_PORT          = "5090"
    PINNACLE_CLIENT_GATEWAY_PORT      = "5000"
    PINNACLE_ADMIN_GATEWAY_PORT       = "5500"
}

@{
    startedAtUtc = [DateTime]::UtcNow.ToString("o")
    runtimeRoot  = $RuntimeRoot
    processes    = $pids
} | ConvertTo-Json -Depth 4 | Set-Content -Path (Join-Path $RuntimeRoot "pids.json") -Encoding UTF8

# Wait for HTTP health checks
$checks = @(
    @{ Name = "ControlPlane (internal)"; Url = "http://127.0.0.1:5050/health" },
    @{ Name = "LocalQrHost"; Url = "http://127.0.0.1:5080/health" },
    @{ Name = "Client & Guest Gateway"; Url = "http://127.0.0.1:5000/health" },
    @{ Name = "Isolated Admin Gateway"; Url = "http://127.0.0.1:5500/health" }
)

foreach ($chk in $checks) {
    $ok = $false
    for ($i = 0; $i -lt 30; $i++) {
        try {
            $resp = Invoke-WebRequest -Uri $chk.Url -UseBasicParsing -TimeoutSec 2
            if ($resp.StatusCode -eq 200) { $ok = $true; break }
        } catch {
            Start-Sleep -Milliseconds 500
        }
    }
    if (-not $ok) {
        throw "$($chk.Name) failed health check at $($chk.Url). Check logs in $logsDir"
    }
}

$pinPath = Join-Path $dataDir "owner-pin.txt"
$menuStudioPin = if (Test-Path $pinPath) { (Get-Content -Path $pinPath -Raw).Trim() } else { "see $pinPath" }

Write-Host ""
Write-Host "PINNACLE COMPLETE LIVE SYSTEM IS RUNNING!" -ForegroundColor Green
Write-Host "  Client Portal (Public & Owner):   http://localhost:5000/" -ForegroundColor Cyan
Write-Host "  Isolated Admin Operations Portal: http://localhost:5500/" -ForegroundColor Yellow
Write-Host "  Local Master POS & Sync:          http://localhost:5080/local-pos/" -ForegroundColor Cyan
Write-Host "  Token Display Board:              http://localhost:5080/local-pos/token-display" -ForegroundColor Cyan
Write-Host "  Bulk Menu Studio (PIN: $menuStudioPin): http://localhost:5080/menu-studio/" -ForegroundColor Cyan
Write-Host "  Guest QR Table Menu:              http://localhost:5080/guest/" -ForegroundColor Cyan
Write-Host "  Commission-Free Direct Order:     http://localhost:5080/direct-order/" -ForegroundColor Cyan
Write-Host "  Local Hub mTLS gRPC Endpoint:     https://localhost:5443" -ForegroundColor Cyan
Write-Host "  Edge Relay Service:               http://localhost:5090" -ForegroundColor Cyan
Write-Host "  Logs & Runtime State:             $RuntimeRoot" -ForegroundColor DarkGray
Write-Host "  Stop all services:                powershell -ExecutionPolicy Bypass -File ./scripts/stop-pinnacle-live.ps1" -ForegroundColor DarkGray
