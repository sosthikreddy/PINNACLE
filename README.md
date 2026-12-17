# PINNACLE

PINNACLE is a hospitality platform with cloud services, a local outlet hub, shared domain and security libraries, native Windows and Android apps, web portals, and governance tooling. The current implementation and verification status for each feature is tracked in `docs/feature-status.md`.

## Repository layout

- `src/cloud/Pinnacle.ControlPlane` — ASP.NET Core cloud control plane and PostgreSQL migrations.
- `src/cloud` — Control Plane, Edge Relay, Sync Vault, Support Broker, and React/TypeScript portals.
- `src/local-hub` — Outlet Service, local QR host, data and migration support, media, and hardware abstraction.
- `src/shared` — shared contracts, domain, and security libraries.
- `src/windows` and `src/android` — native Windows applications and Android application/modules.
- `src/guest-qr` — React, TypeScript, and Vite guest QR ordering app.
- `contracts/proto` — shared gRPC service definitions.
- `tests` — .NET security, PostgreSQL integration, hardware simulation, chaos, and Windows view-model tests; governance checks are in `tests/governance`.
- `scripts` — PostgreSQL setup and governance verification.
- `docs` — PostgreSQL setup, architecture decisions, compatibility, threat model, and verification status.

## Prerequisites

- .NET 8 SDK
- Node.js 20 and npm
- PostgreSQL 16
- PowerShell for the project setup and governance scripts

Android development additionally requires JDK 17, Gradle 8.9, and the Android SDK. The Windows application solution targets Windows; its build is run on Windows in CI. The exact toolchain and current implementation status are recorded in `docs/AGENT_CHECKPOINT.md` and `docs/feature-status.md`.

## Setup

Install PostgreSQL 16 and use the interactive setup helper from a PowerShell terminal at the project root:

```powershell
./scripts/setup-postgres.ps1
```

The helper creates the runtime role and databases, applies the Control Plane migrations, and can set `PINNACLE_PG_ADMIN_CONN` and `PINNACLE_PG_APP_CONN` for the current user. Keep database passwords out of source files. See `docs/POSTGRES_SETUP.md` for manual setup and role details.

Restore and build the .NET solution:

```powershell
dotnet restore Pinnacle.sln
dotnet build Pinnacle.sln --no-restore -c Release -m:1
```

Install and build the admin portal:

```powershell
cd src/cloud/admin-portal
npm ci
npm run build
```

The client portal and guest QR app use the same `npm ci` and `npm run build` commands from `src/cloud/client-portal` and `src/guest-qr`, respectively.

## Usage

Run the Control Plane from the project root after configuring the PostgreSQL connection variables:

```powershell
dotnet run --project src/cloud/Pinnacle.ControlPlane/Pinnacle.ControlPlane.csproj
```

The Control Plane exposes `GET /health` and onboarding, tenant, outlet, and platform-admin APIs. Run a web app in development mode from its directory with:

```powershell
cd src/cloud/admin-portal # or src/cloud/client-portal or src/guest-qr
npm run dev
```

Run the local outlet hub with:

```powershell
dotnet run --project src/local-hub/Pinnacle.OutletService/Pinnacle.OutletService.csproj
```

The hub binds to loopback HTTPS on port `5443` by default. Set `PINNACLE_HUB_PORT`, `PINNACLE_OUTLET_TENANT_ID`, and `PINNACLE_OUTLET_ID` to select another port or explicit outlet identity.

## Architecture

The cloud services provide control-plane APIs, opt-in relay and sync, and scoped support access. The Control Plane uses separate PostgreSQL admin/runtime roles and FORCE ROW LEVEL SECURITY to isolate tenant data. The local hub provides outlet services, local QR hosting, data/media support, and hardware abstraction, with mTLS, device pairing, and local RBAC. Shared contracts, domain, and security libraries are used across services and clients. The web portals, Windows apps, and Android apps provide platform-specific interfaces.

Use `docs/DECISIONS_LOCKED.json` for architectural decisions and `docs/compatibility-matrix.md` for verified versus planned integrations. Preserve the project's copyright and license header conventions for source files.

## Testing

With PostgreSQL 16 and `PINNACLE_PG_ADMIN_CONN`/`PINNACLE_PG_APP_CONN` configured, run:

```powershell
dotnet test Pinnacle.sln --no-build -c Release
```

Run the governance and license gate:

```powershell
./tests/governance/Run-GovernanceGateTests.ps1
```

Run Android dependency-license verification, unit tests, and debug APK assembly from `src/android` with JDK 17, Gradle 8.9, and the Android SDK available:

```powershell
gradle verifyNoCopyleftDeps testDebugUnitTest assembleDebug --no-daemon
```

Build the Windows apps from the ******itory root on Windows:

```powershell
dotnet restore src/windows/Pinnacle.Windows.sln
dotnet build src/windows/Pinnacle.Windows.sln --no-restore -c Release -p:Platform=x64 -m:1
```

CI restores and tests the .NET solution, builds the admin portal and Windows apps, runs the Android checks, and executes the governance gate. See `.github/workflows/ci-governance-and-build.yml`.

## Contributing

- Work from a focused branch and keep changes limited to the relevant component.
- Run the governance gate and the applicable .NET, npm, Android, or Windows build and test commands before submitting changes.
- Add positive and negative tests for security-sensitive behavior.
- Update `docs/feature-status.md` only when implementation verification has actually been completed.
- Follow the project's existing project structure and source-header conventions.
