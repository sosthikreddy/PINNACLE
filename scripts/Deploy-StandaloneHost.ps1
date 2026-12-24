<#
.SYNOPSIS
    Publishes and hosts the complete PINNACLE Cloud Platform (Customer Website + Portal, Isolated Admin Dashboard,
    ControlPlane API, Edge Relay, and Signed Download Pack including PINNACLE-Desktop-Setup.exe) in a standalone
    directory completely separate from the source repository.

    Leaves ports :5080 and :5443 free so the customer can download and install PINNACLE-Desktop-Setup.exe
    from the hosted Customer Portal and run the Desktop App natively without port conflicts.
#>
[CmdletBinding()]
param(
    [string]$HostRoot = "C:\Users\DELL\Desktop\THE APP\PINNACLE-Live-Host",
    [switch]$RebuildDesktopInstaller = $false,
    [switch]$SkipSpaBuild = $false,
    [switch]$NoStart = $false
)

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$env:DOTNET_CLI_DO_NOT_USE_MSBUILD_SERVER = "1"
$env:MSBUILDDISABLENODEREUSE = "1"

function Ensure-Dir([string]$path) {
    if (-not (Test-Path $path)) {
        New-Item -ItemType Directory -Path $path -Force | Out-Null
    }
}

function Copy-Clean([string]$src, [string]$dst) {
    if (Test-Path $dst) {
        Remove-Item -Recurse -Force $dst
    }
    Ensure-Dir $dst
    Copy-Item -Path (Join-Path $src "*") -Destination $dst -Recurse -Force
}

Write-Host "==================================================================" -ForegroundColor Cyan
Write-Host " PINNACLE Standalone External Host Deployer" -ForegroundColor Cyan
Write-Host " Source Repo : $repoRoot" -ForegroundColor Gray
Write-Host " Host Target : $HostRoot" -ForegroundColor Gray
Write-Host "==================================================================" -ForegroundColor Cyan

# Stop any previously running host processes cleanly before overwriting binaries
$existingStop = Join-Path $HostRoot "stop-host.ps1"
if (Test-Path $existingStop) {
    & powershell -NoProfile -ExecutionPolicy Bypass -File $existingStop -HostRoot $HostRoot | Out-Null
}
$repoStop = Join-Path $PSScriptRoot "stop-pinnacle-live.ps1"
if (Test-Path $repoStop) {
    & powershell -NoProfile -ExecutionPolicy Bypass -File $repoStop | Out-Null
}

$cloudDir       = Join-Path $HostRoot "cloud-platform"
$cpDir          = Join-Path $cloudDir "control-plane"
$erDir          = Join-Path $cloudDir "edge-relay"
$clientDistDir  = Join-Path $cloudDir "client-portal-dist"
$adminDistDir   = Join-Path $cloudDir "admin-portal-dist"
$artifactsDir   = Join-Path $cloudDir "artifacts"
$downloadsDir   = Join-Path $artifactsDir "downloads"
$apksDir        = Join-Path $artifactsDir "apks"
$gatewayDir     = Join-Path $HostRoot "gateway"
$keysDir        = Join-Path $HostRoot "keys"
$logsDir        = Join-Path $HostRoot "logs"

foreach ($d in @($HostRoot, $cloudDir, $cpDir, $erDir, $clientDistDir, $adminDistDir, $artifactsDir, $downloadsDir, $apksDir, $gatewayDir, $keysDir, $logsDir)) {
    Ensure-Dir $d
}

# 1. Build Vite SPAs cleanly so standalone host serves latest UI assets
if (-not $SkipSpaBuild) {
    Write-Host "`n[1/5] Building Customer Portal & Isolated Admin SPAs..." -ForegroundColor Yellow
    foreach ($fe in @("src\cloud\client-portal", "src\cloud\admin-portal", "src\guest-qr")) {
        $feDir = Join-Path $repoRoot $fe
        Push-Location $feDir
        try {
            if (-not (Test-Path (Join-Path $feDir "node_modules"))) {
                & npm ci --no-audit --no-fund
                if ($LASTEXITCODE -ne 0) { throw "npm ci failed in $fe" }
            }
            & npm run build
            if ($LASTEXITCODE -ne 0) { throw "npm run build failed in $fe" }
        } finally {
            Pop-Location
        }
    }
}

Copy-Clean (Join-Path $repoRoot "src\cloud\client-portal\dist") $clientDistDir
Copy-Clean (Join-Path $repoRoot "src\cloud\admin-portal\dist") $adminDistDir

# 2. Publish self-contained .NET 8 Cloud ControlPlane + EdgeRelay
Write-Host "`n[2/5] Publishing ControlPlane & EdgeRelay (win-x64 self-contained)..." -ForegroundColor Yellow
$cpProj = Join-Path $repoRoot "src\cloud\Pinnacle.ControlPlane\Pinnacle.ControlPlane.csproj"
& dotnet publish $cpProj -c Release -r win-x64 --self-contained true --disable-build-servers -m:1 `
    -p:TreatWarningsAsErrors=false -p:DebugType=None -p:DebugSymbols=false -p:SatelliteResourceLanguages=en `
    -o $cpDir
if ($LASTEXITCODE -ne 0) { throw "Failed publishing Pinnacle.ControlPlane" }

$erProj = Join-Path $repoRoot "src\cloud\Pinnacle.EdgeRelay\Pinnacle.EdgeRelay.csproj"
& dotnet publish $erProj -c Release -r win-x64 --self-contained true --disable-build-servers -m:1 `
    -p:TreatWarningsAsErrors=false -p:DebugType=None -p:DebugSymbols=false -p:SatelliteResourceLanguages=en `
    -o $erDir
if ($LASTEXITCODE -ne 0) { throw "Failed publishing Pinnacle.EdgeRelay" }

