<#
.SYNOPSIS
    Builds and deploys the complete PINNACLE Windows + Android live installer bundle.
    Produces:
      - Signed release Android APKs (all 5 apps) via Gradle assembleRelease + zipalign + apksigner
      - Self-contained Windows Server & Restaurant PC binaries (.NET 8 win-x64)
      - Production Vite frontends (Client Portal, Isolated Admin Portal, Guest/Local-POS/Token-Display)
      - PINNACLE-Restaurant-Client-Setup.zip redistributable offline-first Restaurant PC installer
      - Interactive Windows .bat installer/launch/ADB wizards
      - Local cryptographic keys (EC256 JWT PEM + Ed25519 License keypair) outside version control
#>
[CmdletBinding()]
param(
    [string]$OutputDir = "C:\Users\DELL\Desktop\THE APP\installers",
    [switch]$SkipClean = $false
)

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$env:DOTNET_CLI_DO_NOT_USE_MSBUILD_SERVER = "1"
$env:MSBUILDDISABLENODEREUSE = "1"

function Assert-LastExit([string]$stepName) {
    if ($LASTEXITCODE -ne 0) {
        throw "BUILD_FAILED at [$stepName] with exit code $LASTEXITCODE"
    }
}

function Ensure-Directory([string]$path) {
    if (-not (Test-Path $path)) {
        New-Item -ItemType Directory -Path $path -Force | Out-Null
    }
}

function Copy-DirectoryClean([string]$src, [string]$dst) {
    if (Test-Path $dst) {
        Remove-Item -Path $dst -Recurse -Force
    }
    Ensure-Directory $dst
    Copy-Item -Path (Join-Path $src "*") -Destination $dst -Recurse -Force
}

Write-Host "==================================================================" -ForegroundColor Cyan
Write-Host " PINNACLE Windows + Android Live Installer Bundle Builder" -ForegroundColor Cyan
Write-Host " Source : $repoRoot" -ForegroundColor Gray
Write-Host " Output : $OutputDir" -ForegroundColor Gray
Write-Host "==================================================================" -ForegroundColor Cyan

if (-not $SkipClean -and (Test-Path $OutputDir)) {
    # Preserve existing keys directory so re-builds do not invalidate active licenses/JWTs
    $keysBackup = Join-Path $env:TEMP ("pinnacle-keys-bak-" + [Guid]::NewGuid().ToString("N"))
    $existingKeys = Join-Path $OutputDir "keys"
    if (Test-Path $existingKeys) {
        Ensure-Directory $keysBackup
        Copy-Item -Path (Join-Path $existingKeys "*") -Destination $keysBackup -Recurse -Force
    }
    Remove-Item -Path $OutputDir -Recurse -Force
    Ensure-Directory $OutputDir
    if (Test-Path $keysBackup) {
        Ensure-Directory $existingKeys
        Copy-Item -Path (Join-Path $keysBackup "*") -Destination $existingKeys -Recurse -Force
        Remove-Item -Path $keysBackup -Recurse -Force
    }
} else {
    Ensure-Directory $OutputDir
}

$cloudDir          = Join-Path $OutputDir "cloud-platform"
$clientHostDir     = Join-Path $cloudDir "client-portal-host"
$adminHostDir      = Join-Path $cloudDir "admin-portal-host"
$edgeRelayDir      = Join-Path $cloudDir "edge-relay"
$artifactsDir      = Join-Path $cloudDir "artifacts"
$artifactsApksDir  = Join-Path $artifactsDir "apks"
$artifactsDlDir    = Join-Path $artifactsDir "downloads"
$localMasterDir    = Join-Path $OutputDir "local-pc-master"
$localQrHostDir    = Join-Path $localMasterDir "local-qr-host"
$outletHubDir      = Join-Path $localMasterDir "outlet-hub"
$apksSignedDir     = Join-Path $OutputDir "android-apks\release-signed"
$downloadsDir      = Join-Path $OutputDir "downloads"
$keysDir           = Join-Path $OutputDir "keys"
$logsDir           = Join-Path $OutputDir "logs"
$stageDir          = Join-Path $env:TEMP ("pinnacle-bundle-stage-" + [Guid]::NewGuid().ToString("N"))

foreach ($d in @($cloudDir, $clientHostDir, $adminHostDir, $edgeRelayDir, $artifactsDir, $artifactsApksDir, $artifactsDlDir, $localMasterDir, $localQrHostDir, $outletHubDir, $apksSignedDir, $downloadsDir, $keysDir, $logsDir, $stageDir)) {
    Ensure-Directory $d
}

