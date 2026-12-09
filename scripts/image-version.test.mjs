// Tests of scripts/image-version.mjs. Run them from the repository root with:
// node --test "scripts/*.test.mjs"

import assert from "node:assert/strict";
import { execFileSync, spawnSync } from "node:child_process";
import { mkdtempSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { after, describe, test } from "node:test";

import { decide, developmentVersion, manifestVersion } from "./image-version.mjs";

const SCRIPT = join(import.meta.dirname, "image-version.mjs");
const PROPS = "<Project><PropertyGroup><Version>0.0.0-dev</Version></PropertyGroup></Project>\n";

describe("manifestVersion", () => {
  test("reads the version of the root package", () => {
    assert.equal(manifestVersion('{ ".": "0.1.0" }'), "0.1.0");
  });

  test("refuses a manifest without a version for the root package", () => {
    assert.throws(() => manifestVersion('{ "src": "0.1.0" }'), /must map "\." to a version/);
    assert.throws(() => manifestVersion('{ ".": "v0.1.0" }'), /must map "\." to a version/);
  });
});

describe("developmentVersion", () => {
  test("reads the one Version element", () => {
    assert.equal(developmentVersion(PROPS), "0.0.0-dev");
  });

  test("refuses none or more than one", () => {
    assert.throws(() => developmentVersion("<Project />"), /must hold one <Version>/);
    assert.throws(() => developmentVersion("<Version>1.0.0</Version><Version>2.0.0</Version>"), /must hold one/);
  });
});

describe("decide", () => {
  const base = { event: "push", ref: "refs/heads/main", development: "0.0.0-dev" };

  test("a push to main that changes the manifest is a release of its version", () => {
    assert.deepEqual(decide({ ...base, current: "0.1.0", previous: "0.0.0" }), { version: "0.1.0", release: true });
    assert.deepEqual(decide({ ...base, current: "0.2.0", previous: "0.1.0" }), { version: "0.2.0", release: true });
  });

  test("a push to main that leaves the manifest alone carries the development version", () => {
    assert.deepEqual(decide({ ...base, current: "0.1.0", previous: "0.1.0" }), {
      version: "0.0.0-dev",
      release: false,
    });
  });

  test("the manifest before the first release is never a release", () => {
    assert.deepEqual(decide({ ...base, current: "0.0.0", previous: null }), { version: "0.0.0-dev", release: false });
  });

  test("a pull request or another branch never claims a released version", () => {
    for (const run of [
      { event: "pull_request", ref: "refs/pull/1/merge" },
      { event: "push", ref: "refs/heads/release-please--branches--main" },
      { event: "workflow_dispatch", ref: "refs/heads/main" },
    ]) {
      assert.deepEqual(decide({ ...base, ...run, current: "0.1.0", previous: "0.0.0" }), {
        version: "0.0.0-dev",
        release: false,
      });
    }
  });
});

describe("the program", () => {
  const repo = mkdtempSync(join(tmpdir(), "image-version-"));
  after(() => rmSync(repo, { recursive: true, force: true }));

  const git = (...args) => execFileSync("git", ["-C", repo, ...args], { stdio: "ignore" });
  const commit = (manifest, message) => {
    writeFileSync(join(repo, ".release-please-manifest.json"), manifest);
    writeFileSync(join(repo, "Directory.Build.props"), PROPS);
    git("add", ".");
    git("-c", "user.name=Alex Example", "-c", "user.email=alex@example.com", "-c", "commit.gpgsign=false", "commit", "--quiet", "--allow-empty", "-m", message);
  };
  const run = (...args) => spawnSync(process.execPath, [SCRIPT, "--root", repo, ...args], { encoding: "utf8" });

  git("init", "--quiet");

  test("prints the development version for the first commit", () => {
    commit('{ ".": "0.0.0" }\n', "chore: start");
    const result = run("--event", "push", "--ref", "refs/heads/main");
    assert.equal(result.status, 0, result.stderr);
    assert.equal(result.stdout, "version=0.0.0-dev\nrelease=false\n");
  });

  test("prints the release version for the commit that changes the manifest", () => {
    commit('{ ".": "0.1.0" }\n', "chore(main): release 0.1.0");
    const result = run("--event", "push", "--ref", "refs/heads/main");
    assert.equal(result.status, 0, result.stderr);
    assert.equal(result.stdout, "version=0.1.0\nrelease=true\n");
  });

  test("prints the development version for the same commit in a pull request", () => {
    const result = run("--event", "pull_request", "--ref", "refs/pull/1/merge");
    assert.equal(result.stdout, "version=0.0.0-dev\nrelease=false\n");
  });

  test("prints the development version for the next commit", () => {
    commit('{ ".": "0.1.0" }\n', "feat: something new");
    const result = run("--event", "push", "--ref", "refs/heads/main");
    assert.equal(result.stdout, "version=0.0.0-dev\nrelease=false\n");
  });

  test("fails with status 2 without its options", () => {
    const result = run();
    assert.equal(result.status, 2);
    assert.match(result.stderr, /Usage/);
  });
});