# 3. Stage Signed Download Pack (PINNACLE-Desktop-Setup.exe + Portable ZIP + 5 Android APKs)
Write-Host "`n[3/5] Staging Signed Software Download Pack..." -ForegroundColor Yellow
$liveDlCache = Join-Path $env:LOCALAPPDATA "PINNACLE\Live\artifacts\downloads"
$cachedSetupExe = Join-Path $liveDlCache "PINNACLE-Desktop-Setup.exe"
$cachedSetupZip = Join-Path $liveDlCache "PINNACLE-Restaurant-Client-Setup.zip"

if ($RebuildDesktopInstaller -or -not (Test-Path $cachedSetupExe) -or -not (Test-Path $cachedSetupZip)) {
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot "Build-DesktopInstaller.ps1") -OutputDownloadsDir $downloadsDir
    if ($LASTEXITCODE -ne 0) { throw "Build-DesktopInstaller.ps1 failed" }
} else {
    Copy-Item -Force $cachedSetupExe (Join-Path $downloadsDir "PINNACLE-Desktop-Setup.exe")
    Copy-Item -Force $cachedSetupZip (Join-Path $downloadsDir "PINNACLE-Restaurant-Client-Setup.zip")
}

$signedApkSource = "C:\Users\DELL\Desktop\THE APP\installers\android-apks\release-signed"
$apkNames = @(
    "app-captain-release-signed.apk",
    "app-kds-release-signed.apk",
    "app-owner-release-signed.apk",
    "app-manager-release-signed.apk",
    "app-attendance-release-signed.apk"
)
foreach ($apk in $apkNames) {
    $cand1 = Join-Path $signedApkSource $apk
    $cand2 = Join-Path $env:LOCALAPPDATA "PINNACLE\Live\artifacts\apks\$apk"
    $mod = ($apk -replace '^app-', '' -replace '-release-signed\.apk$', '')
    $cand3 = Join-Path $repoRoot "src\android\app-$mod\build\outputs\apk\debug\app-$mod-debug.apk"
    if (Test-Path $cand1) {
        Copy-Item -Force $cand1 (Join-Path $apksDir $apk)
    } elseif (Test-Path $cand2) {
        Copy-Item -Force $cand2 (Join-Path $apksDir $apk)
    } elseif (Test-Path $cand3) {
        Copy-Item -Force $cand3 (Join-Path $apksDir $apk)
    }
}

# 4. Preserve cryptographic signing keys (reuse existing keypair if present, else generate fresh)
Write-Host "`n[4/5] Verifying Cryptographic Keys ($keysDir)..." -ForegroundColor Yellow
$cpExe = Join-Path $cpDir "Pinnacle.ControlPlane.exe"
$jwtPem = Join-Path $keysDir "controlplane-jwt-ec256.pem"
$edJson = Join-Path $keysDir "license-ed25519.json"
$bsSecretFile = Join-Path $keysDir "admin-bootstrap-secret.txt"
$prevKeysDir = "C:\Users\DELL\Desktop\THE APP\installers\keys"

if (-not (Test-Path $bsSecretFile)) {
    $bsBytes = New-Object byte[] 24
    [System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bsBytes)
    $bsSecretHex = ([System.BitConverter]::ToString($bsBytes) -replace '-', '').ToLowerInvariant()
    [System.IO.File]::WriteAllText($bsSecretFile, $bsSecretHex, [System.Text.Encoding]::ASCII)
}

if (-not (Test-Path $jwtPem)) {
    $prevJwt = Join-Path $prevKeysDir "controlplane-jwt-ec256.pem"
    if (Test-Path $prevJwt) {
        Copy-Item -Force $prevJwt $jwtPem
    } else {
        $pemLines = & $cpExe --generate-ec256-pem
        if ($LASTEXITCODE -ne 0) { throw "Failed generating EC-256 JWT PEM" }
        [System.IO.File]::WriteAllText($jwtPem, (($pemLines -join "`n").Trim() + "`n"), [System.Text.Encoding]::ASCII)
    }
}
if (-not (Test-Path $edJson)) {
    $prevEd = Join-Path $prevKeysDir "license-ed25519.json"
    if (Test-Path $prevEd) {
        Copy-Item -Force $prevEd $edJson
    } else {
        $edOut = & $cpExe --generate-ed25519-keypair
        if ($LASTEXITCODE -ne 0) { throw "Failed generating Ed25519 keypair" }
        [System.IO.File]::WriteAllText($edJson, ($edOut -join "`n"), [System.Text.Encoding]::UTF8)
    }
}

# 5. Write Isolated Dual-Stack Gateway & Host Operational Scripts
Write-Host "`n[5/5] Writing Standalone Gateway & Start/Stop Scripts..." -ForegroundColor Yellow

$gatewayJs = @'
import http from "node:http";
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const hostRoot = path.resolve(__dirname, "..");

const CLIENT_DIST = process.env.PINNACLE_CLIENT_DIST || path.join(hostRoot, "cloud-platform", "client-portal-dist");
const ADMIN_DIST = process.env.PINNACLE_ADMIN_DIST || path.join(hostRoot, "cloud-platform", "admin-portal-dist");
const CONTROL_PLANE_PORT = Number(process.env.PINNACLE_CONTROLPLANE_INTERNAL_PORT || 5050);
const LOCAL_QR_PORT = Number(process.env.PINNACLE_LOCAL_QR_PORT || 5080);
const EDGE_RELAY_PORT = Number(process.env.PINNACLE_EDGE_RELAY_PORT || 5090);
const CLIENT_GATEWAY_PORT = Number(process.env.PINNACLE_CLIENT_GATEWAY_PORT || 5000);
const ADMIN_GATEWAY_PORT = Number(process.env.PINNACLE_ADMIN_GATEWAY_PORT || 5500);

const MIME_TYPES = {
  ".html": "text/html; charset=utf-8",
  ".js": "application/javascript; charset=utf-8",
  ".mjs": "application/javascript; charset=utf-8",
  ".css": "text/css; charset=utf-8",
  ".json": "application/json; charset=utf-8",
  ".svg": "image/svg+xml",
  ".png": "image/png",
  ".ico": "image/x-icon",
  ".webp": "image/webp",
  ".txt": "text/plain; charset=utf-8",
  ".woff2": "font/woff2"
};

