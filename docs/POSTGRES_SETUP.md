# PINNACLE PostgreSQL 16 Self-Setup Guide

You requested to install and configure PostgreSQL yourself using your own chosen password and understand exactly how PINNACLE sets up and isolates its database. This guide explains every component transparently.

---

## 1. Install PostgreSQL 16

1. Download **PostgreSQL 16** for Windows x64 from the official EnterpriseDB / PostgreSQL distribution (`https://www.enterprisedb.com/downloads/postgres-postgresql-downloads`) or run:
   ```powershell
   winget install --id PostgreSQL.PostgreSQL.16 --source winget --exact
   ```
2. During installation:
   - Choose your own superuser (`postgres`) password and save it securely (never commit it into Git or config files).
   - Keep port **`5432`** (recommended default) and locale **`C` / `UTF-8`**.
   - Ensure `C:\Program Files\PostgreSQL\16\bin` is added to your `PATH` so `psql`, `pg_dump`, and `pg_restore` work from PowerShell.
3. Note on leftover `C:\Program Files\PostgreSQL\18\data`: your machine currently has an old PostgreSQL 18 `data` folder with no running server binaries. Installing PostgreSQL 16 cleanly initializes a separate `16\data` cluster on port `5432` without touching `18\data`.

---

## 2. Why PINNACLE Uses Two Database Roles (Mandatory for RLS)

PostgreSQL superusers (`postgres`) and roles with `BYPASSRLS` automatically bypass Row-Level Security (`RLS`) policies! To make **Layer 2 Tenant Isolation (`ENABLE` + `FORCE ROW LEVEL SECURITY`)** cryptographically and engine-enforced:

1. **Migration / Admin Role (`postgres` or `pinnacle_migrator`):**
   - Runs DDL migrations (`src/cloud/Pinnacle.ControlPlane/Migrations/*.sql`), creates tables, indexes, and defines `ENABLE` + `FORCE ROW LEVEL SECURITY` policies.
2. **Runtime Application Role (`pinnacle_app_runtime`):**
   - Created with **`NOSUPERUSER NOCREATEDB NOCREATEROLE NOBYPASSRLS`**.
   - Granted only `SELECT, INSERT, UPDATE, DELETE` on application tables (no DDL ownership).
   - Every tenant-scoped request in `Pinnacle.ControlPlane` opens a PostgreSQL transaction and sets:
     ```sql
     SELECT set_config('app.current_tenant_id', '<verified-tenant-uuid>', true);
     ```
   - Because `pinnacle_app_runtime` is NOT the table owner and does NOT have `BYPASSRLS`, PostgreSQL rejects or returns `0 rows` for any cross-tenant query even if application SQL had a bug!
3. **Physical Separation of `platform_admins`:**
   - `platform_admins` lives in an isolated `control_admin` schema with zero access to restaurant operational data and separate auth scope.

---

## 3. Databases Created for PINNACLE

| Database | Purpose | Owner / Runtime Role |
| --- | --- | --- |
| `pinnacle_control` | Cloud Control Plane (`tenants`, `outlets`, `jurisdiction_packs`, `payment_provider_catalog`, `aggregator_catalog`, `entitlement_bundles`, `platform_admins`) | Migrations via `postgres` (or migrator); runtime via `pinnacle_app_runtime` |
| `pinnacle_control_test` | Isolated integration & negative security test DB (`TenantIsolationTests`, `BackupRestoreDrillTests`) | Same split (`postgres` migrates, `pinnacle_app_runtime` executes queries) |

---

## 4. Setup Steps (Using Your Own Passwords)

Run the interactive setup helper (prompts securely for your passwords without echoing or saving them to disk):

```powershell
./scripts/setup-postgres.ps1
```

Or run the equivalent SQL manually in `psql -U postgres`:

```sql
-- 1. Create the unprivileged non-BYPASSRLS runtime role (replace with your chosen strong password)
CREATE ROLE pinnacle_app_runtime WITH LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOBYPASSRLS PASSWORD 'YOUR_CHOSEN_RUNTIME_PASSWORD';

-- 2. Create Control Plane & Test databases
CREATE DATABASE pinnacle_control;
CREATE DATABASE pinnacle_control_test;
```

Then configure your local PowerShell session environment variables (never commit these):

```powershell
$env:PINNACLE_PG_ADMIN_CONN = "Host=localhost;Port=5432;Database=pinnacle_control_test;Username=postgres;Password=YOUR_POSTGRES_PASSWORD"
$env:PINNACLE_PG_APP_CONN   = "Host=localhost;Port=5432;Database=pinnacle_control_test;Username=pinnacle_app_runtime;Password=YOUR_RUNTIME_PASSWORD"
```

Once configured, `Pinnacle.ControlPlane` applies migrations automatically with `PINNACLE_PG_ADMIN_CONN`, and runs all API queries and `TenantIsolationTests` strictly under `PINNACLE_PG_APP_CONN` (`pinnacle_app_runtime`).
