// Keeps the repository in the general terms of REQ-082: CretFlow is a
// self-hosted automation tool for anyone who runs it, not the tool of one
// person or profession.
//
// Reads every tracked text file and reports each place that holds one of
// these, in any spelling of upper and lower case:
//
//   freelance
//   consultant
//   personal automation   (also where white space or a line break separates
//                          the two words)
//
// They count inside longer words too, such as their plurals. This script and
// its tests are the only files that may name them. Describe CretFlow instead
// as the README does.
//
// Usage: node scripts/check-wording.mjs [--root <dir>]
//
//   --root <dir>  check the tracked files of this directory instead of the
//                 repository that holds this script
//
// Prints one line per place, `path:line: "<found>" is wording that REQ-082
// refuses`, and one summary line. Exit status: 0 when no file holds the
// wording, 1 when one does, 2 when the check could not run, as in a directory
// that is no repository or one that tracks no file.

import { execFileSync } from "node:child_process";
import { lstatSync, readFileSync, readlinkSync, realpathSync } from "node:fs";
import { join } from "node:path";
import { parseArgs } from "node:util";

import { isBinary } from "./check-private-data.mjs";

const REFUSED = /freelance|consultant|personal\s+automation/gi;
const MAY_NAME_THEM = new Set(["scripts/check-wording.mjs", "scripts/check-wording.test.mjs"]);

/** The places of a text that hold refused wording, as { line, found }, in the order of the text. */
export function findWording(text) {
  return [...text.matchAll(REFUSED)].map((match) => ({
    line: text.slice(0, match.index).split("\n").length,
    found: match[0].replace(/\s+/g, " "),
  }));
}

/** The text of a tracked file, or null for a binary file and for one that is gone from the working tree. */
function textOf(location) {
  const entry = lstatSync(location, { throwIfNoEntry: false });
  if (entry?.isSymbolicLink()) {
    return readlinkSync(location); // git tracks the target of a link
  }
  if (!entry?.isFile()) {
    return null;
  }
  const content = readFileSync(location);
  return isBinary(content) ? null : content.toString("utf8");
}

function main(argv) {
  try {
    const { values } = parseArgs({ args: argv, options: { root: { type: "string" } } });
    const root = values.root ?? join(import.meta.dirname, "..");
    const tracked = execFileSync("git", ["-C", root, "ls-files", "-z"], { encoding: "utf8", stdio: ["ignore", "pipe", "pipe"] })
      .split("\0")
      .filter((path) => path !== "" && !MAY_NAME_THEM.has(path));
    // Nothing to read is a wrong directory, not a pass.
    if (tracked.length === 0) {
      throw new Error(`the repository at ${root} tracks no file, so there is nothing to check`);
    }
    let places = 0;
    for (const path of tracked) {
      for (const { line, found } of findWording(textOf(join(root, path)) ?? "")) {
        console.log(`${path}:${line}: "${found}" is wording that REQ-082 refuses`);
        places += 1;
      }
    }
    if (places === 0) {
      console.log(`check-wording: no refused wording in ${tracked.length} files.`);
      return 0;
    }
    console.log(
      `check-wording: ${places} place${places === 1 ? "" : "s"} with refused wording in ${tracked.length} files; ` +
        "describe CretFlow in general terms, as the README does.",
    );
    return 1;
  } catch (error) {
    console.error(`check-wording: ${String(error.stderr ?? "").trim() || error.message}`);
    console.error("Usage: node scripts/check-wording.mjs [--root <dir>]");
    return 2;
  }
}

// Run as a program, not when the tests import the functions (as in
// check-private-data.mjs).
const isProgram =
  import.meta.main ??
  (process.argv[1] !== undefined && realpathSync(process.argv[1]) === import.meta.filename);
if (isProgram) {
  process.exitCode = main(process.argv.slice(2));
}
