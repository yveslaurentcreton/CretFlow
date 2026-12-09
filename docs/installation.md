# Installation

CretFlow runs as one Linux container. This page starts it with Docker Compose
on the machine where you use it, and creates the owner account.

## Requirements

- Docker Engine with the Compose plugin (`docker compose`). These steps were
  run with Docker 29.9 and Docker Compose 5.6.
- A Linux machine on `amd64` (x86-64) or `arm64`. On Windows and macOS, run
  CretFlow in Docker Desktop or another runtime for Linux containers.
- A local disk for the data; see [Keep the data on a local disk](#keep-the-data-on-a-local-disk).

## The image

The image is `ghcr.io/yveslaurentcreton/cretflow`, tagged with the version,
for example `ghcr.io/yveslaurentcreton/cretflow:0.1.0`. One tag serves both
`amd64` and `arm64`.

The image is not published yet. It will be available with the first
pre-release. Until then, build it from a clone of the repository, in the
repository's root directory:

```sh
docker buildx build --build-arg VERSION=0.1.0 -t cretflow:local --load .
```

and use `image: cretflow:local` in `compose.yaml` instead of the published
image.

## Start CretFlow

1. Create a directory for CretFlow and copy
   [`compose.yaml`](../compose.yaml) from the repository into it.
2. If your browser reaches CretFlow at another address than
   `http://localhost:8080`, set `CRETFLOW_PUBLIC_URL` in `compose.yaml` to that
   address. [Choosing the public URL](public-url.md) explains the choice.
3. In that directory, start CretFlow:

   ```sh
   docker compose up -d --wait
   ```

   The command returns once CretFlow answers its health check. The first
   start creates the database in the volume `cretflow_cretflow-data` and the
   key ring in the volume `cretflow_cretflow-keys`.
4. Open `http://localhost:8080`. CretFlow shows the first-start screen
   **Create the owner account**. Enter your name, a user name and a password
   of at least 12 characters, and choose **Create account and continue**.

CretFlow has one account, the owner. Until it exists, every page shows the
first-start screen; afterwards that screen is gone and the sign-in screen
takes its place. CretFlow sends no mail, so keep the password in a password
manager. A forgotten password is reset with a command; see
[Resetting the password](reset-password.md).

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
answers with status 503 and names the failed checks.

CretFlow writes its logs as JSON lines to standard output:

```sh
docker compose logs cretflow
```

## Stop and start

```sh
docker compose stop
docker compose start
```

`docker compose down` removes the container but keeps the volumes.
`docker compose down --volumes` also deletes the volumes, and with them the
database, the backups and the key ring.

## One instance per data directory

Run only one CretFlow container on a data volume. A second container on the
same volumes starts, but it does not become ready: its `/readyz` answers 503
with the failed check `instance lease`, and it runs nothing. It takes over
only when the first one has been gone for two minutes.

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