function serveSpaStatic(rootDir, urlPath, res, extraHeaders) {
  const safePath = decodeURIComponent(urlPath.split("?")[0]).replace(/^\/+/, "");
  let target = path.resolve(rootDir, safePath || "index.html");
  const rootResolved = path.resolve(rootDir);

  if (!target.startsWith(rootResolved)) {
    res.writeHead(403, extraHeaders);
    res.end("Forbidden");
    return;
  }

  if (!fs.existsSync(target) || fs.statSync(target).isDirectory()) {
    const ext = path.extname(target);
    if (ext && ext !== ".html") {
      res.writeHead(404, extraHeaders);
      res.end("Not Found");
      return;
    }
    target = path.join(rootResolved, "index.html");
  }

  if (!fs.existsSync(target)) {
    res.writeHead(404, extraHeaders);
    res.end("Missing static bundle: " + target);
    return;
  }

  const ext = path.extname(target).toLowerCase();
  res.writeHead(200, { ...extraHeaders, "Content-Type": MIME_TYPES[ext] || "application/octet-stream" });
  fs.createReadStream(target).pipe(res);
}

function proxyRequest(req, res, targetPort, targetPath, extraReqHeaders = {}, extraResHeaders = {}) {
  const headers = {
    ...req.headers,
    host: req.headers.host || `127.0.0.1:${CLIENT_GATEWAY_PORT}`,
    "x-forwarded-proto": "http",
    "x-real-ip": req.socket.remoteAddress || "127.0.0.1",
    ...extraReqHeaders
  };

  const upstream = http.request(
    { hostname: "127.0.0.1", port: targetPort, path: targetPath, method: req.method, headers },
    (upRes) => {
      res.writeHead(upRes.statusCode || 502, { ...upRes.headers, ...extraResHeaders });
      upRes.pipe(res);
    }
  );

  upstream.on("error", (err) => {
    if (!res.headersSent) {
      res.writeHead(502, { "Content-Type": "application/json", ...extraResHeaders });
    }
    res.end(JSON.stringify({ error: "UPSTREAM_UNAVAILABLE", message: err.message }));
  });

  req.pipe(upstream);
}

const LOCAL_SPA_PREFIXES = ["/guest", "/menu-studio", "/local-pos", "/direct-order", "/install-apps"];

function handleClientRequest(req, res) {
  const rawUrl = req.url || "/";
  const qIdx = rawUrl.indexOf("?");
  const pathname = qIdx >= 0 ? rawUrl.slice(0, qIdx) : rawUrl;
  const search = qIdx >= 0 ? rawUrl.slice(qIdx) : "";

  const secHeaders = {
    "X-Content-Type-Options": "nosniff",
    "X-Frame-Options": "DENY",
    "Referrer-Policy": "strict-origin-when-cross-origin"
  };

  if (pathname === "/api/v1/admin" || pathname.startsWith("/api/v1/admin/")) {
    res.writeHead(404, secHeaders);
    res.end();
    return;
  }

  if (pathname.startsWith("/downloads/") || pathname.startsWith("/apks/")) {
    res.writeHead(403, secHeaders);
    res.end();
    return;
  }

  if (pathname === "/owner-dashboard") {
    res.writeHead(302, { ...secHeaders, Location: "/portal/dashboard" });
    res.end();
    return;
  }

  for (const prefix of LOCAL_SPA_PREFIXES) {
    if (pathname === prefix) {
      res.writeHead(301, { ...secHeaders, Location: `${prefix}/${search}` });
      res.end();
      return;
    }
    if (pathname.startsWith(`${prefix}/`)) {
      const stripped = pathname.slice(prefix.length) || "/";
      proxyRequest(req, res, LOCAL_QR_PORT, stripped + search, {}, secHeaders);
      return;
    }
  }

  if (
    pathname.startsWith("/api/guest/") ||
    pathname.startsWith("/api/outlet/") ||
    pathname.startsWith("/api/local-pos/") ||
    pathname.startsWith("/api/direct-order/") ||
    pathname.startsWith("/api/staff/")
  ) {
    proxyRequest(req, res, LOCAL_QR_PORT, rawUrl, {}, secHeaders);
    return;
  }

  if (pathname === "/relay" || pathname.startsWith("/relay/")) {
    const stripped = pathname === "/relay" ? "/" : pathname.slice("/relay".length);
    proxyRequest(req, res, EDGE_RELAY_PORT, stripped + search, {}, secHeaders);
    return;
  }

  if (pathname === "/health" || pathname.startsWith("/api/v1/")) {
    proxyRequest(req, res, CONTROL_PLANE_PORT, rawUrl, { "x-pinnacle-zone": "public-client" }, secHeaders);
    return;
  }

  serveSpaStatic(CLIENT_DIST, rawUrl, res, secHeaders);
}

function handleAdminRequest(req, res) {
  const rawUrl = req.url || "/";
  const qIdx = rawUrl.indexOf("?");
  const pathname = qIdx >= 0 ? rawUrl.slice(0, qIdx) : rawUrl;

  const secHeaders = {
    "X-Content-Type-Options": "nosniff",
    "X-Frame-Options": "DENY",
    "Referrer-Policy": "no-referrer"
  };

  if (
    pathname === "/health" ||
    pathname.startsWith("/api/v1/admin") ||
    pathname.startsWith("/api/v1/catalog") ||
    pathname.startsWith("/api/v1/public") ||
    pathname.startsWith("/api/v1/onboarding")
  ) {
    proxyRequest(req, res, CONTROL_PLANE_PORT, rawUrl, { "x-pinnacle-zone": "isolated-admin" }, secHeaders);
    return;
  }

  serveSpaStatic(ADMIN_DIST, rawUrl, res, secHeaders);
}

function listenLoopback(handler, port, label) {
  http.createServer(handler).listen(port, "127.0.0.1", () => {
    console.log(`${label} listening on http://127.0.0.1:${port}`);
  });
  const v6 = http.createServer(handler);
  v6.on("error", () => {});
  v6.listen(port, "::1", () => {
    console.log(`${label} listening on http://[::1]:${port}`);
  });
}

