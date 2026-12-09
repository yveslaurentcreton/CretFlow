// Tests of scripts/check-links.mjs. Run them from the repository root with:
// node --test "scripts/*.test.mjs"

import assert from "node:assert/strict";
import { execFileSync, spawnSync } from "node:child_process";
import { mkdirSync, mkdtempSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { dirname, join } from "node:path";
import { after, describe, test } from "node:test";

import { anchors, checkLinks, linkTargets, proseLines, slug } from "./check-links.mjs";

const SCRIPT = join(import.meta.dirname, "check-links.mjs");

function check(markdown, others = []) {
  const files = new Map(Object.entries(markdown));
  const tracked = new Set([...files.keys(), ...others]);
  return checkLinks(files, tracked).map(({ path, line, target, reason }) => `${path}:${line}: ${target}: ${reason}`);
}

describe("linkTargets", () => {
  test("finds inline links, images with titles and reference definitions", () => {
    assert.deepEqual(linkTargets('See [the guide](docs/guide.md#start) and ![logo](img/logo.png "Logo").'), [
      "docs/guide.md#start",
      "img/logo.png",
    ]);
    assert.deepEqual(linkTargets("[guide]: docs/guide.md"), ["docs/guide.md"]);
    assert.deepEqual(linkTargets("[spaced](<my file.md>)"), ["my file.md"]);
  });
});

describe("proseLines", () => {
  test("blanks fenced blocks and inline code and keeps the line numbers", () => {
    const lines = proseLines("a [x](one.md)\n```sh\n[y](two.md)\n```\n`[z](three.md)` b");
    assert.deepEqual(lines, ["a [x](one.md)", "", "", "", " b"]);
  });
});

describe("slug", () => {
  test("follows GitHub's anchors", () => {
    assert.equal(slug("Build, test and format"), "build-test-and-format");
    assert.equal(slug("The `migrate` command"), "the-migrate-command");
    assert.equal(slug("Upgrade: 0.1.0 to 0.2.0"), "upgrade-010-to-020");
    assert.equal(slug("See [the guide](guide.md)"), "see-the-guide");
  });

  test("numbers repeated headings and reads HTML ids", () => {
    const found = anchors('# Notes\n## Notes\n<a id="custom"></a>\n```\n# Not a heading\n```\n');
    assert.deepEqual([...found].sort(), ["custom", "notes", "notes-1"]);
  });
});

describe("checkLinks", () => {
  test("accepts tracked files, directories, anchors and external links", () => {
    const broken = check(
      {
        "README.md": "# Readme\n[docs](docs/README.md) [dir](docs/) [top](#readme) [root](/LICENSE) [web](https://example.com/x.md)",
        "docs/README.md": "# Docs\n[up](../README.md#readme) [mail](mailto:alex@example.com) [self](#docs)",
      },
      ["LICENSE"],
    );
    assert.deepEqual(broken, []);
  });

  test("reports a missing file, a missing anchor and a path outside the repository", () => {
    const broken = check({
      "README.md": "# Readme\n[a](docs/missing.md)\n[b](#nowhere)\n[c](../outside.md)",
    });
    assert.deepEqual(broken, [
      "README.md:2: docs/missing.md: no such tracked file or directory",
      "README.md:3: #nowhere: no heading or id for #nowhere",
      "README.md:4: ../outside.md: outside the repository",
    ]);
  });

  test("checks an anchor in another Markdown file", () => {
    const broken = check({
      "README.md": "[ok](docs/guide.md#start-here) [bad](docs/guide.md#stop-here)",
      "docs/guide.md": "# Guide\n## Start here\n",
    });
    assert.deepEqual(broken, ["README.md:1: docs/guide.md#stop-here: no heading or id for #stop-here"]);
  });

  test("ignores links in code", () => {
    assert.deepEqual(check({ "README.md": "```\n[a](missing.md)\n```\n`[b](missing.md)`\n" }), []);
  });
});

describe("the program", () => {
  const repo = mkdtempSync(join(tmpdir(), "check-links-"));
  after(() => rmSync(repo, { recursive: true, force: true }));

  const write = (path, content) => {
    mkdirSync(dirname(join(repo, path)), { recursive: true });
    writeFileSync(join(repo, path), content);
    execFileSync("git", ["-C", repo, "add", path]);
  };
  const run = (...args) => spawnSync(process.execPath, [SCRIPT, "--root", repo, ...args], { encoding: "utf8" });

  execFileSync("git", ["-C", repo, "init", "--quiet"]);

  test("passes when every link resolves", () => {
    write("README.md", "# Readme\n[docs](docs/index.md#use)\n");
    write("docs/index.md", "# Index\n## Use\n");
    const result = run();
    assert.equal(result.status, 0, result.stdout + result.stderr);
    assert.match(result.stdout, /0 broken link\(s\) in 2 Markdown file\(s\)/);
  });

  test("fails and names the place of a broken link", () => {
    write("docs/index.md", "# Index\n\n[gone](removed.md)\n");
    const result = run();
    assert.equal(result.status, 1);
    assert.match(result.stdout, /^README\.md:2: docs\/index\.md#use: no heading or id for #use$/m);
    assert.match(result.stdout, /^docs\/index\.md:3: removed\.md: no such tracked file or directory$/m);
  });

  test("an untracked file does not count", () => {
    writeFileSync(join(repo, "removed.md"), "# Removed\n");
    assert.match(run().stdout, /removed\.md: no such tracked file/);
  });

  test("fails with status 2 when the directory is not a repository", () => {
    const empty = mkdtempSync(join(tmpdir(), "check-links-empty-"));
    try {
      assert.equal(run("--root", empty).status, 2);
    } finally {
      rmSync(empty, { recursive: true, force: true });
    }
  });
});
