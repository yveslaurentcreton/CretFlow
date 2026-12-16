# CretFlow documentation

CretFlow is in early development. These pages describe the version they are
published with. At the tag of a release and on the
[documentation site](https://yveslaurentcreton.github.io/CretFlow/), which
has navigation and search, that is the release; on the `main` branch it is
the code as it stands.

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
  the tenant of your account, what to ask the tenant's administrator, and
  every error code.
- [Setting up Google](google-setup.md): the Google Cloud project, the
  consent screen and the OAuth client, the calendar access, and every error
  code.
- [Flows](flows.md): creating a flow from the template, the flows list, the
  states, and the flow page with "Run now".
- [The calendar mirror](mirror.md): what a mirror shows, what CretFlow reads,
  writes and keeps, and the Activity screen.
