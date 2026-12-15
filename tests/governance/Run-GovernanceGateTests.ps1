<#
.SYNOPSIS
    Runs positive and negative verification fixtures for Step 0.1 Governance Gate.
#>
$ErrorActionPreference = "Stop"

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$gateScript = Join-Path $repoRoot "scripts\verify-governance.ps1"
$tmpRoot = Join-Path $env:TEMP ("pinnacle-gov-test-" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $tmpRoot -Force | Out-Null

try {
    # 1. Clean repo positive test
    & powershell -NoProfile -ExecutionPolicy Bypass -File $gateScript -RepoRoot $repoRoot -SbomOutPath (Join-Path $tmpRoot "clean-sbom.cdx.json")
    if ($LASTEXITCODE -ne 0) {
        throw "Expected clean repo governance gate to exit 0, got $LASTEXITCODE"
    }

    # 2. Negative test: GPL-3.0 package fixture
    $gplDir = Join-Path $tmpRoot "gpl-fixture"
    New-Item -ItemType Directory -Path $gplDir -Force | Out-Null
    '{"dependencies":[{"name":"bad-gpl-lib","version":"1.0.0","license":"GPL-3.0-only"}]}' | Set-Content (Join-Path $gplDir "dependency-licenses.json") -Encoding UTF8
    & powershell -NoProfile -ExecutionPolicy Bypass -File $gateScript -RepoRoot $repoRoot -FixtureDir $gplDir -SbomOutPath (Join-Path $tmpRoot "gpl-sbom.cdx.json")
    if ($LASTEXITCODE -eq 0) {
        throw "Expected GPL fixture to fail governance gate, but it exited 0"
    }

    # 3. Negative test: SSPL / AGPL package fixture
    $agplDir = Join-Path $tmpRoot "agpl-fixture"
    New-Item -ItemType Directory -Path $agplDir -Force | Out-Null
    '{"dependencies":[{"name":"bad-agpl-lib","version":"2.1.0","license":"AGPL-3.0-or-later"}]}' | Set-Content (Join-Path $agplDir "dependency-licenses.json") -Encoding UTF8
    & powershell -NoProfile -ExecutionPolicy Bypass -File $gateScript -RepoRoot $repoRoot -FixtureDir $agplDir -SbomOutPath (Join-Path $tmpRoot "agpl-sbom.cdx.json")
    if ($LASTEXITCODE -eq 0) {
        throw "Expected AGPL fixture to fail governance gate, but it exited 0"
    }

    # 4. Negative test: Secret + PCI PAN + Missing Copyright header
    $secDir = Join-Path $tmpRoot "secret-fixture"
    New-Item -ItemType Directory -Path $secDir -Force | Out-Null
    $fakeSecret = "sk_live_" + "51H8x9FakeKey1234567890"
    $fakePan = "4111" + "1111" + "1111" + "1111"
    "public class Leak { string s = `"$fakeSecret`"; string p = `"$fakePan`"; }" | Set-Content (Join-Path $secDir "Leak.cs") -Encoding UTF8
    & powershell -NoProfile -ExecutionPolicy Bypass -File $gateScript -RepoRoot $repoRoot -FixtureDir $secDir -SbomOutPath (Join-Path $tmpRoot "sec-sbom.cdx.json")
    if ($LASTEXITCODE -eq 0) {
        throw "Expected secret/PAN/copyright fixture to fail governance gate, but it exited 0"
    }

    # 5. Negative test: Single-N branding typo
    $brandDir = Join-Path $tmpRoot "brand-fixture"
    New-Item -ItemType Directory -Path $brandDir -Force | Out-Null
    $hdr = (Get-Content (Join-Path $repoRoot "compliance\copyright-header.txt") -Raw)
    $typoName = "PIN" + "ACLE"
    "/*`n$hdr`n*/`n// Brand: $typoName" | Set-Content (Join-Path $brandDir "Typo.cs") -Encoding UTF8
    & powershell -NoProfile -ExecutionPolicy Bypass -File $gateScript -RepoRoot $repoRoot -FixtureDir $brandDir -SbomOutPath (Join-Path $tmpRoot "brand-sbom.cdx.json")
    if ($LASTEXITCODE -eq 0) {
        throw "Expected $typoName typo fixture to fail governance gate, but it exited 0"
    }

    Write-Host "ALL GOVERNANCE POSITIVE & NEGATIVE GATE TESTS PASSED (5/5)." -ForegroundColor Green
    exit 0
}
finally {
    if (Test-Path $tmpRoot) {
        Remove-Item -Path $tmpRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}
exit 0