listenLoopback(handleClientRequest, CLIENT_GATEWAY_PORT, "PINNACLE Client & Public Gateway");
listenLoopback(handleAdminRequest, ADMIN_GATEWAY_PORT, "PINNACLE Isolated Admin Gateway");
'@

[System.IO.File]::WriteAllText((Join-Path $gatewayDir "local-gateway.mjs"), $gatewayJs, [System.Text.Encoding]::UTF8)

$startHostPs1 = @'
[CmdletBinding()]
param(
    [string]$HostRoot = "",
    [string]$DatabaseName = "pinnacle_control",
    [switch]$OpenBrowser = $false,
    [switch]$Wait = $false
)
$ErrorActionPreference = "Stop"
if ([string]::IsNullOrWhiteSpace($HostRoot)) { $HostRoot = Split-Path -Parent $MyInvocation.MyCommand.Path }

foreach ($k in @("PINNACLE_PG_ADMIN_CONN", "PINNACLE_PG_APP_CONN")) {
    if ([string]::IsNullOrWhiteSpace([Environment]::GetEnvironmentVariable($k, "Process"))) {
        [Environment]::SetEnvironmentVariable($k, [Environment]::GetEnvironmentVariable($k, "User"), "Process")
    }
}

$pgAdminRaw = $env:PINNACLE_PG_ADMIN_CONN
$pgAppRaw   = $env:PINNACLE_PG_APP_CONN
if ([string]::IsNullOrWhiteSpace($pgAdminRaw) -or [string]::IsNullOrWhiteSpace($pgAppRaw)) {
    throw "PINNACLE_PG_ADMIN_CONN and PINNACLE_PG_APP_CONN are required in User or Process environment."
}

$adminConn = $pgAdminRaw -replace '(?i)Database=[^;]+', "Database=$DatabaseName"
$appConn   = $pgAppRaw   -replace '(?i)Database=[^;]+', "Database=$DatabaseName"

# Stop prior host PIDs if active, plus any stale ControlPlane/EdgeRelay processes from prior runs
$stopScript = Join-Path $HostRoot "stop-host.ps1"
if (Test-Path $stopScript) {
    & powershell -NoProfile -ExecutionPolicy Bypass -File $stopScript -HostRoot $HostRoot | Out-Null
}
foreach ($procName in @("Pinnacle.ControlPlane", "Pinnacle.EdgeRelay")) {
    Get-Process -Name $procName -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
}
Start-Sleep -Milliseconds 600

$cpDir        = Join-Path $HostRoot "cloud-platform\control-plane"
$cpExe        = Join-Path $cpDir "Pinnacle.ControlPlane.exe"
$erDir        = Join-Path $HostRoot "cloud-platform\edge-relay"
$erExe        = Join-Path $erDir "Pinnacle.EdgeRelay.exe"
$artifactsDir = Join-Path $HostRoot "cloud-platform\artifacts"
$downloadsDir = Join-Path $artifactsDir "downloads"
$apksDir      = Join-Path $artifactsDir "apks"
$keysDir      = Join-Path $HostRoot "keys"
$logsDir      = Join-Path $HostRoot "logs"
$gatewayDir   = Join-Path $HostRoot "gateway"
$nodeExe      = if (Get-Command node -ErrorAction SilentlyContinue) { (Get-Command node).Source } else { "C:\Program Files\nodejs\node.exe" }

$edJson = Get-Content (Join-Path $keysDir "license-ed25519.json") -Raw | ConvertFrom-Json
$jwtPem = Join-Path $keysDir "controlplane-jwt-ec256.pem"

# Sync exact SHA-256 checksums of all artifacts (including PINNACLE-Desktop-Setup.exe) into PostgreSQL
$manifestPath = Join-Path $HostRoot "ARTIFACTS-MANIFEST.json"
$manifestItems = @()
foreach ($f in (@(Get-ChildItem $downloadsDir -File -ErrorAction SilentlyContinue) + @(Get-ChildItem $apksDir -File -ErrorAction SilentlyContinue))) {
    $hash = (Get-FileHash -Path $f.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    $manifestItems += @{ fileName = $f.Name; sha256 = $hash; sizeBytes = $f.Length }
}
@{ generatedAtUtc = [DateTimeOffset]::UtcNow.ToString("o"); artifacts = $manifestItems } | ConvertTo-Json -Depth 4 | Set-Content -Path $manifestPath -Encoding UTF8

$env:ASPNETCORE_ENVIRONMENT             = "Production"
$env:PINNACLE_PG_ADMIN_CONN             = $adminConn
$env:PINNACLE_PG_APP_CONN               = $appConn
$env:PINNACLE_CONTROLPLANE_JWT_PEM_FILE = $jwtPem
$env:PINNACLE_LICENSE_ED25519_PRIV_B64  = $edJson.privateKeyB64
$env:PINNACLE_LICENSE_ED25519_PUB_B64   = $edJson.publicKeyB64
$env:PINNACLE_ARTIFACTS_DIR             = $artifactsDir
$env:PINNACLE_TRUSTED_PROXIES           = "127.0.0.1,::1"
$env:PINNACLE_ADMIN_ALLOWED_IPS         = "127.0.0.1,::1"
# Turn off 6-digit TOTP challenge for localhost testing only (set to "false" to re-enable MFA):
$env:PINNACLE_LOCAL_DISABLE_ADMIN_TOTP  = "true"
$env:PINNACLE_CORS_ALLOWED_ORIGINS      = "http://localhost:5000,http://127.0.0.1:5000,http://localhost:5500,http://127.0.0.1:5500"
$bsSecretFile = Join-Path $keysDir "admin-bootstrap-secret.txt"
if (Test-Path $bsSecretFile) {
    $env:PINNACLE_ADMIN_BOOTSTRAP_SECRET = (Get-Content $bsSecretFile -Raw).Trim()
}
$env:PINNACLE_MANIFEST_FILE             = $manifestPath

Push-Location $cpDir
try {
    & $cpExe --sync-checksums | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "Checksum sync & migrations failed" }
} finally {
    Pop-Location
    Remove-Item Env:PINNACLE_MANIFEST_FILE -ErrorAction SilentlyContinue
}

