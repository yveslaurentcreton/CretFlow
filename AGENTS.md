# CretFlow agent instructions

These instructions apply to the whole repository, for contributors and for
coding agents alike.

CretFlow is a self-hosted automation tool: it runs flows between the systems
you work in. See [`README.md`](README.md). Every text a reader sees describes
it in these general terms, for anyone who runs it, and names the calendar
mirror as its first flow; `scripts/check-wording.mjs` refuses the wording that
does not, which its header lists.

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

CI runs build and tests on Linux and Windows for a pull request and for main,
and also on macOS for a manual run and, once the repository is public, for
main; the formatting check on Linux, and the frontend checks above on Linux
([`.github/workflows/ci.yml`](.github/workflows/ci.yml)). Run the same before
you push; see [CI and releases](#ci-and-releases) for the rest.

## Container image

The [`Dockerfile`](Dockerfile) builds the image in three stages: Node.js
builds the frontend, the .NET SDK publishes the API with the frontend in its
web root, and the chiseled ASP.NET Core runtime runs it as the non-root user
1654, without a shell. Base images are pinned by version and digest; keep the
Node.js image equal to `.nvmrc` and the SDK image in the band of
`global.json`. The build stages cross-publish, so both architectures build
without emulation:

```sh
docker buildx build --build-arg VERSION=0.0.0-dev -t cretflow:local --load .
docker buildx build --platform linux/amd64,linux/arm64 --build-arg VERSION=0.0.0-dev -t cretflow:local .
```

`VERSION` is required. It becomes the assembly version, the image label
`org.opencontainers.image.version` and the version that Settings shows
(`GET /api/settings/version`). Outside the image build the version is
`0.0.0-dev` (`Directory.Build.props`); use that for a local image too, since
only a release carries a released version. [`compose.yaml`](compose.yaml) is the example
users start from; [`docs/`](docs/README.md) describes it. The image's health
check runs `dotnet CretFlow.Api.dll healthcheck`, which asks `/healthz` on
the first port of `ASPNETCORE_HTTP_PORTS` and exits 0 or 1. An argument that
is neither a command (`healthcheck`, `migrate`, `reset-password`) nor a
setting the host reads from the command line (`key=value`, `--key value`)
stops the application with exit code 2 and a message, before a host is built
(`CommandLine`, S-056).

`tests/CretFlow.EndToEnd` is a Playwright project, outside `dotnet test` and
the frontend's `npm test`. It starts an image with the compose example on
fresh volumes (project and container `cretflow-e2e`, port 18080) and drives
Chromium through first start (with the setup code read from the container
log, after a wrong code), sign-out, sign-in and a reload on a deep route, the
version and **Back up now** on the Settings page (a backup written into the
image's data volume), and the connection wizard of both providers up to their
sign-in links, with no field error on arriving at "App details".
`flow-page.spec.mjs` opens a flow page of the image's build with the API
answered in the browser (the image holds no flow) and asks Chromium's
accessibility tree for the empty notices region:

```sh
docker buildx build --build-arg VERSION=0.0.0-dev -t cretflow:e2e --load .
cd tests/CretFlow.EndToEnd
npm ci
npx playwright install chromium
npm test
```

`CRETFLOW_IMAGE` and `CRETFLOW_E2E_PORT` choose another image or port.

## CI and releases

Every pull request runs [`ci.yml`](.github/workflows/ci.yml) and
[`hygiene.yml`](.github/workflows/hygiene.yml). On main,
[`release.yml`](.github/workflows/release.yml) calls both for each commit, so
the checks run once per commit, and releases only after they pass.

- The image is built once per run, for `linux/amd64` and `linux/arm64`, into
  an OCI archive kept as the run's artifact `image`. The end-to-end run (amd64),
  the start on an arm64 runner (`/healthz` and the first-start page) and the
  Trivy scan of both platforms all use that archive. The scan fails on a known
  critical vulnerability; an accepted exception goes into
  [`.trivyignore.yaml`](.trivyignore.yaml) with its reason, date and expiry.
- Hygiene runs gitleaks, the tests of `scripts/`, the private-data check, the
  link check and the wording check: `node scripts/check-links.mjs` resolves
  every relative link and anchor in the tracked Markdown files, and
  `node scripts/check-wording.mjs` reads every tracked file.
- Release Please keeps a release pull request open from the Conventional
  Commits on main ([`release-please-config.json`](release-please-config.json)).
  Before 1.0, `feat` raises the minor version and `fix` the patch version.
- The version has one source,
  [`.release-please-manifest.json`](.release-please-manifest.json). For the
  merge of a release pull request, `scripts/image-version.mjs` gives the image
  build that version; every other build gets `0.0.0-dev`. CI checks that both
  platforms of the image carry the version it decided.
- After the merge of a release pull request passes its checks, Release Please
  creates the tag `v<version>` and the GitHub release, and the archive that was
  checked is copied unchanged to `ghcr.io/yveslaurentcreton/cretflow:<version>`.
  The job summary records its digest. Only the version tag is published; no
  `latest` tag. The publish job then pulls the image's manifest without a
  login and fails while the package is private: only the owner can make it
  public, in the package settings on GitHub.
- Running the jobs of a release commit again is safe: the Release Please job
  accepts the release that an earlier attempt created at that commit, and the
  publish job leaves an image alone that has the same digest, and refuses to
  move a tag that has another.
- Release Please also sets the version in `compose.yaml`,
  `docs/installation.md` and `README.md` (`extra-files` in
  `release-please-config.json`): in the first two on the lines marked
  `x-release-please-version`, and in `README.md` on every line between the
  comments `x-release-please-start-version` and `x-release-please-end`, so
  that its commands carry no marker. It replaces the first version on each
  line of that block: only the address of the compose file may look like a
  version there, and `website/scripts/start-commands.test.mjs` fails
  otherwise. For a YAML file it also sets a top-level `version` key and then
  writes the whole file anew, without its comments: `compose.yaml` has no
  such key, keep it so.
- The image build sets the title, description, source, licence and version
  as annotations of the image index too, because the registry reads a
  multi-platform image's description from there; keep them equal to the
  Dockerfile's labels.
- Every action is pinned to a full commit SHA with its version in a comment;
  jobs use the token GitHub provides with the least permissions, and no other
  secret.

## Documentation site

`website/` holds the documentation site with its landing page: Astro with
Starlight, published at <https://yveslaurentcreton.github.io/CretFlow/>.
[`docs/`](docs/README.md) is the only source of the documentation. A new page
goes into `docs/` and into the index `docs/README.md`, never into the site
alone; the files in `docs/` stay readable on GitHub, and the links inside
CretFlow keep pointing at them.

The site uses the Node.js version of the frontend (`src/CretFlow.Web/.nvmrc`).
From `website/`:

```sh
npm ci             # install exactly what package-lock.json lists
npm test           # the tests of its scripts, on Node.js alone
npm run build      # generate the pages from docs/, then build into dist/
npm run check      # check the built pages
npm run dev        # the development server, at http://127.0.0.1:4321/CretFlow/
npm run preview    # serve the build at the same address
```

In a terminal of your own, `dev` and `preview` run until you interrupt them.
Run by a coding agent, Astro starts them as a background process instead and
returns at once with the address and the process id, which it records in
`.astro/`. That server is not the process your command started, so ending your
command leaves it running: stop it with `npm run dev -- stop` or
`npm run preview -- stop` when you are done (`-- status` shows whether one
runs).

- `scripts/docs-pages.mjs` writes one page for each entry of the index into
  `src/content/docs/generated/`, which Git ignores and which it replaces as a
  whole. The first heading becomes the title and leaves the text; a link to
  another page of `docs/` becomes a link within the site, a link to the index
  leads to the landing page, a link to a file outside `docs/` leads to GitHub
  at the tag of the documented version, and a link with a scheme and
  everything in code stay as they are; the page names its source file for
  "Edit page". The address of a page is the name of its file. It runs before
  `dev` and before `build`; while the development server runs,
  `npm run pages` generates again. It fails, with the file and the line, for
  a page that the index does not list, an entry of the index without a file,
  a page without a title, and a link that has no address on the site or on
  GitHub.
- The sidebar is the index: its `##` groups, with the pages their list items
  link to, in that order and under those names (`astro.config.mjs`).
- The pages written by hand are `src/content/docs/index.mdx`, the landing
  page, and `404.mdx`. They are MDX because their links carry the base path
  (`/CretFlow/...`), which the repository's link check would read as a path
  from the repository root; it reads `.md` files only, and the check of the
  built pages covers them.
- `scripts/check-site.mjs` reads the build: it holds the landing page,
  `404.html` and a page for each entry of the index; every link to the site
  resolves, with its anchor, starts with the base path and ends with a slash
  for a page; and no page or style sheet loads anything from another host. It
  also resolves the links to the site in the Markdown files at the repository
  root, except the changelog, and in `docs/README.md`.
- `site.mjs` is the one place for the site's address, the repository's
  address and the documented version, which it reads from
  `.release-please-manifest.json`. No version is typed into the site.
- On the landing page, every statement about what CretFlow does holds for the
  released version and links to the page that documents it; what is planned is
  named as planned, without a date. Its start commands
  (`src/start-commands.mjs`) and those of the README are the ones of
  `docs/installation.md`; `scripts/start-commands.test.mjs` fails when they
  differ. The site shows no screenshot until the demo connector exists.
- The hero of the landing page ends with an emblem,
  `src/components/FlowEmblem.astro`: the mark drawn large, with the three
  parts of a flow. It is an image whose text alternative has its own words;
  `src/components/Hero.astro` places it after Starlight's hero, so that a
  screen reader reaches it after the title and the actions. It stands beside
  the text from 60rem on, and on a narrower screen below the actions, as wide
  as the text and the code below it. The hero's title joins "run yourself."
  with a non-breaking space, so that it breaks after "you". The override
  renders Starlight's own `Hero`, and `src/styles/landing.css` sets the
  classes of its markup (`.hero`, `.stack`, `.copy`, `.tagline`,
  `.actions`): after raising Starlight, look at the hero at a wide and at a
  narrow width before anything else. The components use Starlight's public
  custom properties only, such as `--sl-font-mono`.
- The colours are the design tokens of the frontend, read from
  `src/CretFlow.Web/src/styles/tokens.css` (`src/styles/custom.css`). Manrope
  and Source Sans 3 are served by the site, with their licence texts in
  `public/fonts/`, each with the copyright line of its typeface: the package
  of Source Sans 3 ships the licence without that line, so its file does not
  replace the text here. `public/favicon.svg` is a copy of the frontend's;
  `scripts/mark.test.mjs` fails when the two differ. `src/assets/mark-light.svg`
  and `mark-dark.svg` are the same mark without its tile, for the header and
  the README.
- A page loads nothing from another host: no font, script, style sheet or
  image, no analytics and no cookie. Astro's own usage statistics are off: the
  scripts of `package.json` start Astro through `scripts/astro.mjs`, which
  sets `ASTRO_TELEMETRY_DISABLED`, and the workflows set it as well.
- Packages are limited to `astro`, `@astrojs/starlight`,
  `@astrojs/markdown-remark` and the two `@fontsource-variable` fonts, at
  exact versions. The scripts use Node.js alone. Discuss any other package
  before adding it. `npm audit` reports no known advisory for the tree that
  the lock file pins; keep it so when a version changes. The `overrides` of
  `package.json` give `svgo`, which Astro brings in, `css-what` 8.1.0: the
  versions that `svgo` asks for have known advisories, and no release of
  `svgo` accepts one that has none. Remove the override when one does.
- A build prints three warnings that are expected: the content store was
  cleared (the build always renders anew, since Astro's cache does not notice
  a change of the site's options), the collection `i18n` is empty (the site
  has no translations), and the route `/404` is rendered by Starlight's own
  route from `404.mdx`.
- CI builds and checks the site in its job `site` on every pull request and on
  main, and fails when the build changed a tracked file.
  [`pages.yml`](.github/workflows/pages.yml) deploys it to GitHub Pages: the
  release workflow calls it after the image of a release is published, so the
  site describes the released version, and it can be started by hand. Its
  deployment job runs only for main and only while the repository variable
  `PAGES_ENABLED` is `true`.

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
  `tests/CretFlow.EndToEnd` holds the end-to-end tests against the image.
- `website/`: the documentation site; see [Documentation site](#documentation-site).

Build rules for every project are in `Directory.Build.props`, package versions
in `Directory.Packages.props`, style rules in `.editorconfig`.

## Frontend

- Every user-visible text comes from `src/messages/en.json` through `t()`.
  The lint rule `cretflow/no-literal-ui-text` (in `eslint/`) fails on text
  written straight into JSX: text between tags and strings in attributes a
  user reads, such as `aria-label`, `title`, `alt` and `placeholder`.
  `messages.test.ts` fails on a key that no source of the product names, whole
  or by the literal prefix it is built from (`'flows.state.' + state`), so
  remove a key with the last screen that uses it.
- A text of the wizard that a page in `docs/` quotes, as a label in bold or
  as a sentence between quotation marks, changes on both sides at once:
  `src/screens/connections/guide.test.ts` compares the setup guides and
  `docs/connections.md` with the catalogue, as the connectors' setup guide
  tests compare the troubleshooting tables with the resource files. It holds
  every catalogue text a setup guide quotes at its place, and fails on a bold
  text of a guide that is neither such a label nor listed as a console's, and
  on a text between quotation marks that is neither quoted there nor listed as
  held by the .NET tests; the server's texts the guides quote are held by
  `SetupGuideMessagesTests`.
- The shell asks `GET /api/session` first. Without a session (401) it asks
  `GET /api/setup`: while no owner exists (204) every page shows the
  first-start screen, afterwards (404) the sign-in screen; nothing of the
  shell renders.
- State-changing requests go through `sendJson` in `src/api/http.ts`, which
  sends the anti-forgery token from the `XSRF-TOKEN` cookie in the
  `X-XSRF-TOKEN` header. `GET /api/session` renews that cookie, so check the
  session again after signing in or out.
- A wrapper in `src/api` that answers from the status alone still uses the
  body of the answer (`discardBody`, without waiting for it): a browser keeps
  a request unfinished, and its connection busy, while that body is unread.
  `bodies.test.ts` holds every wrapper and status that does so.
- The router is a small module over the History API (`src/app/router.ts`);
  no router package. Links use the `Link` component.
- Styles use the `--cf-` custom properties of `src/styles/tokens.css`. The
  theme follows the system until the owner chooses one in the owner menu;
  the choice is kept in the browser's local storage.
- The flows screens (`src/screens/flows/`) are the list (`/flows`), the
  template form (`/flows/new`) and the flow page (`/flows/{id}`), picked by
  `flowRouteFor` in the router. `src/api/flows.ts` wraps the flow endpoints
  with the connections' `call`, so every answer is an `ApiAnswer`; a problem
  carries the flow answers' extensions (`flowName`, `connectionId`, `scopes`,
  `flows`, `problems`). Every refusal has its own text in `en.json`
  (`flows.*`); a field problem is shown at its field in the form's own words
  (`errorsOfProblem` maps `settings.<name>` and
  `definition.nodes[i].settings.<name>` to the field). The list reads
  `GET /api/flows` and the flow page only `GET /api/flows/{id}` again every 5
  seconds while a run is under way and every 30 seconds otherwise, only while
  the page is visible (`usePolling`, one read at a time); a poll changes what
  the page shows, never the settings the form saves. The flow page renames the
  flow with its save (the name is sent only when the owner changed it), and
  shows the connections as text, with the way to mirror another calendar,
  when the flow answers `connectionsFixed`. The form's ranges come from the node
  types' declared settings (`GET /api/node-types`, `limitsOf`); no range is
  copied into the frontend; the guard's come from `flowSettings` of the same
  answer, which `listNodeTypes` adds as one more entry. The overview and the
  top bar's state read the same list (`useFlowList`). `/connections/{id}?reauthorize=1&calendarDetail=full`
  opens that connection's re-authorization asking for `Calendars.Read`; the
  sign-in starts only when the owner continues, and no other value is taken
  from the address.
- The flow page's notices stand in an `aria-live` region (`.flow-notices`)
  that is on the page from the start and never hidden while empty (no
  `display: none`), so that its first notice is announced; the end-to-end test
  holds it.
- The flow page's menu beside **Run now** holds **Delete** (`FlowDeletion.tsx`):
  a dialog with "remove" or "keep" for the flow's events and their count
  (`linkCount`), nothing chosen at first and nothing sent until a choice is
  made; afterwards the page goes to `/flows`. A flow in `Deleting` shows the
  events left, and for a stuck removal **Retry** and **Keep the rest** (which
  asks first); its settings are shown in a disabled fieldset.
- The activity screen (`src/screens/activity/`, `/activity`) reads the
  history through `src/api/runs.ts`: the runs a page of 50 at a time ("Older
  runs"), with quiet hours that a page end cut joined again (`appendPage`) and
  each flow's quiet hours between two listed runs shown as one line
  (`foldQuiet`); a run's items on "Show items" (`GET /api/runs/{id}`), at most
  50 rendered at once;
  the search by title; and one appointment's history in a side panel. The
  sentences come from `describeItem(item, timeZone)` in `describe.ts`, from the
  action, the item's `note` (the target check's `editedInGoogle` and `orphan`)
  and the changed fields, in the browser's time zone. `after: null` on
  a title or location is "not kept", `beforeKept: false` "earlier value not
  kept", never empty. The address holds only ids and the outcome word
  (`?flow=`, `?outcome=failed`, `?run=`, `?link=`): titles and locations, and
  the search text, stay out of the address, the console and the browser's
  storage; the history endpoints answer `Cache-Control: no-store`. A failure
  code is shown as words (`failureReason`, `failureNext`), the code itself
  only as a reference. The first page is read again while only it is shown and
  no older page is loading (5 seconds while a run is under way, else 30).
- The attention list (`src/screens/attention/`, on the Overview) reads
  `GET /api/attention?state=open` through `useAttentionItems` (on opening,
  every 30 seconds while visible, and on `announceAttentionChanged()`); the
  sidebar's count on Overview and the top bar's state read it too
  (`attentionSummary` counts each item once and, apart from them, each flow that
  needs attention without an item; the top bar shows the two numbers apart). `describeItem` (`kinds.tsx`) gives each kind its title,
  body and next step; an unknown kind gets a general form, never hidden.
  `flow.targetCalendarMissing` names the calendar and its Google connection
  from `targetCalendar`; it and `flow.definitionNotRunnable` offer "Resume"
  and, since the owner corrects their cause there, "Open flow"
  (`correctedOnTheFlow`). The flow page's pause notice offers "Resume" for
  `definitionNotRunnable` as for `googleQuota`.
  Buttons come from the item's `actions[]` by action kind (`actions.ts`, shared
  with the flow page's pause notice); "Remove them", "Keep them" and "Keep the
  rest" ask first (`HeldRemovalsDialog` reads the held events fresh, starts on
  Cancel, ignores the second click of a double click and needs a ticked box to
  remove; right before it sends it reads the item again and, when the held links
  changed, shows the new ones and sends nothing). The request names the links
  the dialog listed (`heldLinkIds`, S-055); the dialog stays open until the
  answer, with its confirmation marked unavailable (not disabled, so it keeps
  the focus). A `409` `heldRemovalsChanged` is shown as a changed set: it
  reads once more and asks again, and the lists read again when it closes. A
  `409` `runInProgress` is said in the dialog with the text the screens use for
  that refusal, and the dialog keeps its events, its tick and the focus, to be
  confirmed again once the run has ended (`heldRefusalOf`). A dialog closed
  while its request is on its way leaves either refusal to the screen behind
  it. An item resolved on the screen stays in place as resolved; any other 409
  reloads the list and either marks it resolved or says why nothing changed.
  After a refusal, as after a success, the focus goes to the item's row, since
  the action's button is disabled while its request is on its way.
  An open item can always be answered (S-054): for a flow that is disabled or
  paused for another reason (`laterOf`) the item and the dialog say that the
  answer is applied when the flow runs again, and the flow page shows such items
  with the same actions (`FlowOpenItems`).
  `/connections/{id}?secret=1` opens a Microsoft 365 connection's secret dialog
  (nothing is sent until the owner saves; any other value or provider opens nothing).
- The Settings page (`src/screens/Settings.tsx`) has the sections **Backups**
  and **About**. A row of a section is a `set-row`: its name (`lbl`) beside
  what it shows or does (`ctl`), and below 760 px above it. "Back up now"
  calls `backUpNow` (`src/api/settings.ts`). Its result stands in a
  `role="status"` region that is on the page from the start and is never
  hidden while empty (no `display: none`), so that it is announced; a failure
  is a `role="alert"`. The unit tests apply no style sheet, so the end-to-end
  test asks for the empty region. While a backup is written the
  button is `aria-disabled` and ignores a click, so the focus stays on it. A
  500 means that CretFlow could not write the backup and logged why; any other
  answer without a backup, or none, that the backup is not confirmed. The body
  of an answer without a backup is read without waiting for it: a browser
  keeps a request unfinished while the body of its answer is unread. The link
  to "Backup and restore" is the wizard's `GuideLink`, so it leads to the
  page of the running version (`src/app/docs.ts`). The section has no `dl`:
  the end-to-end test reads the version as the page's only definition, and
  then chooses "Back up now" once against the image.
- Below 760 px the sidebar is a bar of icons above the page.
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
file in a temporary directory per test (`CretFlowApplication`). Such an
application stops only when its test disposes it: it does not listen to the
process's stop signals, so a kill of a test run ends the whole run instead of
failing the requests that happen to be in flight.

`DatabaseBackup` writes every backup with SQLite's online backup, as
`cretflow-{pre-migration|daily|manual}-<UTC time>.db` in `backups/`; a backup
that fails leaves no unfinished file behind.

- A backup from before a migration is never removed.
- `DailyBackupService` makes the check of the daily backup (`BackUpDaily`) at
  the start and then every hour, while this instance holds the instance lease.
  The check writes nothing while no owner account exists, and says so once per
  start in the log; otherwise it writes a backup when the newest daily one is
  a day old, and keeps the seven newest.
- "Back up now" on the Settings page is `POST /api/settings/backups`
  (`BackUpNow`). It answers `fileName` and `createdAt` and keeps the seven
  newest backups made on demand; when the backup cannot be written it answers
  500 and logs the reason. The `/api/settings` group has the body limit of
  the flows group. It does not need the instance lease: a second container on
  the same data can make a backup on demand, and the seven kept count those of
  both containers, never a daily backup or one from before a migration. Only
  the holder of the lease writes daily backups (`DailyBackupTests`).
- The backup just written is never the one removed, also when a clock that was
  set back gives it an earlier name than the others. A file in `backups/` that
  CretFlow did not name is neither counted nor removed.
- [`docs/backup-and-restore.md`](docs/backup-and-restore.md) and the Settings
  page state the file names, the directory, the schedule and both numbers;
  `BackupDocumentationTests` compares them with the product.
- A test that moves a fake clock by hours or days runs without the periodic
  services (`WithoutPeriodicServices`), or keeps only those it tests: moving
  the clock fires every timer for the time passed, the scheduler's every 5
  seconds among them, and with all of them one day takes many seconds.
- A file name holds the moment of its backup to the millisecond, the real
  clock counts finer. A test of a rule that compares a moment with one read
  back from a file name, or from any text, also runs with a clock that has
  ticks below a millisecond: a fake clock set to a whole second hides the
  difference.

Every connection to the database is opened through `DatabaseConnection`:
`UseCretFlowDatabase` for EF Core's contexts, `DatabaseConnection.Open` for a
raw connection such as the online backup. Both turn on `secure_delete`, so
SQLite overwrites what it deletes; `DatabaseConnectionTests` fails when code
in `src/` names `SqliteConnection`, `SqliteFactory` or `UseSqlite` anywhere
else.

The test directories live under the system's temporary directory. On a
machine whose disk stalls on `fsync`, tests on the real SQLite file can run
into their bounded waits or SQLite's busy timeout ("database is locked"); set
`CRETFLOW_TEST_DIR` to another parent directory, such as the memory-backed
`/dev/shm` on Linux:

```sh
CRETFLOW_TEST_DIR=/dev/shm dotnet test
```

A test that searches the bytes on disk (the database, its `-wal` file and
the rest of the data directory) reads them with `DataFiles.Read`, which holds
a read transaction while it lists and reads, so no checkpoint deletes or
empties a listed file in between. Between two searches nothing holds the
files: `TestDirectory.Dispose` in any parallel test clears every connection
pool, and the close of the last connection checkpoints the log. A test that
needs a reader's hold searches while the reader still holds its snapshot, and
a test that proves its own checkpoint keeps a connection of its own open that
has read the database, so that no close checkpoints in its place
(`ActivityRetentionTests`).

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
- While no owner exists, every start creates a new setup code in memory
  (`SetupCode`) and writes it to standard output in a log line of its own,
  category `CretFlow.SetupCode`, which the OpenTelemetry log pipeline
  excludes. `POST /api/setup` requires it; nothing else logs it. Tests read it
  from the captured log (`CretFlowApplication.AnnouncedSetupCode`), the
  end-to-end test from the container log.
- One owner, one step at a time: sign-in, password change and sign-out run
  through `OwnerAccountGate`, so failures that arrive together are all
  counted. Every sign-in checks the password against the owner's hash,
  whatever user name it gives, and counts a failure against the owner.
  Sign-out renews the security stamp, which ends every session.
- Sign-in, password change and setup share the sign-in rate limit of 5
  requests a minute per address; a wrong current password counts towards the
  lockout like a failed sign-in.
- The lockout and the sign-in rate limit read the application's
  `TimeProvider`; tests move a `FakeTimeProvider` instead of waiting. Tests
  that must prove equal or serialized work count it (`PasswordHasherProbe`);
  no test measures time.
- `Browser` in the API tests is a cookie-keeping client that sends the
  anti-forgery token as the frontend does; `Browser.WithOwnerAsync` creates
  the owner and signs in.
- `dotnet CretFlow.Api.dll reset-password` asks for a new password twice,
  without echo, replaces it and ends every session. It is the recovery for a
  forgotten password, because CretFlow sends no mail.

## Connections

`src/CretFlow.Api/Connections` holds the connection aggregate (`Connection`
with its `ConnectionCalendar`s), the `PendingAuthorization` aggregate of the
OAuth client, their repositories and mappings, the token vault and the
endpoints under `/api/connections`.

- Endpoints under `/api/connections` are mapped on the group that
  `MapConnectionsGroup()` makes, never on a `MapGroup` of their own: requests
  on connections need the instance lease (REQ-044). The group's endpoint
  filter `InstanceLeaseGate` runs after the session and anti-forgery checks,
  tries once to take or renew the lease when this instance does not hold it,
  and otherwise answers 503 with `reason` `instanceNotActive`. The OAuth
  redirect checks the lease itself, after the session. The route table test
  in `InstanceNotActiveTests` fails for an endpoint without the gate.
- The token vault is `ICredentialProtector`: refresh tokens, client secrets
  and PKCE verifiers are stored only as `ProtectedCredential`, encrypted with
  ASP.NET Core Data Protection under one purpose per kind
  (`CretFlow.Connections.RefreshToken`, `.ClientSecret`, `.PkceVerifier`).
  A value that does not decrypt is a `CredentialUnprotection.Undecryptable`
  result, never an exception.
- The connection's rules are methods on the entity: state transitions,
  same-account re-authorization, scope sufficiency, the secret rules per
  provider and shape. A refused change returns an outcome and changes nothing.
- `Connection.Version` is a concurrency token that the database context
  advances on every change of a connection or its calendars, so a save of a
  connection read before another writer's save throws
  `ConcurrentUpdateException`. Each writer answers that itself: a refresh is
  temporarily unavailable, a completion records `connectionChanged`, a rename,
  a removal, choosing the target calendar, storing a created calendar and the
  stored-credentials check try once more on fresh data, replacing the
  secret answers 409, and the secret expiry check waits for its next hour. Request records that carry a secret,
  code or token override `ToString`; `SecretToStringTests` finds them.
- At every start, before the application takes requests,
  `CheckStoredCredentials` sets a connected connection whose values do not
  decrypt to `ReauthorizationRequired` with reason `keysMissing`, and connects
  one set aside for that reason again once they decrypt. It never deletes or
  overwrites a stored value.
- Connection responses carry `usedBy`, the flows that use the connection
  (`IConnectionUsage`, answered by the Flows part's `FlowConnectionUsage` from
  the connections named in each flow's definition); one in use is not removed.
  Creating a flow, saving a definition, deleting a flow and removing a
  connection check how the connections are used and write under
  `ConnectionUseGate`, one at a time. `IConnectionStates` answers the states
  of connections by id for the parts that wait for one (the scheduler's
  resume of flows paused for a re-authorization), so this part still does not
  know flows.
- Responses carry `secretSet` and the expiry date, never a secret, a token or
  a protected value; `ConnectionSecretsTests` searches every response and log
  entry for them. They also carry `warning` (`secretExpiresSoon` from 30 days
  before a Microsoft 365 Web secret's expiry date, `secretExpired` after it,
  by UTC date) and `secretExpiry: unknown` for such a secret without a date.
- A connection's conditions are attention items (`src/CretFlow.Api/Attention`,
  `GET /api/attention?state=open|resolved`): `ConnectionAttention` raises or
  resolves `connection.reauthorizationRequired` and
  `connection.secretExpiresSoon` in the unit of work of the change it
  records, so an item changes in the same save as the connection's state.
  One open item per kind and subject, backed by the partial unique index
  `IX_AttentionItems_Open`. `AttentionItem.Version` is a concurrency token
  (S-055) that the database context advances when an item is resolved, opened
  again or says something else; a change of when it was last seen alone keeps
  it, so that update costs no other writer its save and loses itself to a
  change. A writer whose save loses throws `ConcurrentUpdateException` and
  decides again on what is stored: the answers of the owner, the finish of a
  run, the clean-up, the secret expiry check and the token request's last-seen
  note make their whole change once more; a run's item reads the retry set and
  the attention item again within its save (`ApplyStep.SaveAsync`,
  `FlowFailureAttention.Forget`), since its write to the target is not
  repeated. A new writer of attention items handles a lost save the same way,
  and reads the item before whatever it counts or lists for it. Details hold only reasons, provider codes and
  OAuth error values, a scope, the Testing hint and a date: never a provider's
  free text, a token, a secret or anything of an account's credentials.
  `SecretExpiryCheck` (hourly) and `ResolvedAttentionCleanup` (daily, items
  resolved more than 30 days ago) run only while the instance lease is held.
- Replacing the secret of a connection set aside with `clientRejected` sends
  one refresh at once (`RefreshAccessToken.RefreshAfterSecretReplacedAsync`):
  the only way out of `ReauthorizationRequired` besides a re-authorization,
  allowed by the entity only directly after `ReplaceSecret` and only for that
  reason.
- Providers plug in through `IAuthorizationProfile` in `CretFlow.Connectors`
  (pure logic, one per provider key); without a profile for a provider,
  creating a connection for it is refused. Tests register
  `SyntheticAuthorizationProfile` with `WithSyntheticProfiles()` in place of
  the connectors' own, and seed authorized connections with `ConnectionSeed`.
  No test calls a real provider.
- The OAuth client is shared by both providers. `StartAuthorization`
  (`POST /api/connections/{id}/authorization`) stores a pending authorization
  with the SHA-256 of a random `state` and of the browser binding cookie
  `CretFlow.Authorization`, and the PKCE verifier protected; app details given
  for a re-authorization take effect only on success, and so do new required
  scopes: an optional `calendarDetail` (`basic`, `full`; without it the
  connection's current one) goes to `IAuthorizationProfile.GetRequiredScopes`,
  for which Microsoft 365 requires `Calendars.Read` in place of
  `Calendars.ReadBasic` at `full`, and a change of the required scopes makes
  a `ConnectionReconfiguration` applied only when the sign-in succeeds;
  `basic` while a flow at detail level `full` reads the connection is `409`
  `fullDetailInUse` with those `flows`; a flow saved at `full` after such a
  start is caught by the completion, which redeems nothing and fails with
  `fullDetailInUse` naming the flows (a completion with a
  `ConnectionReconfiguration` checks and saves under `ConnectionUseGate`). Their secret is an
  intention (`ReconfiguredSecret`: new, none or keep); keep means the secret
  and expiry date stored when the authorization completes, never a copy. `CompleteAuthorization`
  is the completion for the redirect endpoint (`/oauth/callback` and
  `/cretflow/oauth/callback`, anonymous, which look nothing up without the
  owner's session) and for a pasted address. It marks the authorization used
  in a save of its own before the code is redeemed (`UsedAt` is a concurrency
  token), redeems once, checks scopes, account and the one-account-per-client
  rule, and records the outcome that `GET .../authorization/{authorizationId}`
  reads.
- Paste-back (`POST /api/connections/{id}/authorization/complete`, body
  `{ "address": "..." }`, at most 4,096 characters after trimming) is the
  second door to the same `CompleteAuthorization`; it needs the session, the
  anti-forgery token and the binding cookie. `CompletePastedAuthorization`
  reads the address with `PastedAddress`, which never throws: not an
  absolute `http`/`https` URL, or a control character, is `notAnAddress`.
  It then finds the authorization this browser started for this connection
  (`FindStartedByBrowserAsync`, by the binding cookie; none is `409`) and
  compares the address with the redirect URI stored with it, before any
  `state` is looked up: scheme, host, path and no user info, and the port
  unless the redirect goes to `localhost` (`otherAddress`). No single `code`
  or `error` (a repeated `code`, `state`, `error` or `error_description`
  included) is `noResult`. Those three answer `400` with `reason` and a
  `detail` that says what was expected. A missing, unknown, foreign, expired
  or used `state` answers `409` (`noLongerValid` or `alreadyUsed`); a
  completion or a recorded failure answers `200` with the body of
  `GET .../authorization/{authorizationId}`. Nothing of the address is
  logged or repeated in an answer.
- `IAccessTokenSource` is `ConnectionAccessTokenSource`: access tokens in
  memory only (`AccessTokenCache`, which keeps the token of the newest
  connection version), refreshed by `RefreshAccessToken` when
  less than 5 minutes remain, one refresh per connection at a time. A
  rotated refresh token is stored in the save that records the refresh. Only
  an OAuth error response (a JSON body with `error`) can fail for good, as
  `TokenRefreshOutcome.PermanentFailure`: the connection moves to
  `ReauthorizationRequired` (`RefreshFailures` maps the error to the reason)
  under its version check, with its attention item in the same save, and its
  access token in memory is dropped before the save and revoked for older
  versions after it (`AccessTokenCache.Revoke`). Any other failure, a 408 or
  a proxy's 403 or 404 included, is transient and leaves the state as it is.
  A connection that needs re-authorization sends no token request at all.
- `IAuthorizationProfile.ExplainError` takes the `ProviderErrorStage`
  (`Redirect`, `Redemption`, `Refresh`) at which the provider refused, since
  one error value, such as `invalid_grant`, means another thing at each
  stage; a pending authorization stores the stage of its failure. The
  explanation, the action and the section of the setup guide are worked out
  from the stored codes and the stage each time an outcome or an attention
  item is read. None of them is stored, so a reworded text or a renamed
  section also reaches what was recorded earlier;
  `Microsoft365AuthorizationTests` searches the data files for an anchor. So
  are the actions for an account a connection cannot use and for a sign-in
  without a refresh token, which are its profile's `AccountRejectedAction` and
  `RefreshTokenMissingAction` (`GoogleAuthorizationTests` searches for the
  first); `OwnRefusalTextsTests` keeps each provider's terms out of what
  CretFlow's own refusals say to the other's owner.
- `ProviderHttpClients` registers every outbound HTTP client, one named
  client per host, and only for the hosts in
  [`docs/outbound-hosts.md`](docs/outbound-hosts.md); `ProviderHttpClientTests`
  fails for any other. No provider client follows a redirect: a 3xx comes back
  as it is and ends as unavailable, and the same test fails for a client that
  would follow one. It also holds the authorization hosts: an
  authorization starts only towards a sign-in page over HTTPS on one of
  them. Token requests go through `ITokenEndpointClient`, with the standard
  resilience handler: a refresh is retried, a code redemption is sent once. The host's request lines are kept at `Warning` for every
  logging provider, whatever the configuration says (`RequestLineLogRules`,
  a post-configuration of the logging rules), because they quote the
  redirect's `code` and `state`.
- API tests answer token requests with `FakeTokenEndpoint`
  (`WithTokenEndpoint`); without it every outbound request of a test fails,
  unless it stays on the machine. For a provider's own profile, its
  `IdTokens` builds the `id_token` at run time (`SyntheticIdToken`, with
  `alg` `none` and a synthetic signature part); no token is written in a
  source file.
- `src/CretFlow.Connectors.Microsoft365` holds
  `Microsoft365AuthorizationProfile`, registered by
  `AddMicrosoft365Connector()`. Tenant and client ids are GUIDs; both
  endpoints are built from the tenant GUID on `login.microsoftonline.com`.
  The account key is `{tid}/{oid}` from the `id_token` (`aud` must be the
  client id, `tid` the tenant), also on a refresh that carries one. Granted
  scopes are reported in the requested form; `offline_access` is proven by a
  refresh token and `openid` by an `id_token`. Reading an answer never
  throws. `Microsoft365ErrorCatalogue` (texts in its `.resx`) explains the
  `AADSTS` codes and points to `Microsoft365GuideSections`, which the setup
  guide must provide; it never decides whether a failure is transient.
  `GET /api/connections/setup/microsoft365` answers the redirect URI, the
  platform and whether each shape is allowed, and the permissions, from the
  same profile. The wizard preselects Mobile and desktop where its completion
  is `automatic` (CretFlow at `http://localhost`, on any port), otherwise the
  first allowed shape; a chosen or stored shape is kept.
- `src/CretFlow.Connectors.Google` holds `GoogleAuthorizationProfile`,
  registered by `AddGoogleConnector()`. Endpoints are on `accounts.google.com`
  and `oauth2.googleapis.com`; every authorization asks `access_type=offline`
  and `prompt=consent`. The account key is the `id_token`'s `sub`, never the
  e-mail address (`aud` must be the client id, `iss` Google's). A public
  redirect must be HTTPS on a name under a delegated top-level domain:
  `GoogleTopLevelDomains` reads an IANA snapshot embedded in the assembly
  (`TopLevelDomains/tlds-alpha-by-domain.txt`, its version on the first
  line); replace the file to update it. `GoogleErrorCatalogue` explains
  Google's error values and points to `GoogleGuideSections`.
  `GET /api/connections/setup/google` answers the redirects and permissions.
- The Calendar API is reached through `IGoogleCalendarListClient`, the typed
  client `CretFlow.www.googleapis.com` in `ProviderHttpClients`: reads are
  retried, the calendar insert is sent once. `GoogleCalendarCalls` takes the
  access token from `IAccessTokenSource` and sends it only in the
  `Authorization` header. `GET`/`POST /api/connections/{id}/calendars` and
  `PUT .../target-calendar` answer 404 for a missing or non-Google
  connection, 409 with `state` (and `reason`) when it is not connected, 503
  when no token or no answer comes, and 502 when Google refuses. Once the
  insert is sent, it and the store run on the application's stopping token,
  not the request's. An insert sent without a usable answer answers 503 with
  `calendarMayExist: true`; a store that fails answers 500 with
  `calendarCreated` and `calendarId`, and the id is logged. Under
  created access CretFlow lists the calendars it stored, since Google offers
  no such list. The list client writes one Warning line of its own for
  every failure (`GoogleCalendarListClient`), with the operation, status,
  reason and answer, never the calendar id, the query or a token; a get's
  `404` is an answer and writes none. Its calendars carry Google's
  `timeZone`. API tests answer the Calendar API with `FakeGoogleCalendar`
  (`WithGoogleCalendar`).
- CretFlow's own events on a Google calendar go through
  `IGoogleCalendarEventsClient` (`CretFlow.Connectors.Google/Events`), on the
  same named client. Every write carries `sendUpdates=none`, every update
  `If-Match`, and `GoogleEventBody` has no member for attendees. Every answer
  is one of the closed set `GoogleEventAnswer` (or a `GoogleEventPage`);
  reading one never throws and carries none of Google's text. Its requests
  carry `GoogleCalendarEventsClient.Repeatable`: they are retried after a 5xx
  or a timeout whatever their method, since each write is idempotent by
  design, and never after a 4xx, so throttling and `403 quotaExceeded` reach
  the caller. The named client writes no request lines (`RemoveAllLoggers`),
  because a primary calendar's id is the owner's address and is in the path;
  the events client writes one Warning line of its own for every answer that
  is not a success, with the operation, CretFlow's event id, Google's status
  and reason and the answer, never the calendar id, the query, a token or
  event content (`GoogleCalendarLoggingTests`). A cancelled event in a list
  may carry only its id and status (`GoogleEvent.ETag` is then null). Event
  ids come from `MirrorEventId.For` (frozen: its test holds
  fixed ids that must never change), tags from `MirrorTags`, and every write
  waits on `GoogleWritePacer` first (5 a second per connection and calendar).
  `FakeGoogleCalendar` holds events with Google's behaviour and answers `400`
  and records a violation for a write without `sendUpdates=none`, with
  attendees, or an update without `If-Match` (`Violations`).
- The default calendar of a Microsoft 365 mailbox is read through
  `IGraphCalendarClient` (`src/CretFlow.Connectors.Microsoft365/Graph`), the
  typed client `CretFlow.graph.microsoft.com` in `ProviderHttpClients`:
  `calendarView/delta` rounds, one event, and a series' `instances`. Every
  request carries `Prefer: IdType="ImmutableId"` and
  `Prefer: outlook.timezone="UTC"` and no `$select`; a next or delta link is
  followed only over HTTPS on `graph.microsoft.com`, and no redirect is
  followed. A link reaches the caller as a `GraphLink`, whose `Value` is the
  address exactly as Graph sent it: store that string, give it back through
  `GraphLink.TryCreate`, and never print the link (its `ToString` does not).
  Answers are closed sets
  (`GraphDeltaAnswer`, `GraphEventAnswer`, `GraphInstancesAnswer`), and
  reading one never throws. The resilience handler repeats a 5xx or a timeout,
  never a 429 or a 503 with `Retry-After`: those come back as `Throttled`, and
  the caller waits. `GraphMailboxGate`, registered by
  `AddMicrosoft365Connector()`, lets one request per connection be in flight.
  The factory's request logs are removed from this client; instead it writes
  one Warning for every answer that is not a success (REQ-055): the operation,
  the answer, the path without its query, the status and Graph's `request-id`,
  and for throttling the wait. Never the query, a link, a token or event
  content; ids in the path are allowed (REQ-060). API tests answer it with `FakeGraphCalendar` (`WithGraphCalendar`): a
  mailbox of single events and series, the three `SeriesShape`s, a series
  master listed after or (`SeriesMasterFirst`) before its occurrences, scripted
  faults (a `408` among them), single events listed without their details
  (`ListsSinglesWithoutDetails`), delta links with escapes that must come back
  unchanged (`DeltaTokenDecoration`), the `Prefer` and `$select` checks, and a 400 for any delta query
  option but the window, `$deltatoken` and `$skiptoken`, as Graph answers.

## Flows

`src/CretFlow.Connectors/Flows` holds the node contracts (`INodeType`, and
`ITriggerNode`, `IProcessorNode`, `IActionNode` that extend it), the
provider-neutral `CalendarEvent`, `MirrorEvent`, `LinkEntry` and
`INodeRunContext`. `src/CretFlow.Api/Flows` holds the `Flow` aggregate with
its earlier versions (`FlowVersion`), the `FlowDefaults` row, the node
catalogue and the endpoints.

- A node type is one class per key, registered as a scoped `INodeType` in
  its connector's (or the Flows part's) service registration. Its settings are
  declared once in a `NodeSettingsDeclaration`, which gives the JSON Schema,
  the defaults and the validation. The run behaviour is added to the same
  class by implementing `ITriggerNode`, `IProcessorNode` or `IActionNode`;
  the registration stays as it is, and the run executor finds the behaviour
  through `NodeTypeCatalogue.Find(key)`.
- `calendar.shape` (`src/CretFlow.Api/Flows/Shape`) decides everything a
  mirror shows: `MirrorShaping` filters an event and maps it, `HtmlToText`
  turns an HTML body into text by hand, `MirrorText` keeps texts on one line,
  well-formed and within 8,000 characters, and `MirrorContentHash` hashes the
  mapped fields. It is pure: no I/O, clock, culture or machine time zone, and
  no exception or `ToString` carries an event's content. The tests in
  `tests/CretFlow.Api.Tests/Shape` build synthetic events in code
  (`ShapeFixtures`). `ShapeContentHashTests` pins one hash: a change of the
  canonical form writes every mirror once more, so change the pin only with
  such a note in the change.
- `microsoft365.calendar.changes` (`src/CretFlow.Connectors.Microsoft365/Flows`)
  is the trigger over `IGraphCalendarClient`. `Microsoft365CalendarRead` does
  one read: a snapshot (a new round for the window from today in UTC) when the
  run asks a re-baseline, without a cursor, with a cursor it cannot read
  (`deltaRejected`) or one whose window the settings no longer give
  (`Microsoft365Cursor.Fits`); otherwise it follows the stored delta link, and
  a `SyncStateRejected` there continues in the same read with a snapshot
  (`deltaRejected`). A refused new round, `Unavailable` (408 included) on a
  page or a series, and a token that is temporarily unavailable fail the run
  with the cursor unchanged. The cursor (`Microsoft365Cursor`, JSON) holds
  `GraphLink.Value` and the round's window; never build a link through `Uri`.
  A series master, an item with a `seriesMasterId` or a removal notice for the
  series id of active links touches a series, which is read once through
  `ListInstancesAsync`; its occurrences replace what the delta carried, and in
  an ordinary read every active link the answer lacks is confirmed. A removal
  notice for a linked id is confirmed with `GetEventAsync`: only `404` or a
  cancelled event is a removal, any failure a `SourceUnreadable` with a
  `graph.{status}[.{code}]` or `graph.unavailable` code; a notice for anything
  else is dropped. A cancelled event is always a removal, and so is an event
  read by id that is now a series master (a single event made recurring keeps
  its id; a linked master id in the delta is confirmed). A single event listed
  without its details is read in full the same way, but a `404` there is
  `SourceUnreadable` (`graph.404`), since Graph has just listed it; the retry
  reads it again by id. Throttling waits through `WaitForThrottleAsync`, at
  least 1 s per throttled answer (a wait beyond the budget stops the run with
  `ThrottleBudgetSpent` at once); a `401` asks
  `IAccessTokenSource.GetFreshAccessTokenAsync` once. The client logs its own
  failures; the node logs nothing. `ApplyStep` stores the upsert's series id on
  the link (the action cannot know it). Tests in
  `tests/CretFlow.Api.Tests/Microsoft365` run the real node in `RunWorld`
  (`TriggerWorld`: `FakeGraphCalendar`, `FakeTokenEndpoint`, a connected
  connection, the pass-through processor and the recording action).
- `google.calendar.mirror` (`src/CretFlow.Connectors.Google/Flows`) is the
  action over `IGoogleCalendarEventsClient`. `GoogleMirrorApply` applies one
  item as the architecture's apply table says: no link inserts generation 0,
  and a `409` reads the event (this flow's own by `cf.flow` and `cf.src` and
  not cancelled is updated with its etag; otherwise the next generation is
  inserted); an active link updates with the stored etag, a `412` reads and
  updates once more (only an event still tagged as this flow's own; a second
  `412` fails with `google.412`), `404`, `410`, a cancelled event or one that
  is not its own inserts the next generation (`Recreated`); a removal deletes,
  `410` counts as done, and `404` only once the calendar was read and is
  there. An apply tries at most 20 generations (`google.generationsExhausted`),
  from `ApplyRequest.FirstGeneration` for an item without an active link. The
  target check's `ListTargetAsync` reads `ListTaggedAsync` by `cf.flow` to its
  last page (at most 400 pages; a `404` stops with `TargetCalendarMissing`) and
  maps each event to a `TargetEvent` without content: `Mirror` only for
  `cf.flow` of this flow with a well-formed `cf.src` (its hash in hex) and an
  id of a mirror's form (52 base32hex characters), `Marker` for `cf.marker`,
  `Unknown` otherwise (a bare cancelled event, or a copy the owner made in
  Google whose tags were copied and whose id is Google's).
  `CheckAsync` recreates through the insert of the next generation (a link the
  list lacks is read first: there and unchanged is `Unchanged`, there and
  changed is written over), writes over with the listed etag (the link's id,
  `cf.flow` and `cf.src` prove it), and deletes an orphan only when it is an
  uncancelled `Mirror` with a mirror's id form.
  `MirrorEventMapping` builds the body: the id from `MirrorEventId.For`, the
  tags, the reminders from the action's own `reminders` setting (the shape
  gives none; a change reaches a mirror at its next change), and the
  description with `&`, `<` and `>` escaped and its line breaks kept, since
  Google renders HTML there; the link keeps the shape's hash over the plain
  text. Every write waits on `GoogleWritePacer`; a rate limit waits
  `Retry-After` or 1 s doubling to 64 s with jitter, at least 1 s, through
  `WaitForThrottleAsync`; a `401` asks for one fresh token. `QuotaExceeded`,
  a target token that needs re-authorization, and a `404` on an insert stop
  the run (`GoogleQuota`, `TargetReauthorization`, `TargetCalendarMissing`); a
  `404` on the read after a `409` or on a delete asks
  `IGoogleCalendarListClient` for the calendar, so that a deleted calendar
  pauses the flow and never drops its links one by one, with the access that `IGoogleCalendarAccessSource` (the host's
  `GoogleCalendarAccessSource`) reads from the connection. That read is sent
  as every other request: a rate limit waits against the run's budget and
  reads again, a `401` gets the item's one fresh token, a refusal fails the
  item with `google.{status}[.{reason}]` and anything else with
  `google.unavailable`. Anything else
  fails the item with a code (`google.{status}[.{reason}]`,
  `google.unavailable`, `token.unavailable`). It sets neither the series id
  (`ApplyStep` does) nor the change key. Tests in
  `tests/CretFlow.Api.Tests/GoogleMirror` run the whole chain in `RunWorld`
  (`MirrorWorld`: both fakes, both connections, the three real nodes); its
  runs move the fake clock to the pacer's next slot exactly, and otherwise a
  step at a time while no request comes. `GoogleMirrorScriptedTests` script
  the client for the waits, the token's answers and the codes.
- `FlowDefinitionValidator` checks a definition as a whole and returns one
  problem per issue; a valid one whose Microsoft 365 connection lacks the
  calendar scope the shape's detail level needs is
  `ReauthorizationRequired`. Saving answers `400` with `problems` (field,
  code, message, node id), `409` with `reason` `versionChanged`,
  `reauthorizationRequired` (with `connectionId` and `scopes`), `sourceInUse`
  (a trigger moved onto a source that another flow reads, with `flowId` and
  `flowName`), `connectionsFixed` (with `changed`), `runInProgress`,
  `flowChanged` or `illegalTransition`.
- `PUT /api/flows/{id}/definition` takes an optional `name`, which renames the
  flow by the rule of creation (`Flow.Rename`; `400` at `name`). The name is
  not part of the definition: a rename alone keeps the version and adds no
  earlier version, but is checked against `expectedVersion` like any save; a
  run keeps the name it ran under. The answer is `{ version, name }`.
- A flow with mirrors keeps its source connection, target connection and
  target calendar (`calendarId` of the action): `FlowMirrors` counts a link
  (active or retired), a retry item, a run without an outcome and the stop
  marker, whatever the flow's state. A save that changes one of them claims
  the flow in `RunProgress` first (`409 runInProgress` while a run holds it),
  then checks, so no run writes a mirror between the check and the save;
  with mirrors it answers `409 connectionsFixed` with `changed`
  (`sourceConnection`, `targetConnection`, `targetCalendar`).
- `Flow`'s states change only through its methods; a transition the state
  diagram does not allow throws `FlowTransitionException`, which the flows
  group answers with `409`. `Flow.Version` is a concurrency token that the
  database context advances on every save of a changed flow, as for
  connections. A definition that differs only in node positions keeps its
  version.
- Endpoints under `/api/flows` ("Run now" included, see Runs) are mapped on
  the group that `MapFlowsGroup()` makes, which has `InstanceLeaseGate`;
  `FlowsInstanceNotActiveTests` fails for an endpoint without it.
  `GET /api/node-types` reads nothing stored and is outside the gate; beside
  the node types it answers `flowSettings`, the declaration of the flow's own
  settings (the guard's range and defaults).
- `CalendarMirrorTemplate` (`calendarMirror`) builds a new flow: its settings
  are one object of every setting with a default of the three nodes, by the
  name its node declares, and the flow's `guard`; the action's calendar is
  copied from the target connection. `GET /api/flow-templates` answers it
  with the current defaults; `POST /api/flows` (`CreateFlow`) creates a
  disabled flow at version 1 from the defaults and the optional `settings`
  overrides (`400` with `settings.<field>` problems; `409` `sourceInUse`,
  `connectionNeedsReauthorization` or `reauthorizationRequired`; `400`
  `noTargetCalendar`), under `ConnectionUseGate`.
- `GET /api/flows` (`ListFlows`) answers every flow with the fields of the
  overview's cards: counts of active links in the trigger's window around now,
  `late` (`FlowStop.IsLate`: an active flow without a successful run for three
  intervals, counted from the later of `LastSuccessAt` and `EnabledAt`, which
  `Flow.Enable` sets; a resume does not reset it),
  `lastChangeAt` from the last applied run item, and `RunProgress`.
  `GET /api/flows/{id}` (`GetFlow`) answers the same fields for one flow from
  the same read model (`ListFlows.FindAsync`), with its definition, version
  and `connectionsFixed`.
  `POST /api/flows/{id}/enable` checks the stored definition with the
  validator first; `.../disable` answers `204` too.
- `GET` and `PUT /api/settings/flow-defaults` read and replace every default
  and the title retention (0 to 365 days), checked by the node types' own
  declarations; no existing flow changes. They and the templates sit on
  gated groups of their own (`FlowManagementRoutes`), which
  `FlowsInstanceNotActiveTests` covers with the flows group.
- `DELETE /api/flows/{id}` with `{ "mirrors": "keep" | "remove" }`
  (`DeleteFlow`, mapped by `MapFlowDeletion()`): `keep` disables an active or
  paused flow and deletes it with its links, retry items and attention items
  in one save (`204`); `remove` moves it to `Deleting`, due now (`202` with
  `remaining`), and `DeletionRun` removes the mirrors and then deletes it.
  `POST .../deletion/retry` makes a stuck removal due again and resolves its
  item (`202`); `POST .../deletion/keep` deletes a flow in `Deleting` with the
  rest kept (`204`); both answer `409 notDeleting` for any other flow. Each
  claims the flow in `RunProgress` (`FlowRunClaim`) under the instance lease
  before it reads it, so no run starts between the check and the change and
  a run in progress, or the removal of the mirrors (`TryStartRemoval`), makes
  it answer `409 runInProgress` at once; a hold that is neither (the
  stop-marker check, an answer to held removals) is waited for, up to
  `FlowRunClaim.MaximumWait` (10 s, as an answer waits), and refused as during
  a run when it lasts longer (S-056); delete and keep run under
  `ConnectionUseGate`. The list answers `linkCount` (every link, active
  or retired) and `deletionStuck`. Runs keep the deleted flow's name until
  their retention.
- Stopped flows (S-039): `StopMarkerService` checks every flow once a minute
  under the lease (`CheckStoppedFlows`, which tests call directly). An active
  flow late for an hour more (`FlowStop.LateItemAfter`) gets one `flow.late`
  item (no action, no details), resolved once it is no longer late; a flow
  that became due less than one interval ago waits for its run first
  (`FlowStop.AwaitsItsRun`). The check holds each flow in `RunProgress`
  (`TryHold`, which shows no progress) while it looks at it, so no run, delete
  or removal meets a marker write; a delete and an answer to held removals
  wait for the hold. `StopMarker` keeps the stop marker on the Google target calendar
  (REQ-078): one all-day, transparent event for today in the calendar's time
  zone (`GoogleCalendar.TimeZone`, UTC when unknown), without reminders or
  attendees, tagged `MirrorTags.ForMarker`, id
  `MirrorEventId.For(flow, "cf-marker", generation)`, title and description
  from `MarkerTexts.resx` with the link `{public URL}/flows/{id}`. It shows
  while the flow is stopped (`FlowStop.Stopped`: paused since `PausedAt`, or
  late) for longer than `markerDelayMinutes` with `markerEnabled`, for held
  removals, the usage limit, the source's re-authorization or failing runs;
  never for the target's own causes. The id is saved on the flow
  (`MarkerIntended`) before the insert, the day (`MarkerShown`) after it; a
  hand-deleted marker is written under the next generation; a check sends
  nothing while the target connection is not connected; a calendar that is
  gone clears the id. `StopMarkerKillTests` kill the process at
  `RunHook.MarkerIntended` and `AfterMarkerWrite`. "Keep" removes the marker
  before deleting the flow (`409 markerNotRemoved` when Google does not; when
  the target connection cannot be used the flow is deleted and the answer is
  `200 { "markerLeft": true }` instead of `204`, which the dialogs show), and
  `DeletionRun` before the flow goes (stuck with
  `deletion.markerNotRemoved` or `deletion.markerTargetUnusable`; a rate limit
  on that delete waits within the removal's throttle budget, as a mirror's
  does, through `GoogleRateLimitWait`, and a spent budget makes the removal
  due again after an interval, S-056). Tests use `MarkerWorld` over
  `MirrorWorld`.
- `GET /api/flows/{id}/versions?before=&limit=` answers the earlier versions
  newest first, 50 a page (at most 100), with `nextBefore`. No count limits
  the earlier versions; S-028's retention removes them by age.
- The flows group reads at most 256 KB of a request body
  (`FlowRoutes.MaximumRequestBodySize`); a larger one is answered `413`. An
  endpoint that reads its body itself (the delete, the answers to held
  removals) answers that `413` itself for a body sent without its length,
  which fails while it is read.
  The limit is `IRequestSizeLimitMetadata`, which Kestrel applies and
  `UseRequestBodyLimit()` enforces on any server, the in-memory test server
  included.

## Runs

`src/CretFlow.Api/Runs` holds the scheduler, the run executor, the link store
(`Link`, `ILinkRepository`), the retry set (`RetryItem`,
`IRetryItemRepository`) and the run records (`Run`, `RunNode`, `RunItem`,
`RunItemField`, `IRunRepository`).

- `FlowScheduler` checks every 5 seconds (`ScheduleDueFlows`), while this
  instance holds the instance lease, for active flows whose `NextDueAt` has
  passed or is not set yet, and hands them to `RunSlots`: at most one run per
  flow and 4 at once; a due flow without a free slot waits for the next check.
  Each run executes in a scope of its own with the application's stopping
  token. The scheduler is registered after the lease's service, so the host
  stops it first, and its `StopAsync` waits for the runs under way, up to the
  host's shutdown timeout, .NET's default of 30 seconds (logged, not thrown,
  when it ends). `compose.yaml` therefore sets `stop_grace_period: 40s` and
  `docs/installation.md` asks plain `docker run` for `--stop-timeout 40`;
  `ContainerStopTests` keeps both above the host's timeout. A failed check,
  whatever its exception, is logged by its type and made again at the next
  tick; the scheduler never ends on it. Flows due longest go first (a flow
  without `NextDueAt` before all others). A check skips a flow whose run ended
  after the check read the due times (`RunSlots.Mark()`), and a flow whose run
  threw past the executor is held back from the schedule for one default
  interval with jitter ("Run now" is not held back). Each check first runs
  `ResumeFlowsForConnections`: a flow paused for `sourceReauthorization` or
  `targetReauthorization` whose connection on that side (the trigger's or the
  action's) is `Connected` again (read through `IConnectionStates`) is
  resumed and made due now, so the same check starts it; when the other side
  still needs the owner, that run pauses for it without a provider request,
  so the pause names the connection that waits. One whose connection still
  needs the owner costs no token request.
- A flow in `Deleting` with the choice `remove` and a due time is started by
  the scheduler as a `DeletionRun` (`RunSlots.TryStartDeletion`), which takes
  one of the four slots like a run, since it writes to Google and the host
  waits for it when it stops. It removes the flow's links, active and retired,
  one at a time in the order of their events, through the action's removal
  (`IActionNode.ApplyAsync` without an event), paced and with the run's
  throttle budget; `Removed` deletes the link at once, so a kill leaves the
  flow due with the links that remain. The Google action deletes only a link
  whose id is `MirrorEventId.For` its flow, source key and generation
  (`google.notOwnMirror` otherwise). A stop or a failure leaves the flow
  `Deleting` without a due time (stuck) and raises or updates one attention
  item `flow.deletionIncomplete` (subject `flow`, `count` the mirrors that
  remain, actions `retryDeletion` and `keepRemaining`); a spent throttle
  budget makes it due again after an interval. With no link left the flow is deleted under
  `ConnectionUseGate`. No run record is written for it.
- A run whose flow is deleted during the run ends as interrupted: a save that
  fails on a foreign key or a lost row while the flow is gone, or a finish
  that no longer finds the flow, interrupts it instead of throwing.
- `DueTimes` gives the next due time (the trigger's `intervalMinutes`, 2
  minutes without one, with up to 25 percent jitter either way) and the next
  re-baseline (24 hours, up to 2 hours either way), both from the end of the
  run; the interval comes from the flow's definition as stored at the end, not
  the one the run executed.
- "Run now" is `POST /api/flows/{id}/run` (`RunFlowNow`, mapped by
  `MapRunNow()` on the flows group): `202` with `startedAt`, `404`, or `409`
  with `reason` `flowNotActive`, `runInProgress` or `noFreeSlot`; without the
  lease the group's gate answers `503`.

- `ExecuteRun.ExecuteAsync(flowId, reason, cancellationToken)` runs one flow
  through the steps listed in `RunSteps.InOrder`: `LoadFlowStep`, `ConnectionsStep`, `ReadStep`,
  `RetryStep`, `ShapeStep`, `ReconcileStep`, `GuardStep`, `ApplyStep`,
  `TargetCheckStep`, `FinishStep`. A new step is a class
  implementing `IRunStep` and one line in that list. Once a step ends the run
  (a stop, a failed read), only `FinishStep` still runs. It is not called
  from HTTP; the caller creates a scope and passes the application's stopping
  token.
- It runs only while this instance holds the instance lease and only one run
  per flow at a time (`RunProgress`, which also holds each active run's
  counts). Before every write, to the target or to the database, the lease
  must still be held; once the token is cancelled no new item starts, but a
  write already sent is awaited and saved.
- Transactions follow the architecture's delivery semantics: per applied item
  the link, the run item and the removal from the retry set in one
  `SaveChangesAsync`; a failed item in the retry set with its run item; the
  cursor, the run summary and the next due time at the end, only when every
  item is in one of those two states. An upsert whose content hash equals its
  active link's makes no action call and records nothing. An item that needs
  no write (that upsert, a removal without an active link, an item filtered
  out without one) still deletes its key's retry item.
- An exception the trigger throws while reading its batch fails the run with
  the code `read.{exception type}` and leaves the cursor; nothing escapes
  `ExecuteAsync` from a node.
- An exception a processor or the action throws for one item fails that item,
  not the run: a failed run item and a retry item with the code
  `{step}.{exception type}` (`shape.ArgumentOutOfRangeException`,
  `apply.HttpRequestException`), and the run goes on. The exception's message
  is stored and logged nowhere, since it may hold content. An
  `OperationCanceledException` for the run's own token ends the run as
  interrupted instead.
- `RetryStep` reads the flow's due retry items again (not abandoned, next
  attempt passed, at most 50 a run, the longest due first) through
  `ITriggerNode.ReadOneAsync` and appends the answers to the batch, so they
  pass shape, guard and apply like the batch's own; a key the batch holds is
  not read (the batch is newer). A read that throws is that item's failed
  attempt with the code `retry.{exception type}`. A scheduled run whose batch
  was empty and that retried items is recorded with the reason `retry`. The
  backoff is 1 minute, doubling, at most 1 hour; the eighth failure
  (`RetryItem.MaximumAttempts`) abandons the item, and `FlowFailureAttention`
  raises the flow's `flow.itemFailed` attention item in the same save. The
  item stores only the number of abandoned items (`AttentionDetails.Count`),
  so its details stay within their 2,000 characters; `FlowAttentionSubjects`
  builds the list's `failedItems` (each one's code and its event's start)
  from the retry set when the list is read. An abandoned item that is later
  applied or settled is no longer counted, and the last one resolves the
  item. `POST /api/flows/{id}/retry-items/retry` resets every abandoned item
  to attempt 0, due now, resolves the item and makes an active flow due now
  (`204`, `404`; a flow being deleted `409` `flowDeleting`). A run that
  abandons another item at that moment and this answer both write the flow's
  item (S-055): whichever saves second loses on the item's version and is made
  again, so the newly abandoned item is tried again with the others or listed
  in a new open item, never left abandoned behind a resolved one
  (`AttentionAnswerRaceTests`).
- The source-side reconcile and the mass-deletion guard (REQ-027, REQ-028):
  for a snapshot, `ReconcileStep` splits the active links the snapshot lacks
  by the batch's window (ended before it: retire; inside: candidate; at or
  after its end: left alone) and writes nothing. `GuardStep` counts confirmed
  removals and filtered-out upserts with an active link plus the candidates;
  the threshold is the larger of the flow's `guard.minimum` and
  `guard.percent` of the active links overlapping the window, rounded up
  (`GuardStep.Threshold`). Above it the run is held (`RunEnd.Held`), unless
  `Flow.GuardWaivedForNextRun` is set and the removals other than those whose
  links are still marked held are within the threshold (the waiver approves
  what the owner saw, nothing more; a waived run held again clears it):
  nothing is applied, and `FinishStep` records the outcome `held` with note `removalsHeld`, keeps the cursor and, through
  `HeldRemovalsRecord`, pauses the flow (`removalsHeld`), sets
  `Link.HeldForRemovalAt` on exactly the counted links and raises one
  `flow.removalsHeld` item (subject `flow`, details `count` and `threshold`)
  in the same save. Otherwise `ReconcileConfirmation` saves the retirements
  (run item `retired`) and reads each candidate with `ReadOneAsync`; what it
  answers joins the batch after its other items (a removal, an upsert that is
  shaped and applied, an unreadable item), and an exception is that item's
  failure, coded `reconcile.{exception type}`. A run that moves the cursor
  releases every hold, resolves the item and clears a waiver it used.
  `POST /api/flows/{id}/held-removals/remove` (waives the guard for the held
  removals until a run moved the cursor) and `.../keep` (retires the held
  links) resolve the item: `204`, `404`, or `409` `nothingHeld` when the
  flow is neither paused for held removals nor has an open item for them, or
  is being deleted. Both take `{ "linkIds": [...] }`, the held links that were
  shown (S-055): the answer covers exactly those, so unless they are the
  links marked held now (as a set; an unknown id or another flow's link is
  never among them) the answer is `409` `heldRemovalsChanged` and nothing
  changes. The marks are compared, not the item's version: a run that applies
  or retires a held link changes the set without touching the item. An answer
  does not cross a run: it claims the flow in `RunProgress` (`TryHold`, under
  the instance lease) for its read, its comparison and its save, so no run
  starts meanwhile, and while a run of the flow is under way it is refused with
  `409` `runInProgress` and changes nothing, since a run writes the links it
  applies in saves of its own. A hold that is not a run (the stop-marker check,
  another answer, a deletion that starts) makes it wait (`RunProgress.Holder`,
  at most `ResolveHeldRemovals.MaximumWait`), and the claim is released however
  the answer ends. The answer is still saved under the flow's version
  (`IFlowRepository.MarkChanged`), so marks that a run's end writes without this
  instance's claim, as around a handover of the lease, make it lose and compare
  again. A request
  without the ids, or with more than 20,000, is `400` at `linkIds`; the two
  endpoints read up to 1 MB (`HeldRemovalsEndpoints.MaximumRequestBodySize`),
  since a whole window can be held. A flow paused for them is resumed and due now, an active
  one due now; a disabled flow, or one paused for another reason, stays as it
  is and applies the decision at its next run. The attention list adds
  `heldRemovals` to an open item: the held links grouped by series id (single
  events last, under `seriesId: null`), each with its start and the title its
  run items last recorded within the title retention; the item stores no
  title.
- The target check (REQ-036, REQ-037, S-048): after a snapshot's apply,
  `TargetCheckStep` asks the action for every event of the flow on the target
  in the batch's window plus a day on either side
  (`IActionNode.ListTargetAsync`, every page before any change; a list that is
  not complete, or an action that answers `NotSupported`, changes nothing). It
  plans from the whole list against the links (`ListForCheckAsync`): the stop
  marker is skipped; cancelled is decided before any etag; an active link whose
  mirror is cancelled, or missing from the list, is recreated; one whose etag
  differs is written over with the shaped event of the run's own snapshot; a
  cancelled event without a link is left alone; an uncancelled event tagged as
  this flow's mirror that no link (active or retired) follows is an orphan.
  Orphans of a source key that a recreation handles wait, and the orphans plus
  the run's removals must be within `GuardStep.Threshold`, or none is removed:
  the run's note is then `orphansKept` (never folded into a quiet hour) and
  the flow has one `flow.orphansKept` item (details `reason`, `count` the
  orphans, `threshold`; no action), saved before the first correction; every
  complete list that finds no more than the threshold resolves it.
  Each correction goes through `IActionNode.CheckAsync` and is saved with its
  run item, whose `Note` (`RunItemNotes`: `editedInGoogle`, `deletedInGoogle`,
  `orphan`) the activity screen turns into words; a failure is a failed run
  item without a retry item; an `Unchanged` answer changes no link. The check
  calls the `AfterTargetWrite` and `AfterLinkSaved` hooks as the apply does. A
  spent throttle budget ends the check, not the run; another stop pauses the
  flow as in the apply. A held, failed or stopped run, and an ordinary (delta)
  run, make no check.
- A removal keeps the generation of the removed mirror (`RemovedMirror`, one
  row per flow and source key with `RemovedAt`, written in the removal's save,
  deleted when a new link of the key is made, with its flow, or by the daily
  retention 180 days after the removal), and `ApplyStep` passes
  `ApplyRequest.FirstGeneration` past it, or a retired link's own generation,
  so that a source event that comes back starts at a new id instead of walking
  over the cancelled ones.
- `ConnectionsStep` asks `IAccessTokenSource` for the trigger's connection
  and then the action's (a node without one asks nothing) before anything is
  read: `ReauthorizationRequired` or `NotConnected` stops the run for that
  side (`sourceReauthorization`, `targetReauthorization`) without a provider
  request, and the connection's `connection.reauthorizationRequired` is the
  only item; `TemporarilyUnavailable` fails the run with the note
  `token.unavailable`, the cursor unchanged and the flow active and due at
  its interval. During the run the nodes' stops do the same.
- A stop pauses the flow for its reason (`Flow.Pause`, only from `Active`),
  except `ThrottleBudgetSpent`; the cursor stays. A run that fails with
  `definitionNotRunnable` pauses the flow too (`definitionNotRunnable`), since
  it would fail at every interval for ever. A pause for `GoogleQuota`
  raises `flow.googleUsageLimit` (provider code `quotaExceeded`), one for
  `TargetCalendarMissing` raises `flow.targetCalendarMissing` and one for a
  definition that cannot run `flow.definitionNotRunnable`, each with the
  action `resumeFlow`, in the same save. The resume resolves the item; a
  pause that comes back with no run that moved the cursor since reopens that
  item (`AttentionItems.RaiseAgainAsync`, `AttentionItem.Reopen`), so one
  condition keeps one item with its first and last seen times. A run that
  loads its definition resolves an open `flow.definitionNotRunnable`, and a
  run that moves the cursor an open `flow.targetCalendarMissing`. The attention list adds `targetCalendar` to
  an open `flow.targetCalendarMissing`: the action's `calendarName` and its
  connection's id and label, from the definition as it is now.
  `POST /api/flows/{id}/resume` resumes a flow paused for `googleQuota`,
  `targetCalendarMissing` or `definitionNotRunnable`, resolves its pause's item and makes the
  flow due now (`204`). A flow in another state but `deleting` that still has
  one of those three items open (an open item of a flow can always be
  answered) gets `204` as well: the item is resolved, a disabled flow stays
  disabled, a flow paused for another reason stays paused, and an active
  one is due now. Any other flow answers `409` `notPaused` with its
  `state` and `pauseReason`, an unknown one `404`. A source or target that
  keeps answering `401` with a token the vault holds as valid, or `403`,
  fails run after run and does not pause: nothing the owner can do resolves
  it from CretFlow, and the flow shows as late. The rule behind both
  (S-054): an open attention item of a flow can always be answered, or it is
  closed; `DELETE` with `remove` resolves the flow's open items when the
  removal starts. Both endpoints are on the
  flows group (`RetrySetEndpoints`). The flow is read again,
  fresh, at the end, so a disable during the run is kept and not paused.
- Nothing of an event's content is stored outside run items: links hold ids,
  hashes, times, states and the mark; run items hold the title and, as changed
  fields, title and location only when the shape records them and the title
  retention is not 0. Logs carry ids, counts, codes and durations.
- Tests in `tests/CretFlow.Api.Tests/Runs` use `RunWorld`: the application
  with the synthetic nodes (`ScriptedTrigger` reading `SyntheticSource`,
  `PassThroughProcessor`, `RecordingAction` writing `SyntheticTarget`), a
  `FakeTimeProvider` and the run hooks (`IRunHooks`, a no-op in production).
  `ProcessKill.At(world, hook, occurrence)` copies the data directory with the
  online backup at that hook and aborts the run; `world.RestartOn(copy)`
  starts a fresh application on the copy with the same fakes, and
  `world.Restart(downtime)` stops and starts it on the same directory.
  `new RunWorld(configure, keepPeriodic)` adds what a test's real nodes need
  to every application of the world (`configure`) and keeps periodic services
  beside the lease's (`keepPeriodic`). The scheduler's timer is off unless a
  test keeps it (`new RunWorld(keepPeriodic: typeof(FlowScheduler))`): tests check for due flows themselves with
  `world.TicksAsync(count)`, one check per 5 seconds of the fake clock, and
  wait for the runs with `world.RunsEndedAsync()`. `SyntheticSource.ReadOne`
  answers the retry set's single reads (every key reads as gone without it),
  and `SingleReads` lists the keys read. The scheduler's timer runs
  on the application's `TimeProvider`: in an application on the real clock
  that keeps its periodic services, an active flow gets a run within 5
  seconds, so such a test removes it (`WithoutHostedService<FlowScheduler>()`
  or `WithoutPeriodicServices`).
- The activity history is read by `ReadActivityHistory` and served by
  `ActivityHistoryEndpoints`, outside the instance lease since it only reads:
  `GET /api/runs?flowId=&outcome=&before=&limit=` (newest first, at most 100
  entries; a run, or `kind: "quiet"` for the succeeded runs of one flow and
  UTC hour that changed, skipped and failed nothing; `next` is the `before` of
  the next page), `GET /api/runs/{id}`, `GET /api/runs/search?q=` (titles,
  within the retention) and `GET /api/links/{linkId}/history` (state `active`,
  `retired` or `removed` in `linkState`). A run without an outcome is `interrupted`, or
  `running` while its flow's run is in progress. No sentence is returned: the
  frontend builds it from the action and the changed fields. A title, and the
  title and location values of changed fields, are returned only within the
  title retention (`FlowDefaults.TitleRetentionDays`), even before the daily
  job has cleared them.
- `ActivityRetentionService` (daily, under the lease) runs
  `ApplyActivityRetention`: it clears titles and title and location values of
  items older than the title retention, deletes runs older than 180 days with
  their nodes, items and fields (the foreign keys cascade), and deletes an
  earlier flow version 180 days after the version that replaced it was saved,
  and the kept generation of a mirror removed more than 180 days ago
  (`RemovedMirrorRetention`). It ends with a truncating checkpoint of the write-ahead log, as a best
  effort: a reader that holds an older snapshot only defers it to the next
  day. A changed field's `BeforeKept` (`beforeKept` in the API) is false when
  the value before the change was not kept (cleared, past the retention, never
  stored, or its items deleted); `ApplyStep` then records the field without
  claiming a change, and later changes are recorded from it.
  Tests age stored runs (`ShapedFlow.AgeRunAsync`) instead of moving the fake
  clock by months, which would fire the lease's renewal for every 30 seconds
  of it. `ShapedFlow` runs the synthetic trigger and action around the real
  `calendar.shape`.

## Resources

A `.resx` file carries only the `resmimetype` and `version` headers and its
data entries: no XSD schema, no reader or writer headers, no comments from a
designer.

## Logs and telemetry

Logs are JSON on standard output, written through `[LoggerMessage]` methods.
They carry ids, counts, codes and durations, never a token, secret or calendar
content; `LoggingTests` checks this. The one exception is the setup code of the
first start (see Access), which goes to standard output only; `TelemetryTests`
checks that the exported logs leave it out. OpenTelemetry exports traces, metrics and
logs over OTLP only when `OTEL_EXPORTER_OTLP_ENDPOINT` is set. The HTTP client
spans of the Google Calendar API have every id in their path replaced by `-`
in `url.full` (`GoogleSpanRedaction`), since a primary calendar's id is the
owner's address; `GoogleSpanRedactionTests` proves it through a real socket
handler and the collector stub. `/healthz`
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
