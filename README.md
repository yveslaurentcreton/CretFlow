<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="website/src/assets/mark-dark.svg">
    <img src="website/src/assets/mark-light.svg" width="80" height="80" alt="CretFlow logo">
  </picture>
</p>

<h1 align="center">CretFlow</h1>

<p align="center"><strong>Self-hosted automation between the systems you work in.</strong></p>

<p align="center">
  <a href="https://github.com/yveslaurentcreton/CretFlow/releases/latest"><img src="https://img.shields.io/github/v/release/yveslaurentcreton/CretFlow?label=release&amp;color=2356d4" alt="Latest release"></a>
  <a href="https://github.com/yveslaurentcreton/CretFlow/actions/workflows/release.yml"><img src="https://img.shields.io/github/actions/workflow/status/yveslaurentcreton/CretFlow/release.yml?branch=main&amp;label=checks" alt="Status of the checks on main"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-5c6470" alt="License: MIT"></a>
</p>

<p align="center">
  <a href="https://yveslaurentcreton.github.io/CretFlow/"><strong>Read the documentation →</strong></a>
  &nbsp;·&nbsp;
  <a href="https://yveslaurentcreton.github.io/CretFlow/installation/">Installation</a>
  &nbsp;·&nbsp;
  <a href="https://github.com/yveslaurentcreton/CretFlow/releases">Releases</a>
</p>

CretFlow is a self-hosted automation tool: it runs flows between the systems you work in. In a flow, a trigger notices what changed in one system, steps shape it by your rules, and an action applies it to the other. CretFlow runs on [your own server](https://yveslaurentcreton.github.io/CretFlow/installation/), with [credentials you create yourself](https://yveslaurentcreton.github.io/CretFlow/connections/), and [shows you every run and what it changed](https://yveslaurentcreton.github.io/CretFlow/mirror/#seeing-what-cretflow-did).

## What it does today

The first flow is a [calendar mirror](https://yveslaurentcreton.github.io/CretFlow/mirror/): it mirrors the default calendar of a Microsoft 365 account into a Google calendar. Appointments in the window you set become events there, and a later change or cancellation follows. A mirror carries no attendees, so nobody is notified, and your own events in that calendar are left alone.

CretFlow is in early development. Planned, and not there yet: a canvas that shows each flow and each of its runs, and more building blocks to make flows from.

## Get started

CretFlow is one Linux container. On a machine with Docker and its Compose plugin:

<!-- x-release-please-start-version -->

```sh
mkdir ~/cretflow-run
cd ~/cretflow-run
curl -fsSLO https://raw.githubusercontent.com/yveslaurentcreton/CretFlow/v0.2.0/compose.yaml
docker compose up -d --wait
docker logs cretflow
```

<!-- x-release-please-end -->

The log holds a setup code. Open `http://localhost:8080`, enter the code and create the owner account. [Installation](https://yveslaurentcreton.github.io/CretFlow/installation/) explains each step and [what comes next](https://yveslaurentcreton.github.io/CretFlow/installation/#after-the-first-start): two connections and a flow.

## Documentation

**[The documentation site](https://yveslaurentcreton.github.io/CretFlow/)** covers installing, configuring, backing up and upgrading CretFlow, connecting your accounts, and the calendar mirror. Its pages are written in [`docs/`](docs/README.md).

[Contributing](CONTRIBUTING.md) · [Security policy](SECURITY.md) · [License](LICENSE): MIT
