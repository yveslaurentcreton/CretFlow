# Backup and restore

All of CretFlow's state is in its two volumes: the database in `/data` and the
key ring in `/keys`. A backup needs both.

## Backups CretFlow takes itself

CretFlow writes backups of its database into `/data/backups`:

- before it upgrades the database schema
  (`cretflow-pre-migration-<time>.db`); it never removes these;
- once a day while it runs (`cretflow-daily-<time>.db`); it keeps the seven
  newest daily backups and removes older ones;
- when you choose **Back up now** (`cretflow-manual-<time>.db`); it keeps the
  seven newest of these and removes older ones.

`<time>` is the moment of the backup in UTC, for example
`20261209T144302301Z`. Each backup is a complete SQLite database in one file,
taken with SQLite's online backup while CretFlow keeps running. Never copy
`cretflow.db` itself while CretFlow runs: with its `-wal` file beside it, a
copy of the file alone can be incomplete.

These backups are on the same disk as the database. Copy them elsewhere as
well.

### The first daily backup

CretFlow writes no daily backup while the owner account does not exist. It
checks every hour, so on a new installation the first daily backup is written
within an hour after you create the owner account, and every daily backup
holds that account. Until then, **Back up now** gives you a backup at once.

Version 0.1.0 wrote its first daily backup right after the first start, before
the owner account existed. Restoring that backup brings back the first-start
screen.

### Back up now

On the **Settings** page, under **Backups**, choose **Back up now**. CretFlow
writes a backup at once, and the page names its file and the time. Do this
when your connections and flows are set up, and before an upgrade; then
[copy the backup off the machine](#copy-a-backup-off-the-machine).

CretFlow keeps the seven newest backups made this way. It removes an older one
only after it has written a new one, and it leaves the daily backups and the
backups from before a schema upgrade as they are. Like every backup, it holds
what the database held at that moment, the subjects and locations in the
activity history among it, for as long as the backup is kept
([What CretFlow keeps](mirror.md#what-cretflow-keeps)).

## Copy a backup off the machine

In the directory with `compose.yaml`:

```sh
mkdir -p cretflow-backup
docker compose cp cretflow:/data/backups cretflow-backup/
docker compose cp cretflow:/keys cretflow-backup/
```

This works while CretFlow runs and while it is stopped. It gives
`cretflow-backup/backups/` with the database backups and
`cretflow-backup/keys/` with the key ring. Store the key ring with care: it
protects the sign-in sessions and the stored credentials of your calendar
accounts, and its files are not encrypted themselves. That is what the
warning "No XML encryptor configured" in the log of the first start means.

## Restore a backup on the same machine

The image has no shell, so these steps use the small `busybox` image to copy
files inside the volume.

1. Stop CretFlow:

   ```sh
   docker compose stop
   ```

2. List the backups and choose one:

   ```sh
   docker run --rm -v cretflow_cretflow-data:/data busybox:1.37.0 ls /data/backups
   ```

3. Put the backup in place of the database, and remove the `-wal` and `-shm`
   files of the old database. Replace the file name with the one you chose:

   ```sh
   docker run --rm --user 1654:1654 -v cretflow_cretflow-data:/data busybox:1.37.0 \
     sh -c 'cp /data/backups/cretflow-daily-20261209T144157351Z.db /data/cretflow.db && rm -f /data/cretflow.db-wal /data/cretflow.db-shm'
   ```

4. If you restore a `pre-migration` backup to go back to an earlier version,
   set that version's image tag in `compose.yaml` first; see
   [Upgrade](upgrade.md#go-back-to-an-earlier-version).
5. Start CretFlow:

   ```sh
   docker compose up -d --wait
   ```

The key ring in `/keys` stays as it is; it has to be the one that belonged to
the database.

## Started without the right key ring

The client secrets and sign-in grants of connections are stored encrypted with
the key ring; the database alone does not reveal them. When CretFlow starts
with a key ring that cannot decrypt them, for example an empty `/keys` after a
wrong mount, every connection that was connected shows "Re-authorization
required" with the reason that the keys are missing, and the log names each
one. Nothing is deleted or overwritten. Stop CretFlow, put the key ring that
belongs to the database back in `/keys`, and start it again: those connections
are connected again without signing in.

## Restore onto a new machine

With `compose.yaml` and the `cretflow-backup` directory from
[Copy a backup off the machine](#copy-a-backup-off-the-machine) in the same
directory:

1. Create the container and its empty volumes, without starting it:

   ```sh
   docker compose create
   ```

2. Copy the chosen database backup and the key ring into the volumes and give
   them to CretFlow's user. Replace the file name with the one you chose:

   ```sh
   docker run --rm -v cretflow_cretflow-data:/data -v cretflow_cretflow-keys:/keys \
     -v "$PWD/cretflow-backup:/backup:ro" busybox:1.37.0 \
     sh -c 'cp /backup/backups/cretflow-daily-20261209T144157351Z.db /data/cretflow.db && cp -R /backup/keys/. /keys/ && chown -R 1654:1654 /data /keys'
   ```

3. Start CretFlow:

   ```sh
   docker compose up -d --wait
   ```

Sign in with the owner account of the backup.

## Readiness right after a restore

A backup taken while CretFlow ran still names that running container as the
holder of the instance lease. After a restore, `/readyz` therefore answers 503
with the failed check `instance lease` for up to two minutes, until that lease
has expired; then CretFlow takes the lease and becomes ready by itself. The
pages work in the meantime, except for connections: until CretFlow holds the
lease, requests on connections answer "This CretFlow instance is not active."
(see [One instance per data directory](installation.md#one-instance-per-data-directory)).
