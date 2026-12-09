// Decides the version an image build carries, from the one version source:
// .release-please-manifest.json, which Release Please maintains.
//
// A build is a release build when it runs for a push to main and the commit
// changes the version in the manifest: that is the merge of a release pull
// request. A release build carries the manifest's version. Every other build
// carries the development version of Directory.Build.props, so that it never
// claims a released version.
//
// Usage: node scripts/image-version.mjs --event <name> --ref <ref> [--root <dir>]
//
//   --event <name>  the GitHub event that started the run, such as push or
//                   pull_request
//   --ref <ref>     the Git ref of the run, such as refs/heads/main
//   --root <dir>    the repository to read; by default the one that holds
//                   this script
//
// Prints `version=<version>` and `release=<true|false>`, one per line, in the
// form of $GITHUB_OUTPUT. Exit status: 0 on success, 2 when the version could
// not be decided.

import { execFileSync } from "node:child_process";
import { readFileSync, realpathSync } from "node:fs";
import { join } from "node:path";
import { parseArgs } from "node:util";

export const MANIFEST = ".release-please-manifest.json";
const PROPS = "Directory.Build.props";
const RELEASE_REF = "refs/heads/main";
// The manifest's version before the first release.
const UNRELEASED = "0.0.0";
// A Semantic Version without build metadata.
const SEMVER = /^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(-[0-9A-Za-z.-]+)?$/;

/** The version of the root package in the content of the manifest. */
export function manifestVersion(content) {
  const version = JSON.parse(content)?.["."];
  if (typeof version !== "string" || !SEMVER.test(version)) {
    throw new Error(`${MANIFEST} must map "." to a version, found ${JSON.stringify(version)}`);
  }
  return version;
}

/** The development version: the one <Version> element of Directory.Build.props. */
export function developmentVersion(content) {
  const versions = [...content.matchAll(/<Version>([^<]*)<\/Version>/g)].map((match) => match[1].trim());
  if (versions.length !== 1 || !SEMVER.test(versions[0])) {
    throw new Error(`${PROPS} must hold one <Version> with a version, found ${JSON.stringify(versions)}`);
  }
  return versions[0];
}

/**
 * Decides the version. `previous` is the manifest's version in the parent
 * commit, or null when the parent has no manifest.
 */
export function decide({ event, ref, current, previous, development }) {
  const release = event === "push" && ref === RELEASE_REF && current !== UNRELEASED && current !== previous;
  return { version: release ? current : development, release };
}

function git(root, ...args) {
  return execFileSync("git", ["-C", root, ...args], { encoding: "utf8", stdio: ["ignore", "pipe", "pipe"] });
}

/** The manifest's content in the parent of HEAD, or null when there is none. */
function parentManifest(root) {
  try {
    git(root, "rev-parse", "--verify", "--quiet", "HEAD^{commit}");
  } catch {
    throw new Error("HEAD has no commit");
  }
  try {
    git(root, "rev-parse", "--verify", "--quiet", "HEAD^");
  } catch {
    return null;
  }
  try {
    return git(root, "show", `HEAD^:${MANIFEST}`);
  } catch {
    return null;
  }
}

function main() {
  const { values } = parseArgs({
    options: {
      event: { type: "string" },
      ref: { type: "string" },
      root: { type: "string", default: join(import.meta.dirname, "..") },
    },
  });
  if (!values.event || !values.ref) {
    throw new Error("Usage: node scripts/image-version.mjs --event <name> --ref <ref> [--root <dir>]");
  }
  const root = values.root;
  const current = manifestVersion(readFileSync(join(root, MANIFEST), "utf8"));
  const parent = parentManifest(root);
  const { version, release } = decide({
    event: values.event,
    ref: values.ref,
    current,
    previous: parent === null ? null : manifestVersion(parent),
    development: developmentVersion(readFileSync(join(root, PROPS), "utf8")),
  });
  process.stdout.write(`version=${version}\nrelease=${release}\n`);
}

// Run as a program, not when the tests import the functions (as in
// check-private-data.mjs).
const isProgram =
  import.meta.main ??
  (process.argv[1] !== undefined && realpathSync(process.argv[1]) === import.meta.filename);
if (isProgram) {
  try {
    main();
  } catch (error) {
    process.stderr.write(`image-version: ${error.message}\n`);
    process.exitCode = 2;
  }
}