$pids = [System.Collections.Generic.List[hashtable]]::new()

function Start-Bg([string]$Name, [string]$Exe, [string[]]$ArgList, [string]$WorkDir, [hashtable]$ExtraEnv) {
    $outLog = Join-Path $logsDir "$Name.out.log"
    $errLog = Join-Path $logsDir "$Name.err.log"
    $saved = @{}
    if ($ExtraEnv) {
        foreach ($kv in $ExtraEnv.GetEnumerator()) {
            $saved[$kv.Key] = [Environment]::GetEnvironmentVariable($kv.Key, "Process")
            [Environment]::SetEnvironmentVariable($kv.Key, $kv.Value, "Process")
        }
    }
    try {
        $p = Start-Process -FilePath $Exe -ArgumentList $ArgList -WorkingDirectory $WorkDir -WindowStyle Hidden -RedirectStandardOutput $outLog -RedirectStandardError $errLog -PassThru
        $pids.Add(@{ name = $Name; pid = $p.Id })
    } finally {
        foreach ($kv in $saved.GetEnumerator()) {
            [Environment]::SetEnvironmentVariable($kv.Key, $kv.Value, "Process")
        }
    }
}

Write-Host "Starting PINNACLE ControlPlane (:5050 Production + RLS + IP Allowlist)..." -ForegroundColor Cyan
Start-Bg "control-plane" $cpExe @("--urls", "http://127.0.0.1:5050") $cpDir @{}

Write-Host "Starting PINNACLE EdgeRelay (:5090)..." -ForegroundColor Cyan
Start-Bg "edge-relay" $erExe @("--urls", "http://127.0.0.1:5090") $erDir @{}

Write-Host "Starting PINNACLE Isolated Web Gateways (:5000 Public/Customer, :5500 Admin)..." -ForegroundColor Cyan
Start-Bg "gateway" $nodeExe @("local-gateway.mjs") $gatewayDir @{
    "PINNACLE_CLIENT_DIST"               = (Join-Path $HostRoot "cloud-platform\client-portal-dist")
    "PINNACLE_ADMIN_DIST"                = (Join-Path $HostRoot "cloud-platform\admin-portal-dist")
    "PINNACLE_CONTROLPLANE_INTERNAL_PORT"= "5050"
    "PINNACLE_LOCAL_QR_PORT"             = "5080"
    "PINNACLE_EDGE_RELAY_PORT"           = "5090"
    "PINNACLE_CLIENT_GATEWAY_PORT"       = "5000"
    "PINNACLE_ADMIN_GATEWAY_PORT"        = "5500"
}

@{
    startedAtUtc = [DateTimeOffset]::UtcNow.ToString("o")
    hostRoot     = $HostRoot
    processes    = $pids
} | ConvertTo-Json -Depth 4 | Set-Content -Path (Join-Path $HostRoot "pids.json") -Encoding UTF8

$erTcpOk = $false
for ($i = 0; $i -lt 30; $i++) {
    try {
        $tcp = New-Object System.Net.Sockets.TcpClient
        $ar = $tcp.BeginConnect("127.0.0.1", 5090, $null, $null)
        $connected = $ar.AsyncWaitHandle.WaitOne(400) -and $tcp.Connected
        $tcp.Dispose()
        if ($connected) { $erTcpOk = $true; break }
    } catch { }
    Start-Sleep -Milliseconds 300
}
if (-not $erTcpOk) { throw "EdgeRelay Service (:5090) failed TCP bind check. See $logsDir" }
Write-Host ("  {0,-28} -> ONLINE (TCP :5090)" -f "EdgeRelay Service (:5090)") -ForegroundColor Green

foreach ($ep in @(
    @{ Name = "ControlPlane API (:5050)";  Url = "http://127.0.0.1:5050/health" },
    @{ Name = "Customer Portal (:5000)";   Url = "http://localhost:5000/health" },
    @{ Name = "Isolated Admin (:5500)";    Url = "http://localhost:5500/api/v1/admin/auth/bootstrap-status" }
)) {
    $ok = $false
    for ($i = 0; $i -lt 30; $i++) {
        try {
            $resp = Invoke-WebRequest -Uri $ep.Url -UseBasicParsing -TimeoutSec 2
            if ($resp.StatusCode -eq 200) { $ok = $true; break }
        } catch { Start-Sleep -Milliseconds 300 }
    }
    if (-not $ok) { throw "$($ep.Name) failed health check at $($ep.Url). See $logsDir" }
    Write-Host ("  {0,-28} -> ONLINE (200 OK)" -f $ep.Name) -ForegroundColor Green
}

Write-Host "`nPINNACLE Standalone Cloud Host is ONLINE!" -ForegroundColor Green
Write-Host "  Public Website & Customer Portal : http://localhost:5000/" -ForegroundColor Cyan
Write-Host "  Isolated Platform Admin Portal   : http://localhost:5500/" -ForegroundColor Yellow
Write-Host "  Local Counter Ports (:5080/:5443): FREE (claimed automatically when you install & open PINNACLE Desktop)" -ForegroundColor Gray

if ($OpenBrowser) {
    Start-Process "http://localhost:5000/"
    Start-Process "http://localhost:5500/"
}

if ($Wait) {
    try {
        while ($true) {
            Start-Sleep -Seconds 2
            $anyAlive = $false
            foreach ($entry in $pids) {
                if (Get-Process -Id ([int]$entry.pid) -ErrorAction SilentlyContinue) {
                    $anyAlive = $true
                    break
                }
            }
            if (-not $anyAlive) { break }
        }
    } finally {
        foreach ($entry in $pids) {
            Stop-Process -Id ([int]$entry.pid) -Force -ErrorAction SilentlyContinue
        }
    }
}
'@

$stopHostPs1 = @'
[CmdletBinding()]
param([string]$HostRoot = "")
$ErrorActionPreference = "SilentlyContinue"
if ([string]::IsNullOrWhiteSpace($HostRoot)) { $HostRoot = Split-Path -Parent $MyInvocation.MyCommand.Path }

