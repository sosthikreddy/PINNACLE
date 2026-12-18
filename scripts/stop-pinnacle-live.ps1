<#
.SYNOPSIS
    Stops all background PINNACLE live test processes started by start-pinnacle-live.ps1.
#>
[CmdletBinding()]
param(
    [string]$RuntimeRoot = ""
)

$ErrorActionPreference = "SilentlyContinue"
if ([string]::IsNullOrWhiteSpace($RuntimeRoot)) {
    $RuntimeRoot = Join-Path $env:LOCALAPPDATA "PINNACLE\Live"
}

$pidFile = Join-Path $RuntimeRoot "pids.json"
if (Test-Path $pidFile) {
    $data = Get-Content -Path $pidFile -Raw | ConvertFrom-Json
    foreach ($entry in $data.processes) {
        if ($entry.pid) {
            Stop-Process -Id ([int]$entry.pid) -Force -ErrorAction SilentlyContinue
        }
    }
    Remove-Item -Force $pidFile -ErrorAction SilentlyContinue
    Write-Host "Stopped all recorded PINNACLE live processes." -ForegroundColor Green
} else {
    Write-Host "No active pids.json found at $pidFile." -ForegroundColor Yellow
}
