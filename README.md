# PINNACLE

PINNACLE is a local-first restaurant point-of-sale and hospitality operations platform. This project contains .NET 8 services and libraries, shared Protobuf contracts, a cloud admin portal, compliance data, and automated verification. Implementation and planned work are tracked in [docs/feature-status.md](docs/feature-status.md).

## Architecture

- **Cloud control plane** (`src/cloud/Pinnacle.ControlPlane`): ASP.NET Core API for onboarding, catalogs, tenant administration, entitlements, and releases, backed by PostgreSQL.
- **Local outlet hub** (`src/local-hub`): outlet service with HTTPS/mTLS and gRPC, database migrations and POS services, media processing, and hardware abstractions.
- **Shared components** (`src/shared`): domain, security, and generated service contracts sourced from [`contracts/proto`](contracts/proto).
- **Admin portal** (`src/cloud/admin-portal`): React and TypeScript interface for the control plane.
- **Compliance and project guidance**: jurisdiction/provider data is in [`compliance`](compliance); design decisions, compatibility, threat-model, and verification status are in [`docs`](docs).

## Prerequisites

- .NET 8 SDK for the solution and its tests.
- PostgreSQL 16 for the database-backed services and tests.
- PowerShell for the setup and governance scripts.
- Node.js 20 and npm for the admin portal.

## Setup and usage

From the project root, set up PostgreSQL and its application/migration roles using the setup guide and helper:

```powershell
./scripts/setup-postgres.ps1
```

See [docs/POSTGRES_SETUP.md](docs/POSTGRES_SETUP.md) for PostgreSQL requirements and connection configuration. Keep connection strings and passwords out of source control.

Restore and build the .NET solution:

```sh
dotnet restore Pinnacle.sln
dotnet build Pinnacle.sln --no-restore -c Release -m:1
```

With the PostgreSQL connection settings configured, run the control plane:

```sh
dotnet run --project src/cloud/Pinnacle.ControlPlane
```

The service exposes a `/health` endpoint. To run the admin portal in development, from its directory install the locked dependencies and start Vite:

```sh
cd src/cloud/admin-portal
npm ci
npm run dev
```

## Testing and verification

Run the governance positive/negative checks from the project root:

```powershell
./tests/governance/Run-GovernanceGateTests.ps1
```

After restoring and building the solution, run the .NET tests:

```sh
dotnet test Pinnacle.sln --no-build -c Release
```

Database-backed tests require PostgreSQL and the connection settings described in [docs/POSTGRES_SETUP.md](docs/POSTGRES_SETUP.md). Verify the governance/SBOM gate and build the portal with:

```powershell
./scripts/verify-governance.ps1
```

```sh
cd src/cloud/admin-portal
npm ci
npm run build
```

These are the verification commands used by [the CI workflow](.github/workflows/ci-governance-and-build.yml).

## Contributing

Before changing a feature, review [docs/feature-status.md](docs/feature-status.md), [docs/compatibility-matrix.md](docs/compatibility-matrix.md), and relevant design documentation. Include or update tests and documentation for behavior changes, follow the header in `compliance/copyright-header.txt` for new source files, and run the applicable checks above. Keep feature and compatibility claims aligned with their verification status.
