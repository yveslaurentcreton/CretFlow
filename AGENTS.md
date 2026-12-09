# CretFlow agent instructions

These instructions apply to the whole repository, for contributors and for
coding agents alike.

CretFlow is a self-hosted tool that runs personal automations, called flows,
between the systems a freelance consultant works in. See [`README.md`](README.md).

## Build, test and format

The .NET SDK version is pinned in [`global.json`](global.json). From the
repository root:

```sh
dotnet build                                  # warnings fail the build
dotnet test                                   # Microsoft.Testing.Platform, xUnit.net v3
dotnet format --verify-no-changes             # the formatting check CI runs; drop the flag to fix
dotnet run --project src/CretFlow.AppHost     # the API for development, with the Aspire dashboard
```

The API reads its settings from `CRETFLOW_` environment variables into options
classes that are checked at start, so a missing or invalid value stops it with
a message naming the variable. The development launch profile sets them and
keeps the database and the key ring in `.data/` at the repository root, which
Git ignores.

CI runs build and tests on Linux, Windows and macOS, and the formatting check
on Linux ([`.github/workflows/ci.yml`](.github/workflows/ci.yml)). Run the same
before you push.

## Layout

- `src/CretFlow.Api`: the host and its edge. The parts of the domain are
  folders inside it (Access, Connections, Flows, Runs, Live, Settings, Data);
  a folder appears with its first code.
- `src/CretFlow.Connectors`: contracts for connectors and nodes and the
  provider-neutral calendar model. Pure logic: no I/O, and no reference
  beyond the .NET base libraries.
- `src/CretFlow.Connectors.*`: one project per connector (Microsoft 365,
  Google, Demo).
- `src/CretFlow.AppHost`: Aspire, for development only.
- `tests/`: one test project per tested project; test files end in `Tests.cs`.

Build rules for every project are in `Directory.Build.props`, package versions
in `Directory.Packages.props`, style rules in `.editorconfig`.

## Data

`src/CretFlow.Api/Data` holds the `DbContext` (SQLite through EF Core), the
migrations, the backups and the instance lease. The mapping of an entity is an
`IEntityTypeConfiguration<T>` beside the code of its part. Time columns that
are queried are UTC `DateTime`. Add a migration with the local tool:

```sh
dotnet tool restore
dotnet ef migrations add <Name> --project src/CretFlow.Api --output-dir Data/Migrations
```

At start the API backs the database up into `backups/` and then applies
pending migrations; `dotnet CretFlow.Api.dll migrate` does the same as a
separate step, and `migrate --release-lock` removes a migration lock that a
crash left behind. Use-case tests start the API in memory on a real SQLite
file in a temporary directory per test (`CretFlowApplication`).

## Logs and telemetry

Logs are JSON on standard output, written through `[LoggerMessage]` methods.
They carry ids, counts, codes and durations, never a token, secret or calendar
content; `LoggingTests` checks this. OpenTelemetry exports traces, metrics and
logs over OTLP only when `OTEL_EXPORTER_OTLP_ENDPOINT` is set. `/healthz`
answers while the process runs; `/readyz` checks the database, the migrations
and the instance lease, and names only the checks that failed.

## The connector boundary

A connector project references `CretFlow.Connectors` only, never the host;
the host references the connectors. `ConnectorBoundaryTests` fails when a
connector references anything else, or when `CretFlow.Connectors` references
anything beyond the base libraries.

## Commits

[Conventional Commits](https://www.conventionalcommits.org): a lower-case
subject after the type and scope, without a full stop, for example
`feat(api): serve the health endpoints`. One logical change per commit.

## Public repository

Treat everything here as public. Follow [`CONTRIBUTING.md`](CONTRIBUTING.md): English
only, sample data only, no credentials, and the private-data check before a
push.
