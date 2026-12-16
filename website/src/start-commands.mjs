// The commands that start CretFlow, as the section "Start CretFlow" of
// docs/installation.md gives them, for the release this site documents.
// scripts/start-commands.test.mjs fails when the two differ.

import { repository, version } from "../site.mjs";

export const startCommands = [
  "mkdir ~/cretflow-run",
  "cd ~/cretflow-run",
  `curl -fsSLO ${repository.replace("github.com", "raw.githubusercontent.com")}/v${version}/compose.yaml`,
  "docker compose up -d --wait",
  "docker logs cretflow",
];
