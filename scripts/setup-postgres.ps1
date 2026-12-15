<#
.SYNOPSIS
    Interactive PostgreSQL 16 setup helper for PINNACLE.
    Prompts securely for passwords (never hardcoded or saved to repo).
#>
[CmdletBinding()]
param(
    [string]$PgHost = "localhost",
    [int]$PgPort = 5432,
    [string]$AdminUser = "postgres",
    [string]$RuntimeUser = "pinnacle_app_runtime",
    [string[]]$Databases = @("pinnacle_control", "pinnacle_control_test")
)

$ErrorActionPreference = "Stop"

$psql = Get-Command psql -ErrorAction SilentlyContinue
if (-not $psql) {
    $candidate = "C:\Program Files\PostgreSQL\16\bin\psql.exe"
    if (Test-Path $candidate) {
        $psqlPath = $candidate
    } else {
        throw "psql.exe not found. Please install PostgreSQL 16 first (see docs/POSTGRES_SETUP.md) and ensure bin/ is on PATH."
    }
} else {
    $psqlPath = $psql.Source
}

$adminSecure = Read-Host "Enter PostgreSQL superuser ($AdminUser) password" -AsSecureString
$runtimeSecure = Read-Host "Choose a strong password for non-BYPASSRLS runtime role ($RuntimeUser)" -AsSecureString

$bstrAdmin = [System.Runtime.InteropServices.Marshal]::SecureStringToBSTR($adminSecure)
$bstrRuntime = [System.Runtime.InteropServices.Marshal]::SecureStringToBSTR($runtimeSecure)

try {
    $adminPlain = [System.Runtime.InteropServices.Marshal]::PtrToStringAuto($bstrAdmin)
    $runtimePlain = [System.Runtime.InteropServices.Marshal]::PtrToStringAuto($bstrRuntime)

    $env:PGPASSWORD = $adminPlain
    $escapedRuntimePass = $runtimePlain.Replace("'", "''")

    $roleSql = @"
DO `$`$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = '$RuntimeUser') THEN
        EXECUTE format('CREATE ROLE %I WITH LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOBYPASSRLS PASSWORD %L', '$RuntimeUser', '$escapedRuntimePass');
    ELSE
        EXECUTE format('ALTER ROLE %I WITH NOSUPERUSER NOCREATEDB NOCREATEROLE NOBYPASSRLS PASSWORD %L', '$RuntimeUser', '$escapedRuntimePass');
    END IF;
END
`$`$;
"@
    $roleSql | & $psqlPath -h $PgHost -p $PgPort -U $AdminUser -d postgres -v ON_ERROR_STOP=1
    if ($LASTEXITCODE -ne 0) { throw "Failed to create/update $RuntimeUser role." }

    foreach ($db in $Databases) {
        $exists = & $psqlPath -h $PgHost -p $PgPort -U $AdminUser -d postgres -tAc "SELECT 1 FROM pg_database WHERE datname = '$db'"
        if ($exists -ne "1") {
            & $psqlPath -h $PgHost -p $PgPort -U $AdminUser -d postgres -v ON_ERROR_STOP=1 -c "CREATE DATABASE $db;"
            if ($LASTEXITCODE -ne 0) { throw "Failed to create database $db." }
        }
        & $psqlPath -h $PgHost -p $PgPort -U $AdminUser -d $db -v ON_ERROR_STOP=1 -c "GRANT CONNECT ON DATABASE $db TO $RuntimeUser;"
    }

    Write-Host "PostgreSQL setup complete! Set these environment variables in your PowerShell session before running tests:" -ForegroundColor Green
    Write-Host "  `$env:PINNACLE_PG_ADMIN_CONN = `"Host=$PgHost;Port=$PgPort;Database=pinnacle_control_test;Username=$AdminUser;Password=<YOUR_ADMIN_PASSWORD>`""
    Write-Host "  `$env:PINNACLE_PG_APP_CONN   = `"Host=$PgHost;Port=$PgPort;Database=pinnacle_control_test;Username=$RuntimeUser;Password=<YOUR_RUNTIME_PASSWORD>`""
}
finally {
    $env:PGPASSWORD = $null
    [System.Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstrAdmin)
    [System.Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstrRuntime)
}
