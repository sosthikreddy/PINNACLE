<#
.SYNOPSIS
    PINNACLE Step 0.1 Governance, Copyright Header, Secret/PCI Scanner & CycloneDX SBOM License Gate.
#>
[CmdletBinding()]
param(
    [string]$RepoRoot = "",
    [string]$FixtureDir = "",
    [string]$SbomOutPath = "",
    [switch]$SkipCopyrightCheck
)

$ErrorActionPreference = "Stop"

if ([string]::IsNullOrWhiteSpace($RepoRoot)) {
    $RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
} else {
    $RepoRoot = (Resolve-Path $RepoRoot).Path
}

$headerPath = Join-Path $RepoRoot "compliance\copyright-header.txt"
if (-not (Test-Path $headerPath)) {
    Write-Error "Missing compliance/copyright-header.txt"
    exit 10
}

$expectedHeaderLines = Get-Content -Path $headerPath -Encoding UTF8 | Where-Object { $_.Trim().Length -gt 0 }
$requiredCopyrightMarker = "Copyright (c) 2026 PINNACLE Software Technologies Pvt. Ltd. All Rights Reserved."
$requiredPlatformMarker = '"PINNACLE Platform"'
$requiredProhibitionsMarker = "Strict Prohibitions:"

$scanTarget = if ([string]::IsNullOrWhiteSpace($FixtureDir)) { $RepoRoot } else { (Resolve-Path $FixtureDir).Path }
$sbomOutput = if ([string]::IsNullOrWhiteSpace($SbomOutPath)) {
    Join-Path $RepoRoot "sbom\pinnacle-sbom.cdx.json"
} else {
    $SbomOutPath
}

