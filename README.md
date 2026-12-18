# PINNACLE

PINNACLE is a hospitality platform with cloud and local services, shared libraries, browser and native clients, and governance tooling. See `docs/feature-status.md` for current implementation and verification status.

## Repository layout

- `src/cloud/Pinnacle.ControlPlane` — ASP.NET Core cloud control plane and PostgreSQL migrations.
- `src/cloud` — SyncVault, SupportBroker, EdgeRelay, and React/TypeScript admin and client portals.
- `src/local-hub` — OutletService, LocalQrHost, data, hardware, and media components.
- `src/shared` — contracts, domain, and security libraries shared across services and clients.
- `src/windows` and `src/android` — native desktop and Android applications.
- `src/guest-qr` — React, TypeScript, and Vite guest ordering application.
- `contracts/proto` — shared gRPC service definitions.
- `tests` — .NET security, PostgreSQL integration, hardware-simulation, chaos, and Windows view-model tests.
- `scripts` and `tests/governance` — PostgreSQL setup and project governance checks.
- `docs` — setup, architecture decisions, compatibility, threat-model, and verification status.

## Prerequisites

- .NET 8 SDK
- Node.js 20 and npm
- PostgreSQL 16
- PowerShell for the project setup and governance scripts

Android builds additionally require Java 17, Gradle 8.9, and the Android SDK; build Windows desktop apps on Windows. The current implementation status is recorded in `docs/feature-status.md`.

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

The client portal and guest QR application use the same commands from `src/cloud/client-portal` and `src/guest-qr`, respectively.

## Usage

Run the Control Plane from the project root after configuring the PostgreSQL connection variables:

```powershell
dotnet run --project src/cloud/Pinnacle.ControlPlane/Pinnacle.ControlPlane.csproj
```

The Control Plane exposes `GET /health` and onboarding, tenant, outlet, and platform-admin APIs. Run the React portal in development mode with:

```powershell
cd src/cloud/admin-portal
npm run dev
```

Run the client portal or guest QR app with `npm run dev` from `src/cloud/client-portal` or `src/guest-qr`.

Run the local outlet hub with:

```powershell
dotnet run --project src/local-hub/Pinnacle.OutletService/Pinnacle.OutletService.csproj
```

The hub binds to loopback HTTPS on port `5443` by default. Set `PINNACLE_HUB_PORT`, `PINNACLE_OUTLET_TENANT_ID`, and `PINNACLE_OUTLET_ID` to select another port or explicit outlet identity.

## Architecture

Cloud services provide control-plane, sync, support, and edge-relay capabilities; the admin and client portals are browser applications. The local hub includes outlet, guest-ordering, data, hardware, and media components. Shared domain, security, and protobuf contracts support cloud and local services, while native Windows and Android apps provide outlet and staff clients. The Control Plane uses PostgreSQL role separation and FORCE ROW LEVEL SECURITY to isolate tenant data; the local hub uses a private certificate authority, mTLS, device pairing, and local RBAC.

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

Build the Windows desktop solution on Windows:

```powershell
dotnet restore src/windows/Pinnacle.Windows.sln
dotnet build src/windows/Pinnacle.Windows.sln --no-restore -c Release -p:Platform=x64 -m:1
```

From `src/android`, run the Android license check, unit tests, and debug assembly:

```powershell
gradle verifyNoCopyleftDeps testDebugUnitTest assembleDebug --no-daemon
```

CI restores, builds, and tests the .NET solution; builds the admin portal and Windows applications; runs the governance gate; and verifies, tests, and assembles Android apps. See `.github/workflows/ci-governance-and-build.yml`.

## Contributing

- Work from a focused branch and keep changes limited to the relevant component.
- Run the governance gate and applicable .NET or npm build and test commands before submitting changes.
- Add positive and negative tests for security-sensitive behavior.
- Update `docs/feature-status.md` only when implementation verification has actually been completed.
- Follow the project's existing project structure and source-header conventions.
