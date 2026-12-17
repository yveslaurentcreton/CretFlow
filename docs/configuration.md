# Configuration

CretFlow reads a few environment variables when it starts. What you change
while it runs, such as connections and flows, lives in its database. The
**Settings** page shows the version, and under **Backups** it writes a backup
of the database when you choose **Back up now**
([Backup and restore](backup-and-restore.md#back-up-now)).

CretFlow checks the variables at start. A missing or invalid value stops the
start: the container exits with code 1 and logs `CretFlow did not start:`
followed by the name of the variable and the form it expects.

Besides its commands `healthcheck`, `migrate` ([Upgrade](upgrade.md)) and
`reset-password` ([Resetting the password](reset-password.md)), CretFlow
needs no arguments: its settings are the variables below. An argument it does
not know, such as `--help`, does not start it: the container exits with code 2
and names the commands.

## Variables

| Variable | Required | Default | Meaning |
| --- | --- | --- | --- |
| `CRETFLOW_PUBLIC_URL` | yes | none | The absolute `http` or `https` URL at which your browser reaches CretFlow, without query or fragment, for example `https://cretflow.example.com`. See [Choosing the public URL](public-url.md). |
| `CRETFLOW_DATA_DIR` | no | `/data` | The directory of the database and its backups. |
| `CRETFLOW_KEYS_DIR` | no | `/keys` | The directory of the key ring that protects the sign-in cookies and the stored credentials of connections. |
| `CRETFLOW_MIGRATE_ON_START` | no | `true` | `true` upgrades the database schema at start, after a backup. `false` refuses to start while the schema is out of date; run `migrate` instead. See [Upgrade](upgrade.md). |
| `CRETFLOW_TRUSTED_PROXIES` | behind a reverse proxy or a tunnel | none | The IP addresses or networks of reverse proxies whose `X-Forwarded-For` and `X-Forwarded-Proto` headers CretFlow trusts, separated by commas, for example `192.0.2.1`; a network is written with its prefix length, such as `/24`. Without it, CretFlow trusts no forwarded headers: behind a proxy every client then has the proxy's address, and the sign-in limits count them all together, so one client can keep the owner from signing in. **Required** when a reverse proxy or a tunnel forwards the requests. CretFlow logs a warning once per start when forwarded headers arrive from an address that is not listed. |
| `CRETFLOW_DEMO` | no | `false` | Reserved for the demo connector, which is not available yet. Accepts `true` or `false`. |
| `ASPNETCORE_HTTP_PORTS` | no | `8080` | The port CretFlow listens on inside the container. The health check asks the first port listed. |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | no | none | When set, CretFlow exports logs, traces and metrics with OpenTelemetry over OTLP to this address, for example `http://otel-collector.example.com:4317`. Without it, nothing leaves the machine. The other standard `OTEL_` variables, such as `OTEL_EXPORTER_OTLP_PROTOCOL`, apply as well. |

`true` and `false` are accepted in any letter case.

## Volumes

| Path in the container | Holds | Back it up |
| --- | --- | --- |
| `/data` | `cretflow.db` with its `-wal` and `-shm` files, and `backups/` | Copy `backups/`, not the live database; see [Backup and restore](backup-and-restore.md). |
| `/keys` | the key ring | Copy it with every backup, and keep it apart from the data. Without the key ring, CretFlow cannot read what it encrypted with it. |

Both directories must be writable by the user id 1654. Named Docker volumes,
as in the compose example, are created with that owner by the image. Keep
`/data` on a local disk; see
[Keep the data on a local disk](installation.md#keep-the-data-on-a-local-disk).

## Logs

CretFlow writes its logs as JSON lines to standard output, with UTC
timestamps. They carry ids, counts, codes and durations, never a password,
token or calendar content. Read them with `docker logs cretflow` or
`docker compose logs cretflow`.

The one secret in the log is the setup code of the first start: while no
owner exists, every start writes a new one, so that the person who runs the
container can create the owner account; see
[Installation](installation.md#the-setup-code). It is written to standard
output only: when `OTEL_EXPORTER_OTLP_ENDPOINT` is set, the exported logs
leave that line out.
