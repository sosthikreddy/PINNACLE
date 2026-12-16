# PINNACLE

PINNACLE is a hospitality platform with a cloud control plane, local outlet services, shared libraries, web portals, native clients, and governance tooling. See `docs/feature-status.md` for implementation and verification status.

## Repository layout

- `src/cloud/Pinnacle.ControlPlane` — ASP.NET Core cloud control plane and PostgreSQL migrations.
- `src/cloud` — Control Plane, supporting cloud services, and the React/TypeScript admin portal.
- `src/local-hub` — outlet service, local QR host, data, media, and hardware-abstraction projects.
- `src/shared` — contracts, domain, and security libraries shared across services and clients.
- `src/windows` and `src/android` — native desktop and Android applications.
- `src/guest-qr` — React, TypeScript, and Vite guest ordering portal.
- `contracts/proto` — shared gRPC service definitions.
- `tests` — .NET security, integration, hardware-simulation, chaos, and Windows view-model tests.
- `scripts` and `tests/governance` — PostgreSQL setup and project governance checks.
- `docs` — setup, architecture decisions, compatibility, threat-model, and verification status.

## Prerequisites

- .NET 8 SDK
- Node.js 20 and npm
- PostgreSQL 16
- PowerShell for the project setup and governance scripts

Android builds additionally use Java 17 and Gradle 8.9. Windows desktop builds use `src/windows/Pinnacle.Windows.sln` on Windows. The current implementation status is recorded in `docs/feature-status.md`.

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

For the guest portal, use the same commands from `src/guest-qr`.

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

Run the guest portal in development mode from `src/guest-qr` with `npm run dev`.

Run the local outlet hub with:

```powershell
dotnet run --project src/local-hub/Pinnacle.OutletService/Pinnacle.OutletService.csproj
```

The hub binds to loopback HTTPS on port `5443` by default. Set `PINNACLE_HUB_PORT`, `PINNACLE_OUTLET_TENANT_ID`, and `PINNACLE_OUTLET_ID` to select another port or explicit outlet identity.

## Architecture

The .NET services and shared libraries are in the root `Pinnacle.sln`; Windows desktop apps have a separate solution, and Android apps use the Gradle workspace. The Control Plane uses separate PostgreSQL admin/runtime roles and FORCE ROW LEVEL SECURITY for tenant isolation. Local outlet services provide local workflows and device trust; shared contracts, protobuf definitions, and compliance registries define integration boundaries. Web portals are under `src/cloud/admin-portal` and `src/guest-qr`.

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

Build and test Android modules from `src/android`:

```powershell
gradle verifyNoCopyleftDeps testDebugUnitTest assembleDebug --no-daemon
```

CI runs the governance gate, .NET build and tests, both web portal builds, Windows build, and Android checks. See `.github/workflows/ci-governance-and-build.yml` for the verified commands.

## Contributing

- Work from a focused branch and keep changes limited to the relevant component.
- Run the governance gate and applicable .NET/npm builds and tests; run the Windows or Android checks when changing those clients.
- Add positive and negative tests for security-sensitive behavior.
- Update `docs/feature-status.md` only when implementation verification has actually been completed, following its status lifecycle.
- Follow the project's existing project structure and source-header conventions.
