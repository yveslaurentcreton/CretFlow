# Installation

CretFlow runs as one Linux container. This page starts it with Docker Compose
on the machine where you use it, and creates the owner account with the
setup code from the container log.

## Requirements

- Docker Engine with the Compose plugin (`docker compose`). These steps were
  run with Docker 29.9 and Docker Compose 5.6.
- Only to build the image yourself: Git and the Buildx plugin
  (`docker buildx`); see [Build the image yourself](#build-the-image-yourself).
- A Linux machine on `amd64` (x86-64) or `arm64`. On Windows and macOS, run
  CretFlow in Docker Desktop or another runtime for Linux containers.
- A local disk for the data; see [Keep the data on a local disk](#keep-the-data-on-a-local-disk).

## The image

The image is `ghcr.io/yveslaurentcreton/cretflow`, tagged with the version,
for example `ghcr.io/yveslaurentcreton/cretflow:0.1.0`. One tag serves both
`amd64` and `arm64`, and pulling it needs no login. Each release publishes
its version; the
[releases](https://github.com/yveslaurentcreton/CretFlow/releases) list them
with what changed. No tag such as `latest` is published: `compose.yaml` names
the version, and you move to a newer one when you choose to
([Upgrade](upgrade.md)).

### Build the image yourself

To run code that is not released yet, build the image from the repository.
These commands put the code in the directory `CretFlow` in your home
directory and build the image `cretflow:local` from it:

```sh
cd ~
git clone https://github.com/yveslaurentcreton/CretFlow.git
cd ~/CretFlow
docker buildx build --build-arg VERSION=0.0.0-dev -t cretflow:local --load .
```

The first build downloads the .NET SDK and Node.js build images and takes a
few minutes; the image it produces is about 200 MB. **Settings** in CretFlow
shows the version `0.0.0-dev`.

Then follow [Start CretFlow](#start-cretflow). Its step 2 replaces this line
of `compose.yaml`

```yaml
    image: ghcr.io/yveslaurentcreton/cretflow:0.1.0 # x-release-please-version
```

with

```yaml
    image: cretflow:local
```

### Update a self-built image

`docker compose pull` from [Upgrade](upgrade.md) does not work for a
self-built image: it fails with "pull access denied", because `cretflow:local`
exists only on your machine. Instead, fetch the newer code, build the image
again and start CretFlow with it:

```sh
cd ~/CretFlow
git pull
docker buildx build --build-arg VERSION=0.0.0-dev -t cretflow:local --load .
cd ~/cretflow-run
docker compose up -d --wait
```

`docker compose up` sees the new image and replaces the container; the data
stays in its volumes. When the new code upgrades the database schema,
CretFlow first writes a backup, as for a published version
([Upgrade](upgrade.md)).

Once a version is published, move to it as [Upgrade](upgrade.md) describes:
set its tag in the `image:` line and run `docker compose pull` and
`docker compose up -d --wait`. Choose a version that is not older than the
code you built: an older version does not start on a database that newer
code has upgraded
([Go back to an earlier version](upgrade.md#go-back-to-an-earlier-version)).

## Start CretFlow

1. Create a directory for CretFlow, put [`compose.yaml`](../compose.yaml)
   of the version you install into it, and go there. The `compose.yaml` of a
   release names that release's image; these commands download the one of
   the release this page belongs to:

   ```sh
   mkdir ~/cretflow-run
   cd ~/cretflow-run
   curl -fsSLO https://raw.githubusercontent.com/yveslaurentcreton/CretFlow/v0.1.0/compose.yaml # x-release-please-version
   ```

   With the clone from [Build the image yourself](#build-the-image-yourself),
   copy it from there instead:

   ```sh
   mkdir ~/cretflow-run
   cp ~/CretFlow/compose.yaml ~/cretflow-run/
   cd ~/cretflow-run
   ```

2. Open `compose.yaml` in a text editor. When you built the image yourself,
   change its `image:` line to `image: cretflow:local`. If your browser
   reaches CretFlow at another address than `http://localhost:8080`, set
   `CRETFLOW_PUBLIC_URL` to that address;
   [Choosing the public URL](public-url.md) explains the choice.
3. In that directory, start CretFlow:

   ```sh
   docker compose up -d --wait
   ```

   The command pulls the image the first time and returns once CretFlow
   answers its health check. The first start creates the database in the
   volume `cretflow_cretflow-data` and the key ring in the volume
   `cretflow_cretflow-keys`.
4. Read the setup code from the container log:

   ```sh
   docker logs cretflow
   ```

   Among the JSON lines is one whose message starts with `Setup code:`,
   followed by four groups of four characters, for example
   `K7QF-2MXP-9RTD-4HWN`. (`docker compose logs cretflow` shows the same
   log.) To see only the code:

   ```sh
   docker logs cretflow | grep -o 'Setup code: [A-Z0-9-]*-[A-Z0-9]*'
   ```
5. Open `http://localhost:8080`. CretFlow shows the first-start screen
   **Create the owner account**. Enter the setup code, your name, a user name
   and a password of at least 12 characters, and choose
   **Create account and continue**. Case, spaces and the dashes in the code do
   not matter.

CretFlow has one account, the owner. Until it exists, every page shows the
first-start screen; afterwards that screen is gone and the sign-in screen
takes its place. CretFlow sends no mail, so keep the password in a password
manager. A forgotten password is reset with a command; see
[Resetting the password](reset-password.md).

### The setup code

The setup code makes sure that only someone who can read the container's log
creates the owner account, also when CretFlow is reachable from other
machines before the owner exists.

- CretFlow creates a new random code at every start, as long as no owner
  exists, and writes it only to its log on standard output. It never sends
  the code with exported telemetry, and no setting or file sets it.
- The code is kept in memory only. After a restart only the new code in the
  log is valid; an older one is refused.
- A wrong code shows "This setup code is not valid." at the code field and
  creates nothing. Setup attempts share the sign-in limit of 5 attempts a
  minute per address.
- Once the owner exists, CretFlow writes no code and the first-start screen
  is gone for good.

## After the first start

A mirror needs two connections and a flow. In this order:

1. When you open CretFlow from another machine, set its public URL first
   ([Choosing the public URL](public-url.md)): the redirect URIs you register
   at Microsoft and Google follow from it.
2. Add the Microsoft 365 connection, the calendar CretFlow reads
   ([Setting up Microsoft 365](microsoft365-setup.md)).
3. Add the Google connection, the calendar CretFlow writes to, and choose its
   target calendar ([Setting up Google](google-setup.md)).
4. Create a flow from the template on the **Flows** page. It is created
   disabled; switch it on with **Enabled** on its page
   ([Flows](flows.md)).
5. When your connections and flows are set up, choose **Back up now** under
   **Backups** on the **Settings** page, and copy the backup off the machine
   ([Backup and restore](backup-and-restore.md#back-up-now)).

## What the compose example sets

[`compose.yaml`](../compose.yaml) runs the container hardened:

- The port is published on `127.0.0.1` only, so only this machine reaches
  CretFlow. To reach it from other machines, put a reverse proxy with HTTPS in
  front of it; see [Choosing the public URL](public-url.md).
- The root file system is read-only. CretFlow writes only to the two volumes,
  `/data` and `/keys`, and to a `tmpfs` at `/tmp`.
- All Linux capabilities are dropped, and the process cannot gain new
  privileges.
- The image runs as the non-root user `app` (user id 1654) and contains no
  shell and no package manager.
- The health check runs `dotnet CretFlow.Api.dll healthcheck` inside the
  container, which asks CretFlow's own `/healthz`.

## Check that it runs

```sh
docker compose ps
curl http://localhost:8080/healthz
curl http://localhost:8080/readyz
```

`docker compose ps` shows the container as `healthy`. `/healthz` answers
`Healthy` while the process runs. `/readyz` answers
`{"status":"Healthy","failedChecks":[]}` when the database is reachable, its
schema is up to date and this container holds the instance lease; otherwise it
answers with status 503 and names the failed checks. **Settings** in CretFlow
shows the version, the same as the image's tag.

CretFlow writes its logs as JSON lines to standard output:

```sh
docker compose logs cretflow
```

## Stop and start

```sh
docker compose stop
docker compose start
```

A stop lets a flow's run that is under way finish the write it has already
sent to the calendar and record it; the run then ends early, and the next run
continues from where it stopped. CretFlow waits up to 30 seconds for that, and
`compose.yaml` gives the container 40 seconds (`stop_grace_period`) before
Docker kills it. Docker's own default is 10 seconds, so when you start the
container with plain `docker run` instead of Compose, add
`--stop-timeout 40`. A container that is killed anyway loses no change: the
next run reads the same changes again and sends each write whose result was
not recorded once more, to the same mirror.

`docker compose down` removes the container but keeps the volumes.
`docker compose down --volumes` also deletes the volumes, and with them the
database, the backups and the key ring.

## One instance per data directory

Run only one CretFlow container on a data volume. A second container on the
same volumes starts, but it does not become ready: its `/readyz` answers 503
with the failed check `instance lease`, and it runs no flow. It takes over
only when the first one has been gone for two minutes, and then runs the flows
on from where the first one left them.

You can sign in on such a second container, but it does not work on
connections. Every request on connections answers 503 with "This CretFlow
instance is not active." (`reason` `instanceNotActive`), and nothing about a
connection is read, changed or sent to a provider. A sign-in at Microsoft or
Google that comes back to that container ends on the connections page as no
longer valid, and nothing is stored; start it again on the container that is
active. Stop the second container. When the first one stops cleanly, the
second takes over at its next request on connections; after a crash, within
two minutes.

## Keep the data on a local disk

Keep the volume for `/data` on a local disk of the machine that runs
CretFlow, not on a network file system such as NFS or an SMB share. CretFlow
keeps its data in SQLite in write-ahead-log mode, and the SQLite documentation
says:

- "All processes using a database must be on the same host computer; WAL does
  not work over a network filesystem."
  ([Write-Ahead Logging](https://www.sqlite.org/wal.html))
- "SQLite relies on exclusive locks for write operations, and those have been
  known to operate incorrectly for some network filesystems." and "This has
  led to database corruption."
  ([SQLite Over a Network](https://www.sqlite.org/useovernet.html))
- "Your best defense is to not use SQLite for files on a network filesystem."
  ([File Locking And Concurrency In SQLite Version 3](https://www.sqlite.org/lockingv3.html))

Named Docker volumes, as in the compose example, are on the local disk. To
keep a copy elsewhere, copy the backups, as
[Backup and restore](backup-and-restore.md) describes.