$pidFile = Join-Path $HostRoot "pids.json"
if (Test-Path $pidFile) {
    $data = Get-Content $pidFile -Raw | ConvertFrom-Json
    foreach ($entry in $data.processes) {
        if ($entry.pid) {
            Stop-Process -Id ([int]$entry.pid) -Force -ErrorAction SilentlyContinue
        }
    }
    Remove-Item -Force $pidFile -ErrorAction SilentlyContinue
}
'@

$setupAdminPs1 = @'
[CmdletBinding()]
param(
    [string]$HostRoot = "",
    [string]$DatabaseName = "pinnacle_control",
    [switch]$ShowTotp = $false
)
$ErrorActionPreference = "Stop"
if ([string]::IsNullOrWhiteSpace($HostRoot)) { $HostRoot = Split-Path -Parent $MyInvocation.MyCommand.Path }

$startHostPath = Join-Path $HostRoot "start-host.ps1"
$localTotpDisabled = $false
if (Test-Path $startHostPath) {
    $startHostText = Get-Content $startHostPath -Raw
    if ($startHostText -match 'PINNACLE_LOCAL_DISABLE_ADMIN_TOTP\s*=\s*"true"') {
        $localTotpDisabled = $true
    }
}

foreach ($k in @("PINNACLE_PG_ADMIN_CONN", "PINNACLE_PG_APP_CONN")) {
    if ([string]::IsNullOrWhiteSpace([Environment]::GetEnvironmentVariable($k, "Process"))) {
        [Environment]::SetEnvironmentVariable($k, [Environment]::GetEnvironmentVariable($k, "User"), "Process")
    }
}
$env:PINNACLE_PG_ADMIN_CONN = $env:PINNACLE_PG_ADMIN_CONN -replace '(?i)Database=[^;]+', "Database=$DatabaseName"
$env:PINNACLE_PG_APP_CONN   = $env:PINNACLE_PG_APP_CONN   -replace '(?i)Database=[^;]+', "Database=$DatabaseName"

$edJson = Get-Content (Join-Path $HostRoot "keys\license-ed25519.json") -Raw | ConvertFrom-Json
$env:PINNACLE_CONTROLPLANE_JWT_PEM_FILE = Join-Path $HostRoot "keys\controlplane-jwt-ec256.pem"
$env:PINNACLE_LICENSE_ED25519_PRIV_B64  = $edJson.privateKeyB64
$env:PINNACLE_LICENSE_ED25519_PUB_B64   = $edJson.publicKeyB64

function Test-StrongPassword([string]$pw) {
    if ([string]::IsNullOrWhiteSpace($pw) -or $pw.Length -lt 12) { return $false }
    $hasU = $pw -cmatch '[A-Z]'
    $hasL = $pw -cmatch '[a-z]'
    $hasD = $pw -match '[0-9]'
    $hasS = $pw -match '[^A-Za-z0-9]'
    return ($hasU -and $hasL -and $hasD -and $hasS)
}

function ConvertFrom-Base32([string]$secret) {
    $alpha = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567"
    $clean = ($secret -replace '=+$', '').ToUpperInvariant()
    $bytes = New-Object System.Collections.Generic.List[byte]
    $buf = 0
    $bits = 0
    foreach ($c in $clean.ToCharArray()) {
        $idx = $alpha.IndexOf($c)
        if ($idx -lt 0) { continue }
        $buf = ($buf -shl 5) -bor $idx
        $bits += 5
        if ($bits -ge 8) {
            $bytes.Add([byte](($buf -shr ($bits - 8)) -band 0xFF))
            $bits -= 8
        }
    }
    return $bytes.ToArray()
}

function Get-TotpCode([string]$secretBase32) {
    $key = ConvertFrom-Base32 $secretBase32
    $unixSec = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
    $step = [uint64][Math]::Floor($unixSec / 30)
    $remaining = 30 - ($unixSec % 30)
    $counter = [BitConverter]::GetBytes($step)
    if ([BitConverter]::IsLittleEndian) { [Array]::Reverse($counter) }
    $hmac = New-Object System.Security.Cryptography.HMACSHA1 -ArgumentList (, $key)
    try {
        $hash = $hmac.ComputeHash($counter)
    } finally {
        $hmac.Dispose()
    }
    $offset = $hash[$hash.Length - 1] -band 0x0F
    $binary = (($hash[$offset] -band 0x7F) -shl 24) `
        -bor (($hash[$offset + 1] -band 0xFF) -shl 16) `
        -bor (($hash[$offset + 2] -band 0xFF) -shl 8) `
        -bor ($hash[$offset + 3] -band 0xFF)
    $code = ($binary % 1000000).ToString("D6")
    return @{ Code = $code; Remaining = $remaining }
}

Write-Host "=================================================================" -ForegroundColor Cyan
Write-Host " PINNACLE Platform Admin Account Setup Tool" -ForegroundColor Cyan
Write-Host "=================================================================" -ForegroundColor Cyan
if ($localTotpDisabled -and -not $ShowTotp) {
    Write-Host "Local test mode active: sign in at http://localhost:5500/ with" -ForegroundColor Gray
    Write-Host "just Username + Password (TOTP 2-step code is turned off).`n" -ForegroundColor Gray
} else {
    Write-Host "TOTP = the 6-digit one-time code that refreshes every 30 seconds" -ForegroundColor Gray
    Write-Host "for Admin login on http://localhost:5500/`n" -ForegroundColor Gray
}

do {
    $admUser = (Read-Host "Enter Admin username to create or reset (e.g. sosthik_reddy)").Trim()
    if ($admUser.Length -lt 3) { Write-Host "Username must be at least 3 characters." -ForegroundColor Red }
} while ($admUser.Length -lt 3)

