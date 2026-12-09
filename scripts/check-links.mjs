// Checks that the relative links in the repository's Markdown files resolve.
//
// Reads every tracked `*.md` file and checks each inline link, image and
// reference definition outside code:
//
//   - a relative target must name a tracked file, or a directory that holds
//     one; a target starting with `/` is read from the repository root, as
//     GitHub does;
//   - an anchor (`#part`) in a link to a Markdown file, or in a link within
//     the same file, must match a heading of that file, as GitHub turns
//     headings into anchors, or an `id` or `name` given in HTML.
//
// Links with a scheme (https:, mailto:, ...) are not fetched and not checked.
//
// Usage: node scripts/check-links.mjs [--root <dir>]
//
//   --root <dir>  check the tracked files of this directory instead of the
//                 repository that holds this script
//
// Prints one line per broken link, `path:line: target: reason`, and one
// summary line. Exit status: 0 when every link resolves, 1 when one does not,
// 2 when the check could not run.

import { execFileSync } from "node:child_process";
import { readFileSync, realpathSync } from "node:fs";
import { join, posix } from "node:path";
import { parseArgs } from "node:util";

const SCHEME = /^[a-z][a-z0-9+.-]*:/i;

/** For each line of a Markdown text, whether it belongs to a fenced code block. */
export function fencedLines(lines) {
  let fence = null;
  return lines.map((line) => {
    const marker = /^\s{0,3}(`{3,}|~{3,})/.exec(line);
    if (fence === null) {
      if (marker) {
        fence = marker[1];
        return true;
      }
      return false;
    }
    if (marker && marker[1][0] === fence[0] && marker[1].length >= fence.length && line.trim() === marker[1]) {
      fence = null;
    }
    return true;
  });
}

/** The lines of a Markdown text with fenced code blocks and inline code blanked out, numbering kept. */
export function proseLines(text) {
  const lines = text.split(/\r?\n/);
  const fenced = fencedLines(lines);
  return lines.map((line, index) => (fenced[index] ? "" : line.replace(/(`+)(?:(?!\1)[\s\S])*?\1/g, "")));
}

/** The link targets of one line of prose: inline links, images and reference definitions. */
export function linkTargets(line) {
  const targets = [];
  const definition = /^\s{0,3}\[[^\]]+\]:\s*(<[^>]*>|\S+)/.exec(line);
  if (definition) {
    targets.push(unwrap(definition[1]));
  }
  for (const match of line.matchAll(/!?\[(?:[^\]\\]|\\.)*\]\(\s*(<[^>]*>|[^)\s]+)(?:\s+(?:"[^"]*"|'[^']*'|\([^)]*\)))?\s*\)/g)) {
    targets.push(unwrap(match[1]));
  }
  return targets;
}

function unwrap(target) {
  return target.startsWith("<") && target.endsWith(">") ? target.slice(1, -1) : target;
}

/** The anchor GitHub gives a heading text. */
export function slug(heading) {
  const text = heading
    .replace(/!?\[([^\]]*)\]\([^)]*\)/g, "$1")
    .replace(/<[^>]+>/g, "")
    .replace(/[*`]/g, "")
    .trim()
    .toLowerCase();
  return text.replace(/[^\p{L}\p{M}\p{N}\p{Pc} -]/gu, "").replace(/ /g, "-");
}

/** Every anchor of a Markdown text: its headings, numbered as GitHub numbers repeats, and HTML ids and names. */
export function anchors(text) {
  const found = new Set();
  const counts = new Map();
  for (const line of proseLinesKeepingCode(text)) {
    const heading = /^\s{0,3}#{1,6}\s+(.*?)(?:\s+#+\s*)?$/.exec(line);
    if (heading) {
      const base = slug(heading[1]);
      const count = counts.get(base) ?? 0;
      counts.set(base, count + 1);
      found.add(count === 0 ? base : `${base}-${count}`);
    }
    for (const match of line.matchAll(/<[a-z][^>]*\s(?:id|name)\s*=\s*"([^"]+)"/gi)) {
      found.add(match[1]);
    }
  }
  return found;
}

// Headings keep their inline code, which is part of the anchor; only fenced blocks are left out.
function proseLinesKeepingCode(text) {
  const lines = text.split(/\r?\n/);
  const fenced = fencedLines(lines);
  return lines.map((line, index) => (fenced[index] ? "" : line));
}

/**
 * Checks the links of the given Markdown files. `files` maps each tracked
 * path to its content when it is Markdown; `tracked` holds every tracked path.
 * Returns the broken links as { path, line, target, reason }.
 */
export function checkLinks(files, tracked) {
  const directories = new Set();
  for (const path of tracked) {
    let directory = posix.dirname(path);
    while (directory !== ".") {
      directories.add(directory);
      directory = posix.dirname(directory);
    }
  }
  const anchorCache = new Map();
  const anchorsOf = (path) => {
    if (!anchorCache.has(path)) {
      anchorCache.set(path, anchors(files.get(path)));
    }
    return anchorCache.get(path);
  };

  const broken = [];
  for (const [path, content] of files) {
    proseLines(content).forEach((text, index) => {
      for (const target of linkTargets(text)) {
        if (SCHEME.test(target) || target.startsWith("//")) {
          continue;
        }
        const reason = resolve(path, target, tracked, directories, files, anchorsOf);
        if (reason) {
          broken.push({ path, line: index + 1, target, reason });
        }
      }
    });
  }
  return broken;
}

function resolve(from, target, tracked, directories, files, anchorsOf) {
  const hash = target.indexOf("#");
  const rawPath = hash === -1 ? target : target.slice(0, hash);
  const anchor = hash === -1 ? null : target.slice(hash + 1);
  let path;
  try {
    path = decodeURIComponent(rawPath.split("?")[0]);
  } catch {
    return "not a valid address";
  }

  let resolved;
  if (path === "") {
    resolved = from;
  } else {
    resolved = posix.normalize(path.startsWith("/") ? path.slice(1) : posix.join(posix.dirname(from), path));
    resolved = resolved.replace(/\/$/, "") || ".";
    if (resolved === ".." || resolved.startsWith("../")) {
      return "outside the repository";
    }
    if (!tracked.has(resolved) && !directories.has(resolved) && resolved !== ".") {
      return "no such tracked file or directory";
    }
  }

  if (anchor !== null && anchor !== "" && files.has(resolved)) {
    let decoded;
    try {
      decoded = decodeURIComponent(anchor);
    } catch {
      return "not a valid anchor";
    }
    if (!anchorsOf(resolved).has(decoded)) {
      return `no heading or id for #${anchor}`;
    }
  }
  return null;
}

function main(argv) {
  let root;
  try {
    const { values } = parseArgs({ args: argv, options: { root: { type: "string" } } });
    root = values.root ?? join(import.meta.dirname, "..");
    const listed = execFileSync("git", ["-C", root, "ls-files", "-z"], { encoding: "utf8" })
      .split("\0")
      .filter((path) => path !== "");
    const tracked = new Set(listed);
    const files = new Map(
      listed.filter((path) => path.toLowerCase().endsWith(".md")).map((path) => [path, readFileSync(join(root, path), "utf8")]),
    );
    const broken = checkLinks(files, tracked);
    for (const link of broken) {
      console.log(`${link.path}:${link.line}: ${link.target}: ${link.reason}`);
    }
    console.log(`check-links: ${broken.length} broken link(s) in ${files.size} Markdown file(s).`);
    return broken.length === 0 ? 0 : 1;
  } catch (error) {
    console.error(`check-links: ${error.message}`);
    console.error("Usage: node scripts/check-links.mjs [--root <dir>]");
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
