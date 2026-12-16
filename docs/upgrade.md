# Upgrade

## Move to a new version

1. Read the release notes of the new version.
2. Choose **Back up now** under **Backups** on the **Settings** page, and
   copy the backups off the machine
   ([Copy a backup off the machine](backup-and-restore.md#copy-a-backup-off-the-machine)).
   Version 0.1.0 has no **Back up now**; copy its daily backups.
3. In `compose.yaml`, set the image tag to the new version, for example
   `ghcr.io/yveslaurentcreton/cretflow:0.2.0`.
4. In the directory with `compose.yaml`:

   ```sh
   docker compose pull
   docker compose up -d --wait
   ```

When the new version brings changes to the database schema, CretFlow first
writes a backup, `cretflow-pre-migration-<time>.db` in `/data/backups`, then
upgrades the schema, then starts serving. The log shows both steps:

```text
Database backup cretflow-pre-migration-20261209T144302301Z.db written
Applied 1 database migrations, up to 20261209130431_OwnerAccount
```

Read the log with `docker compose logs cretflow`.

If the upgrade of the schema fails, CretFlow stops, names the backup from
before it, and leaves that backup untouched. Restore it with the earlier
version, as described below.

## Go back to an earlier version

An earlier version does not start on a database that a later version has
upgraded. It stops with:

```text
CretFlow did not start: The database schema is newer than this version of CretFlow: it was created by a version with the migration 20261209130431_OwnerAccount. Start that version or a newer one, or restore a backup taken before the upgrade.
```

To go back, set the earlier version's tag in `compose.yaml` and restore the
`cretflow-pre-migration` backup that the upgrade wrote, as
[Backup and restore](backup-and-restore.md#restore-a-backup-on-the-same-machine)
describes. Whatever changed after the upgrade is lost.

## Upgrade the schema as a separate step

To upgrade the schema yourself instead of at start, set
`CRETFLOW_MIGRATE_ON_START` to `false` in `compose.yaml`. CretFlow then refuses
to start while the schema is out of date:

```text
CretFlow did not start: The database needs 1 migrations and CRETFLOW_MIGRATE_ON_START is false. Run the command `migrate` first, then start again.
```

Stop CretFlow and run the `migrate` command in a one-off container with the
same volumes. It also writes the backup first:

```sh
docker compose stop
docker compose run --rm cretflow migrate
docker compose up -d --wait
```

`migrate` answers `Applied 1 migrations.`, or `The database is up to date.`
when there was nothing to do.

## An abandoned migration lock

While it upgrades the schema, CretFlow holds a lock in the database. When the
process is killed in the middle of an upgrade, for example by a power cut, the
lock stays behind, and the next start stops with:

```text
CretFlow did not start: The database holds a migration lock that an interrupted migration left behind. Make sure no other CretFlow process is running, then run the command `migrate --release-lock` and start again.
```

Remove the lock only when no other CretFlow process uses the data volume:

```sh
docker compose stop
docker compose run --rm cretflow migrate --release-lock
```

The command asks for confirmation:

```text
The database holds a migration lock. Remove it only when no other CretFlow process is running.
Type yes to remove the lock:
```

Type `yes`. Then start CretFlow again with `docker compose up -d --wait`; it
applies the migrations that were interrupted. If an interrupted upgrade left
the database damaged, restore the `cretflow-pre-migration` backup instead.