try {
    # -------------------------------------------------------------------------
    # 1. Build Vite Web Portals (Strict Isolation: separate builds for client, admin, local-pos)
    # -------------------------------------------------------------------------
    Write-Host "`n[1/6] Building Frontend SPAs (Client Portal, Isolated Admin Portal, Local Master POS/QR)..." -ForegroundColor Yellow

    $frontends = @(
        @{ Name = "client-portal"; Dir = (Join-Path $repoRoot "src\cloud\client-portal") },
        @{ Name = "admin-portal";  Dir = (Join-Path $repoRoot "src\cloud\admin-portal") },
        @{ Name = "guest-qr";      Dir = (Join-Path $repoRoot "src\guest-qr") }
    )
    foreach ($fe in $frontends) {
        Write-Host "  -> Building $($fe.Name)..." -ForegroundColor Gray
        Push-Location $fe.Dir
        try {
            if (-not (Test-Path (Join-Path $fe.Dir "node_modules"))) {
                & npm ci --no-audit --no-fund
                Assert-LastExit "npm ci $($fe.Name)"
            }
            & npm run build
            Assert-LastExit "npm run build $($fe.Name)"
        } finally {
            Pop-Location
        }
    }

    # -------------------------------------------------------------------------
    # 2. Publish .NET 8 Self-Contained Windows Services (win-x64)
    # -------------------------------------------------------------------------
    Write-Host "`n[2/6] Publishing .NET 8 Windows Self-Contained Services (win-x64)..." -ForegroundColor Yellow

    $cpStage = Join-Path $stageDir "control-plane"
    $cpProj = Join-Path $repoRoot "src\cloud\Pinnacle.ControlPlane\Pinnacle.ControlPlane.csproj"
    & dotnet publish $cpProj -c Release -r win-x64 --self-contained true --disable-build-servers -m:1 -p:TreatWarningsAsErrors=false -p:DebugType=None -p:DebugSymbols=false -p:SatelliteResourceLanguages=en -o $cpStage
    Assert-LastExit "dotnet publish Pinnacle.ControlPlane"

    Copy-DirectoryClean $cpStage $clientHostDir
    Copy-DirectoryClean (Join-Path $repoRoot "src\cloud\client-portal\dist") (Join-Path $clientHostDir "wwwroot")

    Copy-DirectoryClean $cpStage $adminHostDir
    Copy-DirectoryClean (Join-Path $repoRoot "src\cloud\admin-portal\dist") (Join-Path $adminHostDir "wwwroot")

    $erProj = Join-Path $repoRoot "src\cloud\Pinnacle.EdgeRelay\Pinnacle.EdgeRelay.csproj"
    & dotnet publish $erProj -c Release -r win-x64 --self-contained true --disable-build-servers -m:1 -p:TreatWarningsAsErrors=false -p:DebugType=None -p:DebugSymbols=false -p:SatelliteResourceLanguages=en -o $edgeRelayDir
    Assert-LastExit "dotnet publish Pinnacle.EdgeRelay"

    $lqhProj = Join-Path $repoRoot "src\local-hub\Pinnacle.LocalQrHost\Pinnacle.LocalQrHost.csproj"
    & dotnet publish $lqhProj -c Release -r win-x64 --self-contained true --disable-build-servers -m:1 -p:TreatWarningsAsErrors=false -p:DebugType=None -p:DebugSymbols=false -p:SatelliteResourceLanguages=en -o $localQrHostDir
    Assert-LastExit "dotnet publish Pinnacle.LocalQrHost"
    Copy-DirectoryClean (Join-Path $repoRoot "src\guest-qr\dist") (Join-Path $localQrHostDir "wwwroot")

    $ohProj = Join-Path $repoRoot "src\local-hub\Pinnacle.OutletService\Pinnacle.OutletService.csproj"
    & dotnet publish $ohProj -c Release -r win-x64 --self-contained true --disable-build-servers -m:1 -p:TreatWarningsAsErrors=false -p:DebugType=None -p:DebugSymbols=false -p:SatelliteResourceLanguages=en -o $outletHubDir
    Assert-LastExit "dotnet publish Pinnacle.OutletService"

    # Build shared WinUI ViewModels library cleanly
    $vmDir = Join-Path $localMasterDir "windows-viewmodels"
    $vmProj = Join-Path $repoRoot "src\windows\Pinnacle.Ui.ViewModels\Pinnacle.Ui.ViewModels.csproj"
    & dotnet build $vmProj -c Release --disable-build-servers -m:1 -p:DebugType=None -p:DebugSymbols=false -o $vmDir
    Assert-LastExit "dotnet build Pinnacle.Ui.ViewModels"

    # Optional WinUI XAML MSIX Desktop Apps (built automatically only when Visual Studio Build Tools AppxPackage targets are present)
    $winuiBuilt = $false
    $vswherePath = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
    if (Test-Path $vswherePath) {
        $msbuildFound = & $vswherePath -latest -products * -requires Microsoft.Component.MSBuild -find "MSBuild\**\Bin\MSBuild.exe" | Select-Object -First 1
        if ($msbuildFound -and (Test-Path $msbuildFound)) {
            $winuiDir = Join-Path $localMasterDir "winui-native"
            Ensure-Directory $winuiDir
            foreach ($wproj in @("Pinnacle.PosTerminal", "Pinnacle.WindowsKds", "Pinnacle.ManagerDesk", "Pinnacle.OwnerStudio")) {
                $wp = Join-Path $repoRoot "src\windows\$wproj\$wproj.csproj"
                & $msbuildFound $wp /p:Configuration=Release /p:Platform=x64 /p:RuntimeIdentifier=win-x64 /p:WindowsAppSDKSelfContained=true /p:WindowsPackageType=None /p:OutDir="$winuiDir\$wproj\"
                if ($LASTEXITCODE -eq 0) { $winuiBuilt = $true }
            }
        }
    }

    # -------------------------------------------------------------------------
    # 3. Generate Cryptographic Keys (EC256 JWT + Ed25519 License Keypair) if absent
    # -------------------------------------------------------------------------
    Write-Host "`n[3/6] Provisioning Cryptographic Key Material ($keysDir)..." -ForegroundColor Yellow

    $cpExe = Join-Path $clientHostDir "Pinnacle.ControlPlane.exe"
    $jwtPemPath = Join-Path $keysDir "controlplane-jwt-ec256.pem"
    if (-not (Test-Path $jwtPemPath)) {
        $pemLines = & $cpExe --generate-ec256-pem
        Assert-LastExit "Pinnacle.ControlPlane --generate-ec256-pem"
        $pem = ($pemLines -join "`n").Trim() + "`n"
        [System.IO.File]::WriteAllText($jwtPemPath, $pem, [System.Text.Encoding]::ASCII)
        Write-Host "  -> Generated EC P-256 JWT signing PEM." -ForegroundColor Green
    } else {
        Write-Host "  -> Preserved existing EC P-256 JWT signing PEM." -ForegroundColor Gray
    }

    $edJsonPath = Join-Path $keysDir "license-ed25519.json"
    if (-not (Test-Path $edJsonPath)) {
        $edOut = & $cpExe --generate-ed25519-keypair
        Assert-LastExit "Pinnacle.ControlPlane --generate-ed25519-keypair"
        $edParsed = ($edOut -join "`n") | ConvertFrom-Json
        [System.IO.File]::WriteAllText($edJsonPath, ($edParsed | ConvertTo-Json -Depth 3), [System.Text.Encoding]::UTF8)
        Write-Host "  -> Generated Ed25519 license authority keypair." -ForegroundColor Green
    } else {
        Write-Host "  -> Preserved existing Ed25519 license keypair." -ForegroundColor Gray
    }

    # -------------------------------------------------------------------------
    # 4. Build, Zipalign & Sign All 5 Android Release APKs
    # -------------------------------------------------------------------------
    Write-Host "`n[4/6] Building & Signing All 5 Android Release APKs..." -ForegroundColor Yellow

    $androidRoot = Join-Path $repoRoot "src\android"
    $gradlew = Join-Path $androidRoot "gradlew.bat"
    $gradleExe = $null
    if (Test-Path $gradlew) {
        $gradleExe = $gradlew
    } else {
        $sysGradle = Get-Command gradle -ErrorAction SilentlyContinue
        if ($sysGradle) { $gradleExe = $sysGradle.Source }
    }
    if ([string]::IsNullOrWhiteSpace($gradleExe)) {
        throw "Missing both $gradlew and system gradle in PATH."
    }

    Push-Location $androidRoot
    try {
        & $gradleExe :app-captain:assembleRelease :app-kds:assembleRelease :app-owner:assembleRelease :app-manager:assembleRelease :app-attendance:assembleRelease --no-daemon
        Assert-LastExit "Gradle assembleRelease"
    } finally {
        Pop-Location
    }

    $sdkRoot = if ($env:ANDROID_HOME) { $env:ANDROID_HOME } elseif ($env:ANDROID_SDK_ROOT) { $env:ANDROID_SDK_ROOT } else { Join-Path $env:LOCALAPPDATA "Android\Sdk" }
    $buildToolsRoot = Join-Path $sdkRoot "build-tools"
    $buildToolDir = Get-ChildItem -Path $buildToolsRoot -Directory -ErrorAction Stop | Sort-Object Name -Descending | Select-Object -First 1
    if (-not $buildToolDir) {
        throw "No Android build-tools found under $buildToolsRoot"
    }
    $zipalignExe = Join-Path $buildToolDir.FullName "zipalign.exe"
    $apksignerBat = Join-Path $buildToolDir.FullName "apksigner.bat"
    if (-not (Test-Path $zipalignExe) -or -not (Test-Path $apksignerBat)) {
        throw "Missing zipalign.exe or apksigner.bat inside $($buildToolDir.FullName)"
    }

    $keytoolCmd = Get-Command keytool -ErrorAction SilentlyContinue
    if (-not $keytoolCmd) {
        $jdkKeytool = Get-ChildItem "C:\Program Files\Java","C:\Program Files\Eclipse Adoptium","C:\Program Files\Android" -Filter "keytool.exe" -Recurse -ErrorAction SilentlyContinue | Select-Object -First 1
        if (-not $jdkKeytool) { throw "keytool.exe not found on machine." }
        $keytoolExe = $jdkKeytool.FullName
    } else {
        $keytoolExe = $keytoolCmd.Source
    }

    $signingDir = Join-Path $env:LOCALAPPDATA "PINNACLE\signing"
    Ensure-Directory $signingDir
    $keystorePath = Join-Path $signingDir "pinnacle-release.jks"
    $dpapiPassPath = Join-Path $signingDir "keystore.dpapi"

    if ((Test-Path $keystorePath) -and (Test-Path $dpapiPassPath)) {
        $encText = Get-Content -Path $dpapiPassPath -Raw
        $secPass = ConvertTo-SecureString $encText
        $bstr = [System.Runtime.InteropServices.Marshal]::SecureStringToBSTR($secPass)
        $ksPass = [System.Runtime.InteropServices.Marshal]::PtrToStringAuto($bstr)
        [System.Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr)
    } else {
        $rngBytes = New-Object byte[] 18
        [System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($rngBytes)
        $ksPass = [Convert]::ToBase64String($rngBytes).Replace("+", "A").Replace("/", "B").Replace("=", "9")
        if (Test-Path $keystorePath) { Remove-Item $keystorePath -Force }
        & $keytoolExe -genkeypair -v -keystore $keystorePath -alias "pinnacle-release" -keyalg RSA -keysize 2048 -validity 3650 -storepass $ksPass -keypass $ksPass -dname "CN=PINNACLE Software Technologies, OU=POS Engineering, O=PINNACLE, L=Bengaluru, ST=KA, C=IN"
        Assert-LastExit "keytool -genkeypair"
        $secStore = ConvertTo-SecureString $ksPass -AsPlainText -Force
        [System.IO.File]::WriteAllText($dpapiPassPath, (ConvertFrom-SecureString $secStore), [System.Text.Encoding]::ASCII)
    }

    $apkModules = @("captain", "kds", "owner", "manager", "attendance")
    foreach ($mod in $apkModules) {
        $unsignedApk = Join-Path $androidRoot "app-$mod\build\outputs\apk\release\app-$mod-release-unsigned.apk"
        if (-not (Test-Path $unsignedApk)) {
            throw "Expected release APK missing: $unsignedApk"
        }
        $alignedApk = Join-Path $stageDir "app-$mod-aligned.apk"
        $signedApk  = Join-Path $apksSignedDir "app-$mod-release-signed.apk"

        & $zipalignExe -p -f 4 $unsignedApk $alignedApk
        Assert-LastExit "zipalign app-$mod"

        & $apksignerBat sign --ks $keystorePath --ks-key-alias pinnacle-release --ks-pass "pass:$ksPass" --key-pass "pass:$ksPass" --v2-signing-enabled true --v3-signing-enabled true --out $signedApk $alignedApk
        Assert-LastExit "apksigner sign app-$mod"

        & $apksignerBat verify $signedApk
        Assert-LastExit "apksigner verify app-$mod"

        Copy-Item -Path $signedApk -Destination (Join-Path $artifactsApksDir "app-$mod-release-signed.apk") -Force
        Write-Host "  -> Signed & verified: app-$mod-release-signed.apk" -ForegroundColor Green
    }
    $ksPass = $null

    # -------------------------------------------------------------------------
    # 5. Package Distributable Windows Client Setup ZIP (PINNACLE-Restaurant-Client-Setup.zip)
    # -------------------------------------------------------------------------
    Write-Host "`n[5/6] Packaging PINNACLE-Restaurant-Client-Setup.zip & Setup Wizards..." -ForegroundColor Yellow

    $clientZipStage = Join-Path $stageDir "restaurant-client-setup"
    Ensure-Directory $clientZipStage
    Copy-DirectoryClean $localQrHostDir (Join-Path $clientZipStage "local-qr-host")
    Copy-DirectoryClean $outletHubDir (Join-Path $clientZipStage "outlet-hub")

    $installClientBat = @'
@echo off
setlocal EnableExtensions EnableDelayedExpansion
title PINNACLE Local PC Master POS - Setup Wizard
cd /d "%~dp0"

echo ============================================================================
echo   PINNACLE RESTAURANT PC MASTER INSTALLER WIZARD (Offline-First Hub)
echo ============================================================================
echo.
set "DEFAULT_CLOUD=http://127.0.0.1:5000"
set /p CLOUD_URL=Enter Cloud ControlPlane URL [Press Enter for %DEFAULT_CLOUD%]: 
if "%CLOUD_URL%"=="" set "CLOUD_URL=%DEFAULT_CLOUD%"

:ask_pin
set /p OWNER_PIN=Set your Restaurant Local Owner Menu PIN (6 to 12 characters): 
if "%OWNER_PIN%"=="" (
  echo PIN cannot be empty.
  goto ask_pin
)

echo.
echo Optional: Enter Local PostgreSQL Connection String if this PC runs Postgres,
echo or press Enter to use portable built-in hot-window storage automatically:
set /p OUTLET_PG=PINNACLE_OUTLET_PG_CONN [Enter for built-in local storage]: 

set "CFG_DIR=%LOCALAPPDATA%\PINNACLE\client-config"
if not exist "%CFG_DIR%" mkdir "%CFG_DIR%"
if not exist "%LOCALAPPDATA%\PINNACLE\outlet-data" mkdir "%LOCALAPPDATA%\PINNACLE\outlet-data"

(
  echo @echo off
  echo set "PINNACLE_CONTROLPLANE_URL=%CLOUD_URL%"
  echo set "PINNACLE_OWNER_PIN=%OWNER_PIN%"
  echo set "PINNACLE_MENU_DATA_DIR=%LOCALAPPDATA%\PINNACLE\outlet-data"
  echo set "PINNACLE_OUTLET_PG_CONN=%OUTLET_PG%"
) > "%CFG_DIR%\restaurant-client.env.cmd"

echo.
echo Creating Desktop shortcuts for PINNACLE Master POS and Token Display...
set "PINNACLE_INST_DIR=%~dp0"
powershell -NoProfile -ExecutionPolicy Bypass -Command ^
  "$d = $env:PINNACLE_INST_DIR; $ws = New-Object -ComObject WScript.Shell; " ^
  "$desk = [Environment]::GetFolderPath('Desktop'); " ^
  "$s1 = $ws.CreateShortcut((Join-Path $desk 'PINNACLE Start Restaurant POS.lnk')); $s1.TargetPath = (Join-Path $d '2-START-RESTAURANT-POS.bat'); $s1.WorkingDirectory = $d; $s1.Save(); " ^
  "$s2 = $ws.CreateShortcut((Join-Path $desk 'PINNACLE Open Counter Register.lnk')); $s2.TargetPath = (Join-Path $d '3-OPEN-COUNTER-POS.bat'); $s2.WorkingDirectory = $d; $s2.Save(); " ^
  "$s3 = $ws.CreateShortcut((Join-Path $desk 'PINNACLE Live Token Display.lnk')); $s3.TargetPath = (Join-Path $d '4-OPEN-TOKEN-DISPLAY.bat'); $s3.WorkingDirectory = $d; $s3.Save();"

echo.
echo [SUCCESS] PINNACLE Restaurant Client installed!
echo Next: Run 2-START-RESTAURANT-POS.bat and activate using your License Key.
pause
'@

    $startClientBat = @'
@echo off
setlocal EnableExtensions
cd /d "%~dp0"
set "CFG_FILE=%LOCALAPPDATA%\PINNACLE\client-config\restaurant-client.env.cmd"
if exist "%CFG_FILE%" call "%CFG_FILE%"
if "%PINNACLE_MENU_DATA_DIR%"=="" set "PINNACLE_MENU_DATA_DIR=%LOCALAPPDATA%\PINNACLE\outlet-data"
if not exist "%PINNACLE_MENU_DATA_DIR%" mkdir "%PINNACLE_MENU_DATA_DIR%"
if "%PINNACLE_CONTROLPLANE_URL%"=="" set "PINNACLE_CONTROLPLANE_URL=http://127.0.0.1:5000"

echo Starting PINNACLE Outlet Hub (mTLS LAN :5443)...
set "PINNACLE_HUB_BIND_ANY=true"
set "PINNACLE_HUB_PORT=5443"
start "PINNACLE Outlet Hub" /min /D "%~dp0outlet-hub" "%~dp0outlet-hub\Pinnacle.OutletService.exe"

echo Starting PINNACLE Local Master POS Server (http://0.0.0.0:5080)...
set "ASPNETCORE_URLS=http://0.0.0.0:5080"
start "PINNACLE Local Master POS" /min /D "%~dp0local-qr-host" "%~dp0local-qr-host\Pinnacle.LocalQrHost.exe"

timeout /t 3 /nobreak >nul
call "%~dp03-OPEN-COUNTER-POS.bat"
'@

    $openPosBat = @'
@echo off
set "URL=http://127.0.0.1:5080/local-pos/"
set "EDGE=%ProgramFiles(x86)%\Microsoft\Edge\Application\msedge.exe"
if not exist "%EDGE%" set "EDGE=%ProgramFiles%\Microsoft\Edge\Application\msedge.exe"
if exist "%EDGE%" (
  start "" "%EDGE%" --app="%URL%"
) else (
  start "" "%URL%"
)
'@

    $openTokenBat = @'
@echo off
set "URL=http://127.0.0.1:5080/local-pos/token-display"
set "EDGE=%ProgramFiles(x86)%\Microsoft\Edge\Application\msedge.exe"
if not exist "%EDGE%" set "EDGE=%ProgramFiles%\Microsoft\Edge\Application\msedge.exe"
if exist "%EDGE%" (
  start "" "%EDGE%" --app="%URL%"
) else (
  start "" "%URL%"
)
'@

    $stopClientBat = @'
@echo off
taskkill /F /IM Pinnacle.LocalQrHost.exe >nul 2>&1
taskkill /F /IM Pinnacle.OutletService.exe >nul 2>&1
echo Stopped PINNACLE Local Restaurant POS services.
pause
'@

    $clientReadme = @"
PINNACLE Restaurant PC Master Installer (Windows x64 Self-Contained)
=====================================================================
1. Run 1-INSTALL-RESTAURANT-CLIENT.bat to set your Owner PIN and Cloud URL.
2. Run 2-START-RESTAURANT-POS.bat to launch the local mTLS Outlet Hub (:5443)
   and Master Counter POS / Menu Studio / Guest QR Server (:5080).
3. In the opened POS window (http://127.0.0.1:5080/local-pos/), sign in with your
   Restaurant Owner Email, Password, and License Key from the Client Portal.
4. Once activated, your counter runs offline-first with automatic Cloud Outbox sync
   and respects Admin vertical presets (Dine-In, Cafe, Bakery, QSR, Bar, Cloud Kitchen, Food Court).
"@

    [System.IO.File]::WriteAllText((Join-Path $clientZipStage "1-INSTALL-RESTAURANT-CLIENT.bat"), $installClientBat, [System.Text.Encoding]::ASCII)
    [System.IO.File]::WriteAllText((Join-Path $clientZipStage "2-START-RESTAURANT-POS.bat"), $startClientBat, [System.Text.Encoding]::ASCII)
    [System.IO.File]::WriteAllText((Join-Path $clientZipStage "3-OPEN-COUNTER-POS.bat"), $openPosBat, [System.Text.Encoding]::ASCII)
    [System.IO.File]::WriteAllText((Join-Path $clientZipStage "4-OPEN-TOKEN-DISPLAY.bat"), $openTokenBat, [System.Text.Encoding]::ASCII)
    [System.IO.File]::WriteAllText((Join-Path $clientZipStage "5-STOP-RESTAURANT-POS.bat"), $stopClientBat, [System.Text.Encoding]::ASCII)
    [System.IO.File]::WriteAllText((Join-Path $clientZipStage "README-RESTAURANT-PC.txt"), $clientReadme, [System.Text.Encoding]::UTF8)

    $desktopSetupExe = Join-Path $downloadsDir "PINNACLE-Desktop-Setup.exe"
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot "Build-DesktopInstaller.ps1") -OutputDownloadsDir $downloadsDir -SkipPortableZip
    Assert-LastExit "Build-DesktopInstaller.ps1"
    Copy-Item -Path $desktopSetupExe -Destination (Join-Path $artifactsDlDir "PINNACLE-Desktop-Setup.exe") -Force
    Write-Host "  -> Packaged Native Installer: $desktopSetupExe" -ForegroundColor Green

    $clientZipPath = Join-Path $downloadsDir "PINNACLE-Restaurant-Client-Setup.zip"
    if (Test-Path $clientZipPath) { Remove-Item $clientZipPath -Force }
    [System.IO.Compression.ZipFile]::CreateFromDirectory($clientZipStage, $clientZipPath, [System.IO.Compression.CompressionLevel]::Optimal, $false)
    Copy-Item -Path $clientZipPath -Destination (Join-Path $artifactsDlDir "PINNACLE-Restaurant-Client-Setup.zip") -Force
    Write-Host "  -> Packaged: $clientZipPath" -ForegroundColor Green

    # -------------------------------------------------------------------------
    # 6. Create Root Installer Wizards, Docker Optional Kit & Checksums
    # -------------------------------------------------------------------------
    Write-Host "`n[6/6] Writing Setup Wizards, Optional Docker Kit & Checksums..." -ForegroundColor Yellow

    $dockerOptDir = Join-Path $OutputDir "docker-optional"
    Copy-DirectoryClean (Join-Path $repoRoot "deploy\docker") $dockerOptDir

    $wizardDbAdminPs1 = @'
param([string]$BundleRoot = $PSScriptRoot)
$ErrorActionPreference = "Stop"

Write-Host "=================================================================" -ForegroundColor Cyan
Write-Host " PINNACLE Step 1: PostgreSQL 16 + Platform Super Admin Setup" -ForegroundColor Cyan
Write-Host "=================================================================" -ForegroundColor Cyan

if ([string]::IsNullOrWhiteSpace($env:PINNACLE_PG_ADMIN_CONN) -or [string]::IsNullOrWhiteSpace($env:PINNACLE_PG_APP_CONN)) {
    Write-Host "PINNACLE_PG_ADMIN_CONN / PINNACLE_PG_APP_CONN not found in environment." -ForegroundColor Yellow
    Write-Host "Let's configure PostgreSQL 16 connection strings for local production DB (pinnacle_control)."
    $pgHost = Read-Host "PostgreSQL Host [localhost]"
    if ([string]::IsNullOrWhiteSpace($pgHost)) { $pgHost = "localhost" }
    $pgPort = Read-Host "PostgreSQL Port [5432]"
    if ([string]::IsNullOrWhiteSpace($pgPort)) { $pgPort = "5432" }
    $pgSuper = Read-Host "PostgreSQL Superuser [postgres]"
    if ([string]::IsNullOrWhiteSpace($pgSuper)) { $pgSuper = "postgres" }
    $pgPassSec = Read-Host "PostgreSQL Superuser Password" -AsSecureString
    $b1 = [System.Runtime.InteropServices.Marshal]::SecureStringToBSTR($pgPassSec)
    $pgPass = [System.Runtime.InteropServices.Marshal]::PtrToStringAuto($b1)
    [System.Runtime.InteropServices.Marshal]::ZeroFreeBSTR($b1)

    $rtPassSec = Read-Host "Password for non-BYPASSRLS role pinnacle_app_runtime [Enter to reuse existing or enter]" -AsSecureString
    $b2 = [System.Runtime.InteropServices.Marshal]::SecureStringToBSTR($rtPassSec)
    $rtPass = [System.Runtime.InteropServices.Marshal]::PtrToStringAuto($b2)
    [System.Runtime.InteropServices.Marshal]::ZeroFreeBSTR($b2)

    $env:PINNACLE_PG_ADMIN_CONN = "Host=$pgHost;Port=$pgPort;Database=pinnacle_control;Username=$pgSuper;Password=$pgPass"
    $env:PINNACLE_PG_APP_CONN   = "Host=$pgHost;Port=$pgPort;Database=pinnacle_control;Username=pinnacle_app_runtime;Password=$rtPass"
    $pgPass = $null; $rtPass = $null
} else {
    # Ensure Database points to pinnacle_control for live production testing
    $env:PINNACLE_PG_ADMIN_CONN = ($env:PINNACLE_PG_ADMIN_CONN -replace '(?i)Database=[^;]+', 'Database=pinnacle_control')
    $env:PINNACLE_PG_APP_CONN   = ($env:PINNACLE_PG_APP_CONN -replace '(?i)Database=[^;]+', 'Database=pinnacle_control')
}

$adminExe = Join-Path $BundleRoot "cloud-platform\admin-portal-host\Pinnacle.ControlPlane.exe"
$edJson   = Get-Content (Join-Path $BundleRoot "keys\license-ed25519.json") -Raw | ConvertFrom-Json
$env:PINNACLE_CONTROLPLANE_JWT_PEM_FILE = Join-Path $BundleRoot "keys\controlplane-jwt-ec256.pem"
$env:PINNACLE_LICENSE_ED25519_PRIV_B64   = $edJson.privateKeyB64
$env:PINNACLE_LICENSE_ED25519_PUB_B64    = $edJson.publicKeyB64

$admUser = Read-Host "Enter Platform Super Admin username (min 3 chars)"
$admPassSec = Read-Host "Enter Platform Super Admin password (min 8 chars)" -AsSecureString
$b3 = [System.Runtime.InteropServices.Marshal]::SecureStringToBSTR($admPassSec)
$admPass = [System.Runtime.InteropServices.Marshal]::PtrToStringAuto($b3)
[System.Runtime.InteropServices.Marshal]::ZeroFreeBSTR($b3)

$env:PINNACLE_SETUP_ADMIN_USER = $admUser
$env:PINNACLE_SETUP_ADMIN_PASS = $admPass
$admPass = $null

& $adminExe --set-admin-credentials
$exitCode = $LASTEXITCODE
Remove-Item Env:PINNACLE_SETUP_ADMIN_USER, Env:PINNACLE_SETUP_ADMIN_PASS -ErrorAction SilentlyContinue
if ($exitCode -ne 0) { throw "Failed setting Platform Admin credentials (exit $exitCode)" }
Write-Host "`n[OK] Migrations applied & Platform Admin credentials saved! Save your TOTP secret/code above." -ForegroundColor Green
'@

    $startLivePs1 = @'
param(
    [string]$BundleRoot = $PSScriptRoot,
    [string]$DatabaseName = "pinnacle_control",
    [switch]$OpenBrowser = $false
)
$ErrorActionPreference = "Stop"

if ([string]::IsNullOrWhiteSpace($env:PINNACLE_PG_ADMIN_CONN) -or [string]::IsNullOrWhiteSpace($env:PINNACLE_PG_APP_CONN)) {
    throw "PINNACLE_PG_ADMIN_CONN and PINNACLE_PG_APP_CONN must be configured in environment before launching Cloud ControlPlane."
}

$adminConn = $env:PINNACLE_PG_ADMIN_CONN -replace '(?i)Database=[^;]+', "Database=$DatabaseName"
$appConn   = $env:PINNACLE_PG_APP_CONN   -replace '(?i)Database=[^;]+', "Database=$DatabaseName"

$edJson    = Get-Content (Join-Path $BundleRoot "keys\license-ed25519.json") -Raw | ConvertFrom-Json
$jwtPem    = Join-Path $BundleRoot "keys\controlplane-jwt-ec256.pem"
$artDir    = Join-Path $BundleRoot "cloud-platform\artifacts"
$logsDir   = Join-Path $BundleRoot "logs"
$dataDir   = Join-Path $BundleRoot "live-outlet-data"
if (-not (Test-Path $logsDir)) { New-Item -ItemType Directory -Path $logsDir -Force | Out-Null }
if (-not (Test-Path $dataDir)) { New-Item -ItemType Directory -Path $dataDir -Force | Out-Null }

foreach ($procName in @("Pinnacle.ControlPlane", "Pinnacle.EdgeRelay", "Pinnacle.LocalQrHost", "Pinnacle.OutletService")) {
    Get-Process -Name $procName -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
}

# Release ports 5000/5080/5090/5443/5500 if old PINNACLE Docker containers are bound
$dockerCmd = Get-Command docker -ErrorAction SilentlyContinue
if ($dockerCmd) {
    foreach ($c in @("pinnacle-gateway", "pinnacle-control-plane", "pinnacle-local-qr-host", "pinnacle-outlet-hub", "pinnacle-edge-relay")) {
        $running = & docker ps --filter "name=^/$c$" --format "{{.Names}}" 2>$null
        if ($running -eq $c) {
            Write-Host "Stopping conflicting container $c cleanly..." -ForegroundColor Yellow
            & docker stop $c | Out-Null
        }
    }
}
Start-Sleep -Milliseconds 600

# Sync SHA-256 checksums from BUILD-MANIFEST.json into PostgreSQL catalog before launch
$manifestFile = Join-Path $BundleRoot "BUILD-MANIFEST.json"
if (Test-Path $manifestFile) {
    $env:PINNACLE_PG_ADMIN_CONN = $adminConn
    $env:PINNACLE_PG_APP_CONN   = $appConn
    $env:PINNACLE_MANIFEST_FILE = $manifestFile
    $env:PINNACLE_CONTROLPLANE_JWT_PEM_FILE = $jwtPem
    $env:PINNACLE_LICENSE_ED25519_PRIV_B64  = $edJson.privateKeyB64
    $env:PINNACLE_LICENSE_ED25519_PUB_B64   = $edJson.publicKeyB64
    & (Join-Path $BundleRoot "cloud-platform\client-portal-host\Pinnacle.ControlPlane.exe") --sync-checksums | Out-Null
    Remove-Item Env:PINNACLE_MANIFEST_FILE -ErrorAction SilentlyContinue
}

$sharedEnv = @{
    "PINNACLE_PG_ADMIN_CONN"              = $adminConn
    "PINNACLE_PG_APP_CONN"                = $appConn
    "PINNACLE_CONTROLPLANE_JWT_PEM_FILE"  = $jwtPem
    "PINNACLE_LICENSE_ED25519_PRIV_B64"   = $edJson.privateKeyB64
    "PINNACLE_LICENSE_ED25519_PUB_B64"    = $edJson.publicKeyB64
    "PINNACLE_ARTIFACTS_DIR"              = $artDir
}

function Start-PinnacleProc([string]$ExePath, [string]$WorkDir, [string[]]$ArgList, [hashtable]$ExtraEnv, [string]$LogBase) {
    $saved = @{}
    foreach ($kv in $sharedEnv.GetEnumerator()) {
        $saved[$kv.Key] = [Environment]::GetEnvironmentVariable($kv.Key, "Process")
        [Environment]::SetEnvironmentVariable($kv.Key, $kv.Value, "Process")
    }
    if ($ExtraEnv) {
        foreach ($kv in $ExtraEnv.GetEnumerator()) {
            if (-not $saved.ContainsKey($kv.Key)) {
                $saved[$kv.Key] = [Environment]::GetEnvironmentVariable($kv.Key, "Process")
            }
            [Environment]::SetEnvironmentVariable($kv.Key, $kv.Value, "Process")
        }
    }
    try {
        $outLog = Join-Path $logsDir "$LogBase.out.log"
        $errLog = Join-Path $logsDir "$LogBase.err.log"
        if ($ArgList -and $ArgList.Count -gt 0) {
            return Start-Process -FilePath $ExePath -WorkingDirectory $WorkDir -ArgumentList $ArgList -WindowStyle Hidden -RedirectStandardOutput $outLog -RedirectStandardError $errLog -PassThru
        } else {
            return Start-Process -FilePath $ExePath -WorkingDirectory $WorkDir -WindowStyle Hidden -RedirectStandardOutput $outLog -RedirectStandardError $errLog -PassThru
        }
    } finally {
        foreach ($kv in $saved.GetEnumerator()) {
            [Environment]::SetEnvironmentVariable($kv.Key, $kv.Value, "Process")
        }
    }
}

Write-Host "Starting PINNACLE Client Portal + ControlPlane API (http://0.0.0.0:5000)..." -ForegroundColor Cyan
$pClient = Start-PinnacleProc (Join-Path $BundleRoot "cloud-platform\client-portal-host\Pinnacle.ControlPlane.exe") (Join-Path $BundleRoot "cloud-platform\client-portal-host") @("--urls", "http://0.0.0.0:5000") @{} "client-portal-5000"

Write-Host "Starting PINNACLE Isolated Admin Operations Portal (http://127.0.0.1:5500)..." -ForegroundColor Cyan
$pAdmin  = Start-PinnacleProc (Join-Path $BundleRoot "cloud-platform\admin-portal-host\Pinnacle.ControlPlane.exe") (Join-Path $BundleRoot "cloud-platform\admin-portal-host") @("--urls", "http://127.0.0.1:5500") @{} "admin-portal-5500"

Write-Host "Starting PINNACLE Zero-Retention Edge Relay (http://0.0.0.0:5090)..." -ForegroundColor Cyan
$pRelay  = Start-PinnacleProc (Join-Path $BundleRoot "cloud-platform\edge-relay\Pinnacle.EdgeRelay.exe") (Join-Path $BundleRoot "cloud-platform\edge-relay") @("--urls", "http://0.0.0.0:5090") @{} "edge-relay-5090"

Write-Host "Starting PINNACLE Outlet Hub mTLS Service (https://0.0.0.0:5443)..." -ForegroundColor Cyan
$pHub    = Start-PinnacleProc (Join-Path $BundleRoot "local-pc-master\outlet-hub\Pinnacle.OutletService.exe") (Join-Path $BundleRoot "local-pc-master\outlet-hub") @() @{ "PINNACLE_HUB_BIND_ANY" = "true"; "PINNACLE_HUB_PORT" = "5443" } "outlet-hub-5443"

Write-Host "Starting PINNACLE Local Master POS + Menu Studio + Token Display (http://0.0.0.0:5080)..." -ForegroundColor Cyan
$pLocal  = Start-PinnacleProc (Join-Path $BundleRoot "local-pc-master\local-qr-host\Pinnacle.LocalQrHost.exe") (Join-Path $BundleRoot "local-pc-master\local-qr-host") @("--urls", "http://0.0.0.0:5080") @{
    "PINNACLE_MENU_DATA_DIR"    = $dataDir
    "PINNACLE_CONTROLPLANE_URL" = "http://127.0.0.1:5000"
} "local-qr-host-5080"

Start-Sleep -Seconds 3
$endpoints = @(
    @{ Name = "Client Portal (:5000)";  Url = "http://127.0.0.1:5000/health" },
    @{ Name = "Admin Portal (:5500)";   Url = "http://127.0.0.1:5500/health" },
    @{ Name = "Local Master (:5080)";   Url = "http://127.0.0.1:5080/health" }
)
foreach ($ep in $endpoints) {
    $ok = $false
    for ($i = 0; $i -lt 10; $i++) {
        try {
            $resp = Invoke-WebRequest -Uri $ep.Url -UseBasicParsing -TimeoutSec 2
            if ($resp.StatusCode -eq 200) { $ok = $true; break }
        } catch { Start-Sleep -Milliseconds 500 }
    }
    Write-Host ("  {0,-24} -> {1}" -f $ep.Name, $(if ($ok) { "ONLINE (200 OK)" } else { "NOT READY" })) -ForegroundColor $(if ($ok) { "Green" } else { "Red" })
}

if ($OpenBrowser) {
    Start-Process "http://127.0.0.1:5500/"
    Start-Process "http://127.0.0.1:5000/"
    Start-Process "http://127.0.0.1:5080/local-pos/"
    Start-Process "http://127.0.0.1:5080/local-pos/token-display"
}
'@

    [System.IO.File]::WriteAllText((Join-Path $OutputDir "setup-admin.ps1"), $wizardDbAdminPs1, [System.Text.Encoding]::UTF8)
    [System.IO.File]::WriteAllText((Join-Path $OutputDir "start-live-stack.ps1"), $startLivePs1, [System.Text.Encoding]::UTF8)

    $bat01 = "@echo off`r`ncd /d `"%~dp0`"`r`npowershell -NoProfile -ExecutionPolicy Bypass -File `"%~dp0setup-admin.ps1`" -BundleRoot `"%~dp0`"`r`npause`r`n"
    $bat02 = "@echo off`r`ncd /d `"%~dp0`"`r`npowershell -NoProfile -ExecutionPolicy Bypass -File `"%~dp0start-live-stack.ps1`" -BundleRoot `"%~dp0`" -OpenBrowser`r`npause`r`n"
    $bat03 = "@echo off`r`nstart `"`" http://127.0.0.1:5500/`r`nstart `"`" http://127.0.0.1:5000/`r`nstart `"`" http://127.0.0.1:5080/local-pos/`r`nstart `"`" http://127.0.0.1:5080/local-pos/token-display`r`n"
    $bat04 = "@echo off`r`ntaskkill /F /IM Pinnacle.ControlPlane.exe >nul 2>&1`r`ntaskkill /F /IM Pinnacle.EdgeRelay.exe >nul 2>&1`r`ntaskkill /F /IM Pinnacle.LocalQrHost.exe >nul 2>&1`r`ntaskkill /F /IM Pinnacle.OutletService.exe >nul 2>&1`r`necho All live PINNACLE Windows services stopped.`r`npause`r`n"
    $bat05 = @'
@echo off
setlocal EnableExtensions
cd /d "%~dp0"
set "ADB=adb.exe"
where adb >nul 2>&1
if errorlevel 1 (
  if exist "%LOCALAPPDATA%\Android\Sdk\platform-tools\adb.exe" set "ADB=%LOCALAPPDATA%\Android\Sdk\platform-tools\adb.exe"
)
echo Checking connected Android devices via ADB...
"%ADB%" devices
echo.
echo [1] Install Captain / Single-Phone MICRO_ANDROID POS (app-captain-release-signed.apk)
echo [2] Install Kitchen Display System (app-kds-release-signed.apk)
echo [3] Install Owner Companion (app-owner-release-signed.apk)
echo [4] Install Manager Desk (app-manager-release-signed.apk)
echo [5] Install Attendance Kiosk (app-attendance-release-signed.apk)
echo [A] Install ALL 5 APKs
set /p CH=Select option [1-5 or A]: 
if /I "%CH%"=="1" "%ADB%" install -r "%~dp0android-apks\release-signed\app-captain-release-signed.apk"
if /I "%CH%"=="2" "%ADB%" install -r "%~dp0android-apks\release-signed\app-kds-release-signed.apk"
if /I "%CH%"=="3" "%ADB%" install -r "%~dp0android-apks\release-signed\app-owner-release-signed.apk"
if /I "%CH%"=="4" "%ADB%" install -r "%~dp0android-apks\release-signed\app-manager-release-signed.apk"
if /I "%CH%"=="5" "%ADB%" install -r "%~dp0android-apks\release-signed\app-attendance-release-signed.apk"
if /I "%CH%"=="A" (
  for %%F in ("%~dp0android-apks\release-signed\*.apk") do (
    echo Installing %%~nxF...
    "%ADB%" install -r "%%F"
  )
)
pause
'@

    [System.IO.File]::WriteAllText((Join-Path $OutputDir "01-Setup-Database-And-Admin-Credentials.bat"), $bat01, [System.Text.Encoding]::ASCII)
    [System.IO.File]::WriteAllText((Join-Path $OutputDir "02-Start-Live-Stack-Windows.bat"), $bat02, [System.Text.Encoding]::ASCII)
    [System.IO.File]::WriteAllText((Join-Path $OutputDir "03-Open-All-Portals.bat"), $bat03, [System.Text.Encoding]::ASCII)
    [System.IO.File]::WriteAllText((Join-Path $OutputDir "04-Stop-All-Services.bat"), $bat04, [System.Text.Encoding]::ASCII)
    [System.IO.File]::WriteAllText((Join-Path $OutputDir "05-Install-Android-APKs-ADB.bat"), $bat05, [System.Text.Encoding]::ASCII)

    # Checksums for release artifacts
    $allArtifacts = @(Get-ChildItem -Path $downloadsDir -File | Where-Object { $_.Extension -in @(".zip", ".exe") }) + @(Get-ChildItem -Path $apksSignedDir -Filter "*.apk" -File)
    $checksumLines = [System.Collections.Generic.List[string]]::new()
    $checksumRecords = [System.Collections.Generic.List[object]]::new()
    foreach ($art in $allArtifacts) {
        $hash = (Get-FileHash -Path $art.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        $checksumLines.Add("$hash  $($art.Name)  ($($art.Length) bytes)")
        $checksumRecords.Add([ordered]@{
            fileName = $art.Name
            sizeBytes = $art.Length
            sha256 = $hash
            path = $art.FullName
        })
    }
    [System.IO.File]::WriteAllText((Join-Path $OutputDir "SHA256SUMS.txt"), ($checksumLines -join "`r`n") + "`r`n", [System.Text.Encoding]::ASCII)

    $manifest = [ordered]@{
        generatedAtUtc = [DateTimeOffset]::UtcNow.ToString("o")
        outputDir = $OutputDir
        winuiXamlNativeBuilt = $winuiBuilt
        winuiNote = if ($winuiBuilt) { "WinUI 3 native packages built." } else { "WinUI 3 MSIX packaging requires Visual Studio 2022 Build Tools; full Web/Edge App-Mode Desktop Master POS (LocalQrHost + OutletService) and ViewModels DLL are included." }
        artifacts = $checksumRecords
        ports = [ordered]@{
            clientPortalAndPublicWebsite = 5000
            isolatedAdminPortal = 5500
            localMasterPosAndQr = 5080
            edgeRelay = 5090
            outletHubMtls = 5443
        }
    }
    [System.IO.File]::WriteAllText((Join-Path $OutputDir "BUILD-MANIFEST.json"), ($manifest | ConvertTo-Json -Depth 5), [System.Text.Encoding]::UTF8)

    $guideText = @"
PINNACLE MULTI-VERTICAL POS — LIVE INSTALLER BUNDLE
===================================================
Output Folder: $OutputDir

WHAT IS INSIDE THIS BUNDLE
--------------------------
1. 01-Setup-Database-And-Admin-Credentials.bat
   Initializes PostgreSQL 16 (pinnacle_control) and prompts you to set your private
   Platform Super Admin username + password + MFA Authenticator code.

2. 02-Start-Live-Stack-Windows.bat
   Starts all 5 native Windows services locally (zero Docker required):
   - Isolated Admin Operations Portal : http://127.0.0.1:5500/
   - Public Website & Client Portal   : http://127.0.0.1:5000/
   - Local PC Master POS & Menu Studio: http://127.0.0.1:5080/local-pos/
   - Live Customer Token Display Board: http://127.0.0.1:5080/local-pos/token-display
   - Outlet mTLS Hub & Edge Relay     : https://127.0.0.1:5443 & http://127.0.0.1:5090

3. downloads\PINNACLE-Restaurant-Client-Setup.zip
   The standalone Restaurant Counter PC installer downloaded from the Client Portal
   after Admin approval. Also installs Desktop borderless app shortcuts on a fresh Windows PC.

4. android-apks\release-signed\
   Cryptographically signed & zipaligned Android APKs ready for ADB or direct sideload:
   - app-captain-release-signed.apk     (Waiter Floor + MICRO_ANDROID Offline Single-Phone POS)
   - app-kds-release-signed.apk         (Kitchen Display System)
   - app-owner-release-signed.apk       (Owner Remote Companion)
   - app-manager-release-signed.apk     (Floor Manager Override Desk)
   - app-attendance-release-signed.apk  (Biometric Attendance Kiosk)

5. docker-optional\
   Copy of deploy/docker configurations if you also wish to run containerized deployments.
"@
    [System.IO.File]::WriteAllText((Join-Path $OutputDir "INSTALLER-GUIDE.txt"), $guideText, [System.Text.Encoding]::UTF8)

    Write-Host "`n==================================================================" -ForegroundColor Green
    Write-Host " INSTALLER BUNDLE BUILT SUCCESSFULLY -> $OutputDir" -ForegroundColor Green
    Write-Host "==================================================================" -ForegroundColor Green
} finally {
    if (Test-Path $stageDir) {
        Remove-Item -Path $stageDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}
