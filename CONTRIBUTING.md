# Contributing to CretFlow

CretFlow is a personal MIT-licensed project in early development. Open an
issue to discuss a change before you start on it.

## Commits and language

- Write commit messages as [Conventional Commits](https://www.conventionalcommits.org):
  `feat: ...`, `fix: ...`, `docs: ...`, `test: ...`, `ci: ...`, `chore: ...`.
- Everything in the repository is written in English: code, comments, tests,
  documentation, commit messages and pull request texts.

## Sample data

The product and everything published with it hold no private data: no name of
a real company, person, account, tenant, calendar, host or domain, no real id,
and nothing copied from a real calendar. This holds for code, tests, fixtures,
documentation, screenshots, commit messages, branch names and pull request
texts. The author's name as copyright holder is the only exception.

Use only these sample values:

| For | Sample values |
|---|---|
| Companies | Contoso, Fabrikam, Northwind Traders |
| People | Alex Example, Robin Sample |
| Mail addresses and host names | names under `example.com`, `example.org` and `*.example`, such as `alex@example.com` and `calendar.contoso.example` |
| Tenant and client ids | zero-padded GUIDs, such as `00000000-0000-0000-0000-000000000001` |
| Calendars | "Clients", "Contoso", "Fabrikam" |

[`scripts/check-private-data.mjs`](scripts/check-private-data.mjs) checks the
tracked files and, with `--commits`, the commit messages. It fails on an e-mail
address outside the sample domains, a GUID that is not a zero-padded sample id,
an IPv4 address, a user-profile path and a generated Windows computer name.
[`scripts/private-data-samples.json`](scripts/private-data-samples.json) lists
every value it allows, with its reason. It reads the tracked files, so
`git add` new files first:

```sh
node scripts/check-private-data.mjs --commits origin/main..HEAD
```

A maintainer adds `--terms <file>` with a private list of real names, kept
outside the repository. The check reports the place and the number of a term,
never the term itself. `--text <file>` checks a text that is published without
a push, such as a pull request text or release notes.

Replace a reported value by a sample value. A new sample value goes into
`scripts/private-data-samples.json`, with its reason, and into the table above
in the same change. The tests of the check run with
`node --test "scripts/*.test.mjs"`.

## Releases

Releases are prepared by [Release Please](https://github.com/googleapis/release-please)
from the Conventional Commits on `main`: it keeps a release pull request open
with the next version and its release notes. Merging that pull request, after
the checks of `main` pass, creates the tag `v<version>`, the GitHub release and
the image `ghcr.io/yveslaurentcreton/cretflow:<version>` for `linux/amd64` and
`linux/arm64`. The version comes from `.release-please-manifest.json` only;
do not edit it, `CHANGELOG.md` or a version number by hand.

## Security

Read [`SECURITY.md`](SECURITY.md) to report a vulnerability privately.
