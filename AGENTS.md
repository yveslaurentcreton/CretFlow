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

The frontend lives in `src/CretFlow.Web` (React, TypeScript, Vite); its
Node.js version is in `.nvmrc` there. From that directory:

```sh
npm ci                # install exactly what package-lock.json lists
npm run lint          # ESLint, including the message catalogue check
npm run typecheck     # tsc
npm test              # Vitest
npm run build         # the production build, into src/CretFlow.Api/wwwroot
npm run dev           # the development server; /api goes to the API on port 5180
```

The API serves the production build from its web root, with a fallback to
`index.html` for every page route; unknown `/api` paths answer 404. Build the
frontend before `dotnet publish` so the build is part of the published output.

CI runs build and tests on Linux, Windows and macOS, the formatting check on
Linux, and the frontend checks above on Linux
([`.github/workflows/ci.yml`](.github/workflows/ci.yml)). Run the same before
you push.

## Layout

- `src/CretFlow.Api`: the host and its edge. The parts of the domain are
  folders inside it (Access, Connections, Flows, Runs, Live, Settings, Data);
  a folder appears with its first code.
- `src/CretFlow.Connectors`: contracts for connectors and nodes and the
  provider-neutral calendar model. Pure logic: no I/O, and no reference
  beyond the .NET base libraries.
- `src/CretFlow.Connectors.*`: one project per connector (Microsoft 365,
  Google, Demo).
- `src/CretFlow.Web`: the frontend. `src/app` holds the shell (sidebar, top
  bar, owner menu, theme, router, session check), `src/screens` the screens,
  `src/api` one typed wrapper per API resource, `src/styles` the design tokens
  (`tokens.css`) and the CSS, and `src/messages/en.json` every text a user
  reads. Tests stand beside the sources (`*.test.ts`, `*.test.tsx`).
- `src/CretFlow.AppHost`: Aspire, for development only.
- `tests/`: one test project per tested project; test files end in `Tests.cs`.

Build rules for every project are in `Directory.Build.props`, package versions
in `Directory.Packages.props`, style rules in `.editorconfig`.

## Frontend

- Every user-visible text comes from `src/messages/en.json` through `t()`.
  The lint rule `cretflow/no-literal-ui-text` (in `eslint/`) fails on text
  written straight into JSX: text between tags and strings in attributes a
  user reads, such as `aria-label`, `title`, `alt` and `placeholder`.
- The shell asks `GET /api/session` first. Without a session (401) it asks
  `GET /api/setup`: while no owner exists (204) every page shows the
  first-start screen, afterwards (404) the sign-in screen; nothing of the
  shell renders.
- State-changing requests go through `sendJson` in `src/api/http.ts`, which
  sends the anti-forgery token from the `XSRF-TOKEN` cookie in the
  `X-XSRF-TOKEN` header. `GET /api/session` renews that cookie, so check the
  session again after signing in or out.
- The router is a small module over the History API (`src/app/router.ts`);
  no router package. Links use the `Link` component.
- Styles use the `--cf-` custom properties of `src/styles/tokens.css`. The
  theme follows the system until the owner chooses one in the owner menu;
  the choice is kept in the browser's local storage.
- Packages are limited to the agreed list: React, React DOM, TypeScript,
  Vite with its React plugin, Vitest with jsdom, ESLint with its JavaScript,
  TypeScript and React Hooks rules and `globals`, and the React type
  definitions. Discuss any other package before adding it.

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

## Access

`src/CretFlow.Api/Access` holds the single owner account on ASP.NET Core
Identity with its EF Core stores (`OwnerUser`, `OwnerUserManager`), the
cookie session, anti-forgery, the sign-in rate limit and the lockout.

- Every endpoint requires the signed-in owner (the authorization fallback
  policy). An endpoint that must work without a session calls
  `AllowAnonymous()` and is added to the list in `AnonymousAccessTests`,
  which fails otherwise. Today: `/healthz`, `/readyz`, `GET` and `POST
  /api/session`, `/api/setup` (404 once the owner exists), the page and the
  files it loads.
- Every `POST`, `PUT`, `PATCH` and `DELETE` under `/api` needs a valid
  anti-forgery token, or it is answered 400 before the endpoint runs.
- The lockout and the sign-in rate limit read the application's
  `TimeProvider`; tests move a `FakeTimeProvider` instead of waiting.
- `Browser` in the API tests is a cookie-keeping client that sends the
  anti-forgery token as the frontend does; `Browser.WithOwnerAsync` creates
  the owner and signs in.
- `dotnet CretFlow.Api.dll reset-password` asks for a new password twice,
  without echo, replaces it and ends every session. It is the recovery for a
  forgotten password, because CretFlow sends no mail.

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
