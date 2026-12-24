<#
.SYNOPSIS
    Starts the complete PINNACLE system locally on Windows for live testing.
    Stages web assets, downloadable APKs/setup zip, cryptographic keys, PostgreSQL outlet schema,
    and launches ControlPlane, LocalQrHost, OutletService (mTLS), EdgeRelay, and the Local Gateway.
#>
[CmdletBinding()]
param(
    [switch]$SkipBuild,
    [switch]$RebuildInstaller,
    [switch]$Wait,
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
    throw "PostgreSQL 16 psql.exe not found at $psqlExe."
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

function Parse-PgConn([string]$connStr) {
    $map = @{}
    foreach ($part in ($connStr -split ';')) {
        if ([string]::IsNullOrWhiteSpace($part)) { continue }
        $idx = $part.IndexOf('=')
        if ($idx -gt 0) {
            $k = $part.Substring(0, $idx).Trim().ToLowerInvariant()
            $v = $part.Substring($idx + 1).Trim()
            $map[$k] = $v
        }
    }
    return $map
}

function Build-PgConn([hashtable]$map, [string]$dbName) {
    $copy = @{}
    foreach ($k in $map.Keys) { $copy[$k] = $map[$k] }
    $copy["database"] = $dbName
    $hostVal = if ($copy.ContainsKey("host")) { $copy["host"] } else { "localhost" }
    $portVal = if ($copy.ContainsKey("port")) { $copy["port"] } else { "5432" }
    $userVal = if ($copy.ContainsKey("username")) { $copy["username"] } elseif ($copy.ContainsKey("user id")) { $copy["user id"] } else { "postgres" }
    $passVal = if ($copy.ContainsKey("password")) { $copy["password"] } else { "" }
    return "Host=$hostVal;Port=$portVal;Database=$dbName;Username=$userVal;Password=$passVal"
}

$adminParts = Parse-PgConn $pgAdminConn
$appParts = Parse-PgConn $pgAppConn
$cpAdminConn = Build-PgConn $adminParts "pinnacle_control"
$cpAppConn = Build-PgConn $appParts "pinnacle_control"
$outletPgConn = Build-PgConn $adminParts "pinnacle_outlet"

$pgHost = if ($adminParts.ContainsKey("host") -and -not [string]::IsNullOrWhiteSpace($adminParts["host"])) { $adminParts["host"] } else { "localhost" }
$pgPort = if ($adminParts.ContainsKey("port") -and -not [string]::IsNullOrWhiteSpace($adminParts["port"])) { $adminParts["port"] } else { "5432" }
$pgUser = if ($adminParts.ContainsKey("username") -and -not [string]::IsNullOrWhiteSpace($adminParts["username"])) { $adminParts["username"] } else { "postgres" }
$pgPass = if ($adminParts.ContainsKey("password")) { $adminParts["password"] } else { "" }

# Ensure pinnacle_outlet DB exists for LocalQrHost / OutletService
$env:PGPASSWORD = $pgPass
try {
    $existsOutlet = & $psqlExe -h $pgHost -p $pgPort -U $pgUser -d postgres -t -A -c "SELECT 1 FROM pg_database WHERE datname = 'pinnacle_outlet'"
    if ($LASTEXITCODE -ne 0) { throw "Failed checking PostgreSQL database pinnacle_outlet." }
    if (($existsOutlet -join "").Trim() -ne "1") {
        & $psqlExe -h $pgHost -p $pgPort -U $pgUser -d postgres -v ON_ERROR_STOP=1 -c "CREATE DATABASE pinnacle_outlet;" | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "Failed creating PostgreSQL database pinnacle_outlet." }
        Write-Host "Created PostgreSQL database 'pinnacle_outlet'." -ForegroundColor Cyan
    }
}
finally {
    $env:PGPASSWORD = $null
}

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