$excludedDirs = @("\.git\", "\bin\", "\obj\", "\node_modules\", "\dist\", "\.gradle\", "\build\", "\sbom\", "\TestResults\", "\tests\governance\fixtures\")
function Test-IsExcludedPath([string]$fullPath) {
    $normalized = $fullPath.Replace("/", "\")
    foreach ($dir in $excludedDirs) {
        if ($normalized.Contains($dir)) {
            if ([string]::IsNullOrWhiteSpace($FixtureDir)) {
                return $true
            }
        }
    }
    return $false
}

$failures = [System.Collections.Generic.List[string]]::new()

# 1. Copyright header & branding check
$sourceExts = @(".cs", ".kt", ".ts", ".tsx", ".proto", ".sql")
$filesToScan = Get-ChildItem -Path $scanTarget -Recurse -File -ErrorAction SilentlyContinue | Where-Object {
    -not (Test-IsExcludedPath $_.FullName)
}

if (-not $SkipCopyrightCheck) {
    foreach ($f in $filesToScan) {
        if ($sourceExts -contains $f.Extension.ToLowerInvariant()) {
            $headLines = Get-Content -Path $f.FullName -TotalCount 30 -Encoding UTF8 -ErrorAction SilentlyContinue
            $headText = ($headLines -join "`n")
            if (-not ($headText.Contains($requiredCopyrightMarker) -and $headText.Contains($requiredPlatformMarker) -and $headText.Contains($requiredProhibitionsMarker))) {
                $failures.Add("COPYRIGHT_HEADER_MISSING: $($f.FullName)")
            }
        }
    }
}

# 2. Exact branding check (reject single-N 'PINACLE')
foreach ($f in $filesToScan) {
    if ($f.Name -eq "pinnacle_unified_master_prompt_execution_playbook.md" -or $f.Name -eq "DECISIONS_LOCKED.json" -or $f.Name -eq "verify-governance.ps1") {
        continue
    }
    if ($f.Extension.ToLowerInvariant() -in @(".cs", ".kt", ".ts", ".tsx", ".proto", ".sql", ".md", ".json", ".svg", ".xml", ".xaml", ".html", ".yml", ".yaml", ".ps1")) {
        $raw = Get-Content -Path $f.FullName -Raw -Encoding UTF8 -ErrorAction SilentlyContinue
        if ($null -ne $raw -and $raw -cmatch '\bPINACLE\b') {
            $failures.Add("BRANDING_TYPO_PINACLE: $($f.FullName)")
        }
    }
}

# 3. Secret & PCI-DSS PAN/CVV/Track Scanner
function Test-LuhnValid([string]$digits) {
    $sum = 0
    $alt = $false
    for ($i = $digits.Length - 1; $i -ge 0; $i--) {
        $n = [int]::Parse($digits[$i].ToString())
        if ($alt) {
            $n *= 2
            if ($n -gt 9) { $n -= 9 }
        }
        $sum += $n
        $alt = -not $alt
    }
    return ($sum % 10) -eq 0
}

$secretPatterns = @(
    @{ Name = "PRIVATE_KEY_BLOCK"; Regex = '-----BEGIN (?:RSA |EC |OPENSSH |DSA |PGP )?PRIVATE KEY-----' },
    @{ Name = "AWS_ACCESS_KEY"; Regex = 'AKIA[0-9A-Z]{16}' },
    @{ Name = "GITHUB_TOKEN"; Regex = 'ghp_[A-Za-z0-9]{36}' },
    @{ Name = "STRIPE_LIVE_SECRET"; Regex = 'sk_live_[A-Za-z0-9]{16,}' },
    @{ Name = "GOOGLE_API_KEY"; Regex = 'AIza[0-9A-Za-z_-]{35}' },
    @{ Name = "PCI_FORBIDDEN_IDENTIFIER"; Regex = '(?i)\b(raw_pan|card_pan|card_cvv|cvv2|pin_block|magnetic_track|track1_data|track2_data)\b' }
)

foreach ($f in $filesToScan) {
    if ($f.Name -eq "verify-governance.ps1" -or $f.Name -eq "pinnacle_unified_master_prompt_execution_playbook.md" -or $f.Name -eq "Run-GovernanceGateTests.ps1" -or $f.Name -eq "threat-model-checklist.md" -or $f.Name -eq "compatibility-matrix.md" -or $f.Name -eq "AGENT_CHECKPOINT.md") {
        continue
    }
    if ($f.Extension.ToLowerInvariant() -in @(".cs", ".kt", ".ts", ".tsx", ".proto", ".sql", ".json", ".xml", ".xaml", ".yml", ".yaml", ".ps1", ".env", ".txt")) {
        $content = Get-Content -Path $f.FullName -Raw -Encoding UTF8 -ErrorAction SilentlyContinue
        if ([string]::IsNullOrEmpty($content)) { continue }

        foreach ($pat in $secretPatterns) {
            if ($content -match $pat.Regex) {
                $failures.Add("SECURITY_VIOLATION_$($pat.Name): $($f.FullName)")
            }
        }

        # Luhn-validated 13-16 digit PAN scan (ignoring UUIDs/SHA256 hex/timestamps)
        $panMatches = [regex]::Matches($content, '(?<![0-9A-Fa-f-])(?:4[0-9]{12}(?:[0-9]{3})?|5[1-5][0-9]{14}|3[47][0-9]{13}|6(?:011|5[0-9]{2})[0-9]{12})(?![0-9A-Fa-f-])')
        foreach ($m in $panMatches) {
            if (Test-LuhnValid $m.Value) {
                $failures.Add("PCI_UNMASKED_PAN_DETECTED: $($f.FullName)")
            }
        }
    }
}

# 4. CycloneDX SBOM & Permissive License Gate
$allowedLicenses = @("MIT", "Apache-2.0", "BSD-2-Clause", "BSD-3-Clause", "PostgreSQL", "ISC", "0BSD", "Unlicense", "PSF-2.0", "MS-Windows-SDK")
$blockedLicenseRegex = '(?i)\b(GPL|AGPL|LGPL|SSPL|BUSL|BSL|Sleepycat|SixLabors|Commercial|Proprietary|UNKNOWN)\b'
$components = [System.Collections.Generic.List[hashtable]]::new()

# 4a. Check npm package-lock.json / package.json manifests
$packageJsonFiles = Get-ChildItem -Path $scanTarget -Recurse -Filter "package.json" -File -ErrorAction SilentlyContinue | Where-Object {
    $_.FullName.Replace("\", "/") -notmatch "/node_modules/" -and (-not (Test-IsExcludedPath $_.FullName) -or -not [string]::IsNullOrWhiteSpace($FixtureDir))
}
foreach ($pkgFile in $packageJsonFiles) {
    $pkgDir = $pkgFile.DirectoryName
    $lockFile = Join-Path $pkgDir "package-lock.json"
    if (Test-Path $lockFile) {
        $lockRaw = Get-Content -Path $lockFile -Raw -Encoding UTF8
        $npmEntries = [System.Collections.Generic.List[hashtable]]::new()
        if ($PSVersionTable.PSVersion.Major -ge 7) {
            $doc = [System.Text.Json.JsonDocument]::Parse($lockRaw)
            if ($doc.RootElement.TryGetProperty("packages", [ref]$null)) {
                foreach ($prop in $doc.RootElement.GetProperty("packages").EnumerateObject()) {
                    if ([string]::IsNullOrWhiteSpace($prop.Name)) { continue }
                    $verProp = $null
                    $licProp = $null
                    $ver = if ($prop.Value.TryGetProperty("version", [ref]$verProp)) { $verProp.GetString() } else { "0.0.0" }
                    $lic = if ($prop.Value.TryGetProperty("license", [ref]$licProp)) { $licProp.GetString() } else { "UNKNOWN" }
                    $npmEntries.Add(@{ Name = ($prop.Name -replace '^node_modules/', ''); Version = $ver; License = $lic })
                }
            }
            $doc.Dispose()
        } else {
            Add-Type -AssemblyName System.Web.Extensions
            $ser = New-Object System.Web.Script.Serialization.JavaScriptSerializer
            $ser.MaxJsonLength = [int]::MaxValue
            $lockMap = $ser.DeserializeObject($lockRaw)
            if ($lockMap.ContainsKey("packages")) {
                $pkgs = $lockMap["packages"]
                foreach ($key in $pkgs.Keys) {
                    if ([string]::IsNullOrWhiteSpace($key)) { continue }
                    $entry = $pkgs[$key]
                    $ver = if ($entry.ContainsKey("version")) { [string]$entry["version"] } else { "0.0.0" }
                    $lic = if ($entry.ContainsKey("license")) { [string]$entry["license"] } else { "UNKNOWN" }
                    $npmEntries.Add(@{ Name = ($key -replace '^node_modules/', ''); Version = $ver; License = $lic })
                }
            }
        }

        foreach ($np in $npmEntries) {
            $name = $np.Name
            $ver = $np.Version
            $lic = $np.License
            $components.Add(@{
                type = "library"
                name = $name
                version = $ver
                purl = "pkg:npm/$name@$ver"
                licenses = @(@{ license = @{ id = $lic } })
            })
            if ($lic -match $blockedLicenseRegex -or -not ($allowedLicenses -contains $lic -or $lic -match '^\((MIT|Apache-2\.0|BSD-[23]-Clause|ISC|0BSD)(\s+OR\s+(MIT|Apache-2\.0|BSD-[23]-Clause|ISC|0BSD))+\)$')) {
                $failures.Add("BLOCKED_LICENSE_NPM: $name@$ver ($lic) in $lockFile")
            }
        }
    }
}

# 4b. Check .NET project.assets.json or synthetic .license-manifest.json fixtures
$assetsFiles = Get-ChildItem -Path $scanTarget -Recurse -Filter "project.assets.json" -File -ErrorAction SilentlyContinue
foreach ($af in $assetsFiles) {
    $assets = Get-Content -Path $af.FullName -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($assets.libraries) {
        foreach ($prop in $assets.libraries.PSObject.Properties) {
            $lib = $prop.Value
            if ($lib.type -ne "package") { continue }
            $parts = $prop.Name.Split("/")
            $pkgName = $parts[0]
            $pkgVer = if ($parts.Length -gt 1) { $parts[1] } else { "0.0.0" }
            $lic = "UNKNOWN"
            $userHome = if (-not [string]::IsNullOrWhiteSpace($env:USERPROFILE)) { $env:USERPROFILE } else { $HOME }
            $nugetRoot = if (-not [string]::IsNullOrWhiteSpace($env:NUGET_PACKAGES)) { $env:NUGET_PACKAGES } else { Join-Path (Join-Path $userHome ".nuget") "packages" }
            $pkgDir = Join-Path (Join-Path $nugetRoot $pkgName.ToLowerInvariant()) $pkgVer
            $nuspecPath = Join-Path $pkgDir "$($pkgName.ToLowerInvariant()).nuspec"
            if (Test-Path $nuspecPath) {
                [xml]$nuspec = Get-Content -Path $nuspecPath -Encoding UTF8
                $ns = $nuspec.package.metadata
                if ($ns.license -and $ns.license.type -eq "file" -and $ns.license.InnerText) {
                    $embeddedLicPath = Join-Path $pkgDir $ns.license.InnerText.Trim()
                    if (Test-Path $embeddedLicPath) {
                        $embeddedText = Get-Content -Path $embeddedLicPath -Raw -Encoding UTF8 -ErrorAction SilentlyContinue
                        if ($embeddedText -match 'Permission is hereby granted, free of charge') { $lic = "MIT" }
                        elseif ($embeddedText -match 'Redistribution and use in source and binary forms' -and $embeddedText -match 'may be used to endorse or promote products') { $lic = "BSD-3-Clause" }
                        elseif ($embeddedText -match 'Redistribution and use in source and binary forms') { $lic = "BSD-2-Clause" }
                        elseif ([string]$ns.authors -match 'Microsoft' -and $embeddedText -match 'MICROSOFT SOFTWARE LICENSE TERMS' -and $embeddedText -match 'MICROSOFT WINDOWS APP SDK') { $lic = "MS-Windows-SDK" }
                    }
                } elseif ($ns.license -and $ns.license.InnerText) {
                    $lic = $ns.license.InnerText.Trim()
                } elseif ($ns.licenseUrl) {
                    $url = [string]$ns.licenseUrl
                    if ($url -match 'mit-license|licenses\.nuget\.org/MIT|github\.com/dotnet/corefx/blob/master/LICENSE\.TXT') { $lic = "MIT" }
                    elseif ($url -match 'apache\.org/licenses/LICENSE-2\.0|licenses\.nuget\.org/Apache-2\.0|raw\.githubusercontent\.com/xunit/xunit/master/license\.txt') { $lic = "Apache-2.0" }
                    elseif ($url -match 'BSD-3-Clause|licenses\.nuget\.org/BSD-3-Clause') { $lic = "BSD-3-Clause" }
                    elseif ($url -match 'BSD-2-Clause|licenses\.nuget\.org/BSD-2-Clause') { $lic = "BSD-2-Clause" }
                    elseif ($url -match 'postgresql\.org/about/licence') { $lic = "PostgreSQL" }
                    elseif ([string]$ns.authors -match 'Microsoft' -and $url -match 'aka\.ms/WinSDKLicenseURL') { $lic = "MS-Windows-SDK" }
                }
            }
            $components.Add(@{
                type = "library"
                name = $pkgName
                version = $pkgVer
                purl = "pkg:nuget/$pkgName@$pkgVer"
                licenses = @(@{ license = @{ id = $lic } })
            })
            if ($lic -match $blockedLicenseRegex -or -not ($allowedLicenses -contains $lic)) {
                $failures.Add("BLOCKED_LICENSE_NUGET: $pkgName@$pkgVer ($lic)")
            }
        }
    }
}

# 4c. Check explicit SBOM/dependency manifest fixtures (used by CI & negative gate tests)
$sbomManifests = Get-ChildItem -Path $scanTarget -Recurse -Filter "dependency-licenses.json" -File -ErrorAction SilentlyContinue
foreach ($mf in $sbomManifests) {
    $data = Get-Content -Path $mf.FullName -Raw -Encoding UTF8 | ConvertFrom-Json
    foreach ($dep in $data.dependencies) {
        $lic = [string]$dep.license
        $components.Add(@{
            type = "library"
            name = [string]$dep.name
            version = [string]$dep.version
            purl = "pkg:generic/$($dep.name)@$($dep.version)"
            licenses = @(@{ license = @{ id = $lic } })
        })
        if ($lic -match $blockedLicenseRegex -or -not ($allowedLicenses -contains $lic)) {
            $failures.Add("BLOCKED_LICENSE_MANIFEST: $($dep.name)@$($dep.version) ($lic) in $($mf.FullName)")
        }
    }
}

# Write CycloneDX 1.5 SBOM
$sbomDir = Split-Path -Parent $sbomOutput
if (-not (Test-Path $sbomDir)) { New-Item -ItemType Directory -Path $sbomDir -Force | Out-Null }

$sbomDoc = [ordered]@{
    bomFormat = "CycloneDX"
    specVersion = "1.5"
    version = 1
    metadata = @{
        timestamp = [DateTime]::UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", [System.Globalization.CultureInfo]::InvariantCulture)
        component = @{
            type = "application"
            name = "PINNACLE"
            version = "0.1.0"
        }
    }
    components = @($components.ToArray())
}

$sbomDoc | ConvertTo-Json -Depth 10 | Set-Content -Path $sbomOutput -Encoding UTF8

if ($failures.Count -gt 0) {
    Write-Host "GOVERNANCE GATE FAILED ($($failures.Count) issues):" -ForegroundColor Red
    foreach ($err in $failures) {
        Write-Host "  - $err" -ForegroundColor Red
    }
    exit 2
}

Write-Host "GOVERNANCE GATE PASSED: $($components.Count) dependencies verified, 0 copyright/branding/secret/PCI/license violations. SBOM: $sbomOutput" -ForegroundColor Green
exit 0
