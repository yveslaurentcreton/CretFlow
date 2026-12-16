# CretFlow documentation

CretFlow is in early development. These pages describe what the current
development version does. Pages for parts that do not exist yet hold only a
heading.

## Run CretFlow

- [Installation](installation.md): start CretFlow with Docker Compose and
  create the owner account with the setup code from the container log.
- [Configuration](configuration.md): every environment variable, the volumes
  and the port.
- [Choosing the public URL](public-url.md): the address at which your browser
  reaches CretFlow, HTTPS and reverse proxies.
- [Backup and restore](backup-and-restore.md): what CretFlow backs up by
  itself, how to copy it off the machine and how to restore it.
- [Upgrade](upgrade.md): moving to a new version, database migrations and an
  abandoned migration lock.
- [Resetting the password](reset-password.md): the recovery for a forgotten
  password.
- [Outbound connections](outbound-hosts.md): the hosts CretFlow connects to.

## Use CretFlow

- [Connections](connections.md): what a connection is, its states and what
  to do in each.
- [Setting up Microsoft 365](microsoft365-setup.md): the app registration in
  the client's tenant, what to ask the client's IT, and every error code.
- [Setting up Google](google-setup.md): the Google Cloud project, the
  consent screen and the OAuth client, the calendar access, and every error
  code.
- [Flows](flows.md): creating a flow from the template, the flows list, the
  states, and the flow page with "Run now".
- [The calendar mirror](mirror.md): what a mirror shows, what CretFlow reads,
  writes and keeps, and the Activity screen.

These pages are also published as a site, with navigation and search: <https://yveslaurentcreton.github.io/CretFlow/>.