$desktopSetupExe = Join-Path $downloadsDir "PINNACLE-Desktop-Setup.exe"
$clientZipPath = Join-Path $downloadsDir "PINNACLE-Restaurant-Client-Setup.zip"
if ($RebuildInstaller -or -not (Test-Path $desktopSetupExe) -or -not (Test-Path $clientZipPath)) {
    Write-Host "Building native Windows Desktop Setup & Portable Download Pack..." -ForegroundColor Cyan
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot "Build-DesktopInstaller.ps1") -OutputDownloadsDir $downloadsDir
    if ($LASTEXITCODE -ne 0) { throw "Build-DesktopInstaller.ps1 failed." }
}

$syncManifestPath = Join-Path $RuntimeRoot "artifacts-manifest.json"
$manifestItems = @()
foreach ($artFile in (@(Get-ChildItem -Path $downloadsDir -File -ErrorAction SilentlyContinue) + @(Get-ChildItem -Path $apksDir -File -ErrorAction SilentlyContinue))) {
    $hash = (Get-FileHash -Path $artFile.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    $manifestItems += @{ fileName = $artFile.Name; sha256 = $hash }
}
@{ artifacts = $manifestItems } | ConvertTo-Json -Depth 3 | Set-Content -Path $syncManifestPath -Encoding UTF8
$env:PINNACLE_PG_ADMIN_CONN = $cpAdminConn
$env:PINNACLE_PG_APP_CONN = $cpAppConn
$env:PINNACLE_MANIFEST_FILE = $syncManifestPath
$env:PINNACLE_CONTROLPLANE_JWT_PEM_FILE = $jwtPemPath
Push-Location $cpBin
try {
    & $dotnetExe Pinnacle.ControlPlane.dll --sync-checksums | Out-Null
} finally {
    Pop-Location
    Remove-Item Env:PINNACLE_MANIFEST_FILE -ErrorAction SilentlyContinue
}

# Persist Control Plane EC-256 JWT PEM + Ed25519 licensing keypair across restarts
$jwtPemPath = Join-Path $keysDir "controlplane-jwt-ec256.pem"
if (-not (Test-Path $jwtPemPath)) {
    $pemOut = & $nodeExe -e "const c=require('node:crypto'); const ec=c.generateKeyPairSync('ec',{namedCurve:'prime256v1'}); process.stdout.write(ec.privateKey.export({type:'sec1',format:'pem'}));"
    if ($LASTEXITCODE -ne 0) { throw "Failed generating EC-256 JWT PEM." }
    [System.IO.File]::WriteAllText($jwtPemPath, ($pemOut -join "`n"), [System.Text.Encoding]::ASCII)
}

$edKeysFile = Join-Path $keysDir "ed25519-license.json"
if (-not (Test-Path $edKeysFile)) {
    $edJson = & $nodeExe -e "const c=require('node:crypto'); const ed=c.generateKeyPairSync('ed25519'); const priv=ed.privateKey.export({type:'pkcs8',format:'der'}).subarray(-32); const pub=ed.publicKey.export({type:'spki',format:'der'}).subarray(-32); process.stdout.write(JSON.stringify({priv:priv.toString('base64'),pub:pub.toString('base64')}));"
    if ($LASTEXITCODE -ne 0) { throw "Failed generating Ed25519 license keypair." }
    [System.IO.File]::WriteAllText($edKeysFile, $edJson, [System.Text.Encoding]::UTF8)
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

if ($Wait) {
    Write-Host "Running in foreground supervisor mode (-Wait). Press Ctrl+C or run stop-pinnacle-live.ps1 to stop." -ForegroundColor DarkGray
    try {
        while ($true) {
            Start-Sleep -Seconds 2
            $alive = $false
            foreach ($entry in $pids) {
                if (Get-Process -Id ([int]$entry.pid) -ErrorAction SilentlyContinue) {
                    $alive = $true
                    break
                }
            }
            if (-not $alive) { break }
        }
    }
    finally {
        foreach ($entry in $pids) {
            Stop-Process -Id ([int]$entry.pid) -Force -ErrorAction SilentlyContinue
        }
    }
}
