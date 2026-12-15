# PINNACLE

PINNACLE is a hospitality platform with a cloud control plane, local outlet hub, shared domain and security libraries, administrative portal, and governance tooling. The project currently implements the cloud control plane, local outlet service, PostgreSQL tenant isolation, offline licensing, device pairing, backup and restore drills, and the React admin portal. Later hospitality phases are tracked in `docs/feature-status.md`.

## Repository layout

- `src/cloud/Pinnacle.ControlPlane` — ASP.NET Core cloud control plane and PostgreSQL migrations.
- `src/cloud/admin-portal` — React, TypeScript, and Vite platform-admin portal.
- `src/local-hub/Pinnacle.OutletService` — local outlet hub with mTLS and device trust.
- `src/local-hub/Pinnacle.Data` — local data and migration support.
- `src/shared` — contracts, domain, and security libraries.
- `contracts/proto` — shared gRPC service definitions.
- `tests/security` and `tests/integration` — .NET security and PostgreSQL integration tests.
- `scripts` and `tests/governance` — PostgreSQL setup and project governance checks.
- `docs` — setup, architecture decisions, compatibility, threat-model, and verification status.

## Prerequisites

- .NET 8 SDK
- Node.js 20 and npm
- PostgreSQL 16
- PowerShell for the project setup and governance scripts

The exact toolchain and current implementation status are recorded in `docs/AGENT_CHECKPOINT.md` and `docs/feature-status.md`.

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

Run the local outlet hub with:

```powershell
dotnet run --project src/local-hub/Pinnacle.OutletService/Pinnacle.OutletService.csproj
```

The hub binds to loopback HTTPS on port `5443` by default. Set `PINNACLE_HUB_PORT`, `PINNACLE_OUTLET_TENANT_ID`, and `PINNACLE_OUTLET_ID` to select another port or explicit outlet identity.

## Architecture

The Control Plane uses PostgreSQL role separation and FORCE ROW LEVEL SECURITY to isolate tenant data. Administration uses a separate control-plane scope. The local hub uses a private certificate authority, mTLS, device pairing, and local RBAC. Shared protobuf contracts and compliance registries provide boundaries for jurisdiction, payment, and aggregator integrations.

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

CI also restores and builds the solution, runs all .NET tests, builds the admin portal, and executes the governance gate. See `.github/workflows/ci-governance-and-build.yml`.

## Contributing

- Work from a focused branch and keep changes limited to the relevant component.
- Run the governance gate and applicable .NET or npm build and test commands before submitting changes.
- Add positive and negative tests for security-sensitive behavior.
- Update `docs/feature-status.md` only when implementation verification has actually been completed.
- Follow the project's existing project structure and source-header conventions.