$admPass = ""
while ($true) {
    $admPassSec = Read-Host "Enter strong password (min 12 chars: A-Z, a-z, 0-9, symbol)" -AsSecureString
    $bstr = [System.Runtime.InteropServices.Marshal]::SecureStringToBSTR($admPassSec)
    try {
        $admPass = [System.Runtime.InteropServices.Marshal]::PtrToStringAuto($bstr)
    } finally {
        [System.Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr)
    }
    if (Test-StrongPassword $admPass) { break }
    Write-Host "Password too weak! Use at least 12 characters with uppercase, lowercase, digit, and symbol (e.g. MyAdmin#2026!)." -ForegroundColor Red
    $admPass = ""
}

$env:PINNACLE_SETUP_ADMIN_USER = $admUser
$env:PINNACLE_SETUP_ADMIN_PASS = $admPass
$admPass = $null

$cpDir = Join-Path $HostRoot "cloud-platform\control-plane"
Push-Location $cpDir
try {
    $rawOut = & ".\Pinnacle.ControlPlane.exe" --set-admin-credentials 2>&1
    $exitCode = $LASTEXITCODE
} finally {
    Pop-Location
    Remove-Item Env:PINNACLE_SETUP_ADMIN_USER, Env:PINNACLE_SETUP_ADMIN_PASS -ErrorAction SilentlyContinue
}

$jsonLine = $rawOut | ForEach-Object { [string]$_ } | Where-Object { $_.TrimStart().StartsWith("{") } | Select-Object -Last 1
if ($exitCode -ne 0 -or [string]::IsNullOrWhiteSpace($jsonLine)) {
    Write-Host ($rawOut -join "`n") -ForegroundColor Red
    throw "Failed updating Platform Admin credentials."
}

$parsed = $jsonLine | ConvertFrom-Json
$secret = [string]$parsed.totpSecretBase32

if ($localTotpDisabled -and -not $ShowTotp) {
    Write-Host "`n[SUCCESS] Saved username '$($parsed.username)' and new password!" -ForegroundColor Green
    Write-Host "Open http://localhost:5500/ and sign in with just Username + Password (no TOTP needed)." -ForegroundColor White
    Write-Host "If you want to test 2-step TOTP later, change PINNACLE_LOCAL_DISABLE_ADMIN_TOTP to `"false`" in start-host.ps1." -ForegroundColor Gray
} else {
    Write-Host "`n[SUCCESS] Saved password & new TOTP secret for '$($parsed.username)'!" -ForegroundColor Green
    Write-Host "-----------------------------------------------------------------" -ForegroundColor DarkGray
    Write-Host "Authenticator App Setup Key (Manual Entry) : $secret" -ForegroundColor Yellow
    Write-Host "QR/URI for Authenticator Apps              : $($parsed.otpauthUri)" -ForegroundColor Gray
    Write-Host "-----------------------------------------------------------------" -ForegroundColor DarkGray
    Write-Host "You can EITHER add the Setup Key above in Google/Microsoft Authenticator," -ForegroundColor White
    Write-Host "OR type the LIVE 6-digit code shown below into http://localhost:5500/`n" -ForegroundColor White
    Write-Host "Live 6-Digit Login Codes (press Ctrl+C or Enter to exit):" -ForegroundColor Cyan

    while ($true) {
        $t = Get-TotpCode $secret
        Write-Host ("  6-Digit TOTP Code: {0}   (valid for {1,2}s)   " -f $t.Code, $t.Remaining) -ForegroundColor Green -NoNewline
        Write-Host "`r" -NoNewline
        if ([Console]::KeyAvailable) {
            $k = [Console]::ReadKey($true)
            if ($k.Key -eq [ConsoleKey]::Enter -or $k.Key -eq [ConsoleKey]::Q) { break }
        }
        Start-Sleep -Seconds 1
    }
    Write-Host "`nDone." -ForegroundColor Gray
}
'@

[System.IO.File]::WriteAllText((Join-Path $HostRoot "start-host.ps1"), $startHostPs1, [System.Text.Encoding]::UTF8)
[System.IO.File]::WriteAllText((Join-Path $HostRoot "stop-host.ps1"), $stopHostPs1, [System.Text.Encoding]::UTF8)
[System.IO.File]::WriteAllText((Join-Path $HostRoot "setup-admin.ps1"), $setupAdminPs1, [System.Text.Encoding]::UTF8)

$resetDbPs1 = @'
[CmdletBinding()]
param(
    [string]$HostRoot = "",
    [string]$DatabaseName = "pinnacle_control",
    [switch]$CleanDesktopState = $false
)
$ErrorActionPreference = "Stop"
if ([string]::IsNullOrWhiteSpace($HostRoot)) { $HostRoot = Split-Path -Parent $MyInvocation.MyCommand.Path }

$stopScript = Join-Path $HostRoot "stop-host.ps1"
if (Test-Path $stopScript) {
    & powershell -NoProfile -ExecutionPolicy Bypass -File $stopScript -HostRoot $HostRoot | Out-Null
}
foreach ($procName in @("Pinnacle.ControlPlane", "Pinnacle.EdgeRelay")) {
    Get-Process -Name $procName -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
}
Start-Sleep -Milliseconds 500

foreach ($k in @("PINNACLE_PG_ADMIN_CONN", "PINNACLE_PG_APP_CONN")) {
    if ([string]::IsNullOrWhiteSpace([Environment]::GetEnvironmentVariable($k, "Process"))) {
        [Environment]::SetEnvironmentVariable($k, [Environment]::GetEnvironmentVariable($k, "User"), "Process")
    }
}
$adminConn = $env:PINNACLE_PG_ADMIN_CONN -replace '(?i)Database=[^;]+', "Database=$DatabaseName"
$appConn   = $env:PINNACLE_PG_APP_CONN   -replace '(?i)Database=[^;]+', "Database=$DatabaseName"

$psql = if (Get-Command psql -ErrorAction SilentlyContinue) { (Get-Command psql).Source } else { "C:\Program Files\PostgreSQL\16\bin\psql.exe" }
if (-not (Test-Path $psql)) { throw "psql.exe not found at $psql" }

