<#
.SYNOPSIS
    Interactive PostgreSQL 16 setup helper for PINNACLE.
    Prompts securely for passwords (never hardcoded or saved to repo), creates pinnacle_app_runtime (NOSUPERUSER NOBYPASSRLS),
    creates databases, applies Control Plane RLS migrations, and optionally binds PINNACLE_PG_* User env vars.
#>
[CmdletBinding()]
param(
    [string]$PgHost = "localhost",
    [int]$PgPort = 5432,
    [string]$AdminUser = "postgres",
    [string]$RuntimeUser = "pinnacle_app_runtime",
    [string[]]$Databases = @("pinnacle_control", "pinnacle_control_test"),
    [switch]$SaveUserEnv = $true
)

$ErrorActionPreference = "Stop"

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$migrationsDir = Join-Path $repoRoot "src\cloud\Pinnacle.ControlPlane\Migrations"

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

$adminSecure = Read-Host "Enter PostgreSQL superuser ($AdminUser) password for ${PgHost}:${PgPort}" -AsSecureString
$runtimeSecure = Read-Host "Enter password for non-BYPASSRLS runtime role ($RuntimeUser) [press Enter to auto-generate]" -AsSecureString

$bstrAdmin = [IntPtr]::Zero
$bstrRuntime = [IntPtr]::Zero
$bstrAdmin = [System.Runtime.InteropServices.Marshal]::SecureStringToBSTR($adminSecure)
$bstrRuntime = [System.Runtime.InteropServices.Marshal]::SecureStringToBSTR($runtimeSecure)

try {
    $adminPlain = [System.Runtime.InteropServices.Marshal]::PtrToStringAuto($bstrAdmin)
    $runtimePlain = [System.Runtime.InteropServices.Marshal]::PtrToStringAuto($bstrRuntime)

    if ([string]::IsNullOrWhiteSpace($runtimePlain)) {
        $rtBytes = New-Object byte[] 18
        [System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($rtBytes)
        $runtimePlain = ([System.BitConverter]::ToString($rtBytes) -replace '-', '').ToLowerInvariant()
        Write-Host "Generated cryptographic random password for $RuntimeUser." -ForegroundColor Cyan
    }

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

    $migrationFiles = @()
    if (Test-Path $migrationsDir) {
        $migrationFiles = Get-ChildItem -Path $migrationsDir -Filter "*.sql" -File | Sort-Object Name
    }

    foreach ($db in $Databases) {
        $exists = & $psqlPath -h $PgHost -p $PgPort -U $AdminUser -d postgres -tAc "SELECT 1 FROM pg_database WHERE datname = '$db'"
        if ($exists -ne "1") {
            & $psqlPath -h $PgHost -p $PgPort -U $AdminUser -d postgres -v ON_ERROR_STOP=1 -c "CREATE DATABASE $db;"
            if ($LASTEXITCODE -ne 0) { throw "Failed to create database $db." }
        }
        & $psqlPath -h $PgHost -p $PgPort -U $AdminUser -d $db -v ON_ERROR_STOP=1 -c "GRANT CONNECT ON DATABASE $db TO $RuntimeUser;"
        if ($LASTEXITCODE -ne 0) { throw "Failed to grant connect on $db." }

        & $psqlPath -h $PgHost -p $PgPort -U $AdminUser -d $db -v ON_ERROR_STOP=1 -c "CREATE TABLE IF NOT EXISTS public.schema_migrations (migration_id TEXT PRIMARY KEY, applied_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW());"
        if ($LASTEXITCODE -ne 0) { throw "Failed to initialize schema_migrations on $db." }

        foreach ($mf in $migrationFiles) {
            $applied = & $psqlPath -h $PgHost -p $PgPort -U $AdminUser -d $db -tAc "SELECT 1 FROM public.schema_migrations WHERE migration_id = '$($mf.Name)'"
            if ($applied -ne "1") {
                & $psqlPath -h $PgHost -p $PgPort -U $AdminUser -d $db -v ON_ERROR_STOP=1 -f $mf.FullName
                if ($LASTEXITCODE -ne 0) { throw "Failed applying $($mf.Name) on $db." }
                & $psqlPath -h $PgHost -p $PgPort -U $AdminUser -d $db -v ON_ERROR_STOP=1 -c "INSERT INTO public.schema_migrations (migration_id) VALUES ('$($mf.Name)') ON CONFLICT DO NOTHING;"
                if ($LASTEXITCODE -ne 0) { throw "Failed recording $($mf.Name) on $db." }
            }
        }
    }

    $adminConn = "Host=$PgHost;Port=$PgPort;Database=pinnacle_control_test;Username=$AdminUser;Password=$adminPlain"
    $appConn = "Host=$PgHost;Port=$PgPort;Database=pinnacle_control_test;Username=$RuntimeUser;Password=$runtimePlain"

    if ($SaveUserEnv) {
        [Environment]::SetEnvironmentVariable("PINNACLE_PG_ADMIN_CONN", $adminConn, "User")
        [Environment]::SetEnvironmentVariable("PINNACLE_PG_APP_CONN", $appConn, "User")
        Write-Host "PostgreSQL setup & RLS migrations complete on ${PgHost}:${PgPort}! User env vars PINNACLE_PG_ADMIN_CONN and PINNACLE_PG_APP_CONN updated." -ForegroundColor Green
    } else {
        Write-Host "PostgreSQL setup & RLS migrations complete on ${PgHost}:${PgPort}." -ForegroundColor Green
    }
}
finally {
    $env:PGPASSWORD = $null
    $adminPlain = $null
    $runtimePlain = $null
    if ($bstrAdmin -ne [IntPtr]::Zero) { [System.Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstrAdmin) }
    if ($bstrRuntime -ne [IntPtr]::Zero) { [System.Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstrRuntime) }
}
