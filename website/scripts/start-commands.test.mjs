// The landing page and the README start CretFlow with the commands of
// docs/installation.md, unchanged. Run from website/ with: npm test

import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { join } from "node:path";
import { describe, test } from "node:test";

import { version } from "../site.mjs";
import { startCommands } from "../src/start-commands.mjs";

const ROOT = join(import.meta.dirname, "..", "..");

/** The lines of the `sh` code blocks of a Markdown file, without indentation and without the marker that Release Please reads. */
function commandsOf(path) {
  const commands = [];
  let inBlock = false;
  for (const line of readFileSync(join(ROOT, path), "utf8").split(/\r?\n/)) {
    if (/^\s*```/.test(line)) {
      inBlock = !inBlock && /^\s*```sh\s*$/.test(line);
    } else if (inBlock) {
      commands.push(line.trim().replace(/ # x-release-please-version$/, ""));
    }
  }
  return commands;
}

describe("the start commands", () => {
  const installation = commandsOf("docs/installation.md");

  test("of the landing page are commands of the installation page, in its order", () => {
    let from = 0;
    for (const command of startCommands) {
      const at = installation.indexOf(command, from);
      assert.notEqual(at, -1, `docs/installation.md does not show, after the commands before it: ${command}`);
      from = at + 1;
    }
  });

  test("of the README are those of the landing page", () => {
    assert.deepEqual(commandsOf("README.md"), startCommands);
  });

  // The README carries no marker on its command lines. Release Please sets the first version on every line
  // between two comments instead, so the address of the compose file is the only version that may stand there.
  test("of the README stand in the one block that Release Please updates, with no other version in it", () => {
    const lines = readFileSync(join(ROOT, "README.md"), "utf8").split(/\r?\n/);
    const start = lines.findIndex((line) => line.includes("x-release-please-start-version"));
    const end = lines.findIndex((line) => line.includes("x-release-please-end"));
    assert.ok(start !== -1 && end > start, "README.md has no block from `x-release-please-start-version` to `x-release-please-end`.");
    assert.equal(lines.filter((line) => line.includes("x-release-please")).length, 2, "README.md has a marker of Release Please beside the two of its block.");
    const versioned = lines.slice(start + 1, end).filter((line) => /\d+\.\d+\.\d+/.test(line));
    assert.deepEqual(versioned, startCommands.filter((command) => command.includes(version)));
  });
});
