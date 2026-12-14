# CretFlow

**Personal automations between the systems you work in, on your own server.**

CretFlow is a self-hosted tool that runs personal automations, called flows,
between the systems a freelance consultant works in. Its first flow mirrors
a Microsoft 365 calendar into a Google calendar, so that the appointments of
every client show up in one place.

CretFlow is in early development. Each release publishes the image
`ghcr.io/yveslaurentcreton/cretflow:<version>` for `amd64` and `arm64`; the
[releases](https://github.com/yveslaurentcreton/CretFlow/releases) list the
versions and what changed, and [Installation](docs/installation.md) starts
CretFlow with Docker Compose. The current version runs as a container with its
owner account, sign-in, connections to Microsoft 365 and Google, and flows that
mirror a Microsoft 365 calendar into a Google calendar. The **Activity** page
shows every run and what it changed in Google.

- [Documentation](docs/README.md): installation with Docker Compose,
  configuration, backup, restore and upgrade
- [Contributing](CONTRIBUTING.md)
- [Security policy](SECURITY.md)
- [License](LICENSE): MIT