$pgHost = "localhost"; $pgPort = "5432"; $pgUser = "postgres"; $pgPass = ""
foreach ($part in ($adminConn -split ';')) {
    $kv = $part -split '=', 2
    if ($kv.Count -eq 2) {
        switch ($kv[0].Trim().ToLowerInvariant()) {
            "host" { $pgHost = $kv[1].Trim() }
            "port" { $pgPort = $kv[1].Trim() }
            "username" { $pgUser = $kv[1].Trim() }
            "password" { $pgPass = $kv[1].Trim() }
        }
    }
}

$env:PGPASSWORD = $pgPass
try {
    & $psql -h $pgHost -p $pgPort -U $pgUser -d postgres -v ON_ERROR_STOP=1 -c "DROP DATABASE IF EXISTS $DatabaseName WITH (FORCE);" | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "Failed dropping $DatabaseName" }
    & $psql -h $pgHost -p $pgPort -U $pgUser -d postgres -v ON_ERROR_STOP=1 -c "CREATE DATABASE $DatabaseName;" | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "Failed creating $DatabaseName" }
    & $psql -h $pgHost -p $pgPort -U $pgUser -d postgres -v ON_ERROR_STOP=1 -c "GRANT CONNECT ON DATABASE $DatabaseName TO pinnacle_app_runtime;" | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "Failed granting connect on $DatabaseName" }
} finally {
    $env:PGPASSWORD = $null
}

if ($CleanDesktopState) {
    foreach ($dir in @((Join-Path $env:LOCALAPPDATA "PINNACLE\outlet-data"), (Join-Path $env:LOCALAPPDATA "PINNACLE\client-config"))) {
        if (Test-Path $dir) {
            Remove-Item -Recurse -Force $dir -ErrorAction SilentlyContinue
            New-Item -ItemType Directory -Path $dir -Force | Out-Null
        }
    }
}

Write-Host "[OK] Database '$DatabaseName' reset to a clean slate. Migrations 001..010 will apply on host start." -ForegroundColor Green
'@
[System.IO.File]::WriteAllText((Join-Path $HostRoot "reset-db.ps1"), $resetDbPs1, [System.Text.Encoding]::UTF8)

$startBat = "@echo off`r`ncd /d `"%~dp0`"`r`npowershell -NoProfile -ExecutionPolicy Bypass -File `"%~dp0start-host.ps1`" -OpenBrowser`r`npause`r`n"
$stopBat  = "@echo off`r`ncd /d `"%~dp0`"`r`npowershell -NoProfile -ExecutionPolicy Bypass -File `"%~dp0stop-host.ps1`"`r`necho Stopped PINNACLE Standalone Host services.`r`npause`r`n"
$admBat   = "@echo off`r`ncd /d `"%~dp0`"`r`npowershell -NoProfile -ExecutionPolicy Bypass -File `"%~dp0setup-admin.ps1`"`r`npause`r`n"
$resetBat = "@echo off`r`ncd /d `"%~dp0`"`r`npowershell -NoProfile -ExecutionPolicy Bypass -File `"%~dp0reset-db.ps1`"`r`npowershell -NoProfile -ExecutionPolicy Bypass -File `"%~dp0start-host.ps1`" -OpenBrowser`r`npause`r`n"

[System.IO.File]::WriteAllText((Join-Path $HostRoot "01-Start-PINNACLE-Host.bat"), $startBat, [System.Text.Encoding]::ASCII)
[System.IO.File]::WriteAllText((Join-Path $HostRoot "02-Stop-PINNACLE-Host.bat"), $stopBat, [System.Text.Encoding]::ASCII)
[System.IO.File]::WriteAllText((Join-Path $HostRoot "03-Setup-Or-Reset-Admin.bat"), $admBat, [System.Text.Encoding]::ASCII)
[System.IO.File]::WriteAllText((Join-Path $HostRoot "04-Reset-Database-Fresh.bat"), $resetBat, [System.Text.Encoding]::ASCII)

$guide = @"
PINNACLE COMPLETE STANDALONE TEST HOST
======================================
Hosted Folder: $HostRoot
Database: PostgreSQL 16 (pinnacle_control) - Production RLS Mode

LIVE URLS
---------
- Customer Public Website & Owner Portal : http://localhost:5000/
- Isolated Platform Admin Control Plane  : http://localhost:5500/

END-TO-END MANUAL TESTING WORKFLOW
----------------------------------
1. Open http://localhost:5000/ and register a Restaurant Owner account (/signup).
2. Configure your outlet format, plan modules, and submit a Free Trial or review Billing.
3. Open http://localhost:5500/ (TOTP is turned off for localhost testing — sign in with Username + Password only) and either:
   - Expand "Initial Deployment Bootstrap (Single-Use)" and paste the secret from
     keys\admin-bootstrap-secret.txt (if no admin exists yet), OR
   - Run 03-Setup-Or-Reset-Admin.bat anytime to create/reset your Platform Admin Username + Password.
4. Approve the License Request in Admin -> Subscriptions & Licenses to issue a PINNACLE-... License Key.
5. Return to http://localhost:5000/portal/downloads and click Download PINNACLE-Desktop-Setup.exe.
6. Double-click the downloaded PINNACLE-Desktop-Setup.exe to install the Native Desktop App + Local Outlet Hub.
   (Default Cloud ControlPlane URL is already http://127.0.0.1:5000.)
7. Inside the installed PINNACLE Desktop App, open License & Cloud Sync -> enter Owner Email, Password & License Key.
8. Place orders in Counter Register, export/import CSV menus, pop out Token Display, and verify live synced sales
   in http://localhost:5000/portal/dashboard and http://localhost:5500/!
   (Run 04-Reset-Database-Fresh.bat anytime to wipe pinnacle_control and start a clean test pass.)
"@
[System.IO.File]::WriteAllText((Join-Path $HostRoot "HOST-GUIDE.txt"), $guide, [System.Text.Encoding]::UTF8)

if (-not $NoStart) {
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $HostRoot "start-host.ps1") -HostRoot $HostRoot
    if ($LASTEXITCODE -ne 0) { throw "Failed starting standalone host" }
}
