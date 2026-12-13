# CretFlow

**Personal automations between the systems you work in, on your own server.**

CretFlow is a self-hosted tool that runs personal automations, called flows,
between the systems a freelance consultant works in. Its first flow mirrors
a Microsoft 365 calendar into a Google calendar, so that the appointments of
every client show up in one place.

CretFlow is in early development. There is no release yet, and no published
image: [Installation](docs/installation.md#the-image) builds the image from
this repository. The current version runs as a container with its owner
account, sign-in, connections to Microsoft 365 and Google, and flows that
mirror a Microsoft 365 calendar into a Google calendar. CretFlow records the
activity of every flow, but the **Activity** page has no content yet.

- [Documentation](docs/README.md): installation with Docker Compose,
  configuration, backup, restore and upgrade
- [Contributing](CONTRIBUTING.md)
- [Security policy](SECURITY.md)
- [License](LICENSE): MIT
