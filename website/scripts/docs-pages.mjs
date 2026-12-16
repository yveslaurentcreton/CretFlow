// Generates the pages of the documentation site from the repository's docs/.
//
// docs/ is the only source of the documentation: its Markdown files are read
// on GitHub as they are, and the site shows the same text. For each page that
// the index docs/README.md lists, this script writes one page of the site:
//
//   - the first heading (`# Title`) becomes the title and leaves the text;
//   - a link to another page of docs/ becomes a link to that page of the
//     site, with its anchor; a link to the index leads to the landing page;
//   - a link to a file or directory of the repository outside docs/ becomes a
//     link to it on GitHub, at the tag of the documented release;
//   - a link with a scheme, a link within the page and everything in code
//     (a fenced block or backticks) stay as they are;
//   - the page names its source file on GitHub, for "Edit page".
//
// The address of a page is the name of its file: docs/installation.md is
// <base>/installation/. The navigation follows the index: its `##` groups,
// and under each the pages its list items link to, in that order and under
// those names.
//
// The generation fails, and writes nothing, when the index and the files
// disagree (a page the index does not list, an entry without a file) or when
// a link has no address on the site or on GitHub. Markdown is read as far as
// the documentation uses it: inline links, images and reference definitions;
// code is what a fence (``` or ~~~) or backticks enclose, not an indented
// block.
//
// Usage: node scripts/docs-pages.mjs [--root <dir>] [--out <dir>]
//
//   --root <dir>  read docs/ of this directory instead of the repository that
//                 holds this script
//   --out <dir>   write the pages there instead of src/content/docs/generated
//
// The output directory is replaced as a whole. Prints one line per problem,
// `path:line: target: reason`, and one summary line. Exit status: 0 when the
// pages were written, 1 when there is a problem, 2 when it could not run.

import { existsSync, mkdirSync, readdirSync, readFileSync, realpathSync, rmSync, statSync, writeFileSync } from "node:fs";
import { join, posix, sep } from "node:path";
import { parseArgs } from "node:util";

import { base, repository, version } from "../site.mjs";

const DOCS = "docs";
const INDEX = "README.md";
// "Edit page" opens the file on the branch that changes are proposed to.
const EDIT_BRANCH = "main";
const PAGE_NAME = /^[a-z0-9][a-z0-9-]*\.md$/;
const KEPT_BY_THE_SITE = new Set(["index", "404"]);
const SCHEME = /^[a-z][a-z0-9+.-]*:/i;
const USAGE = "Usage: node scripts/docs-pages.mjs [--root <dir>] [--out <dir>]";

/** The generation's problems, one line each, as the program prints them. */
export class DocsProblems extends Error {
  constructor(problems) {
    super(problems.join("\n"));
    this.name = "DocsProblems";
    this.problems = problems;
  }
}

// ---------------------------------------------------------------------------
// The index
// ---------------------------------------------------------------------------

/**
 * Reads the index: its `##` groups and, under each, the pages that its list
 * items link to, as [{ label, pages: [{ label, file, slug, line }] }]. A
 * group without a page is not part of the navigation.
 */
export function readIndex(markdown) {
  const lines = markdown.split("\n").map((line) => line.replace(/\r$/, ""));
  const fenced = fencedLines(lines);
  const groups = [];
  const problems = [];
  const listed = new Set();
  lines.forEach((line, index) => {
    if (fenced[index]) {
      return;
    }
    const heading = /^##[ \t]+(.*?)(?:[ \t]+#+)?[ \t]*$/.exec(line);
    if (heading) {
      groups.push({ label: plainText(heading[1]), pages: [] });
      return;
    }
    const entry = /^(?:[-*+]|\d+[.)])[ \t]+(.*)$/.exec(line);
    if (!entry) {
      return;
    }
    const place = `${DOCS}/${INDEX}:${index + 1}`;
    const group = groups.at(-1);
    const link = /^\[((?:[^\]\\]|\\.)+)\]\(([^)\s]+)\)/.exec(entry[1]);
    if (!group) {
      problems.push(`${place}: an entry of the index stands under a \`##\` group`);
    } else if (!link) {
      problems.push(`${place}: an entry of the index starts with a link to its page, as \`- [Name](page.md)\``);
    } else if (!PAGE_NAME.test(link[2])) {
      problems.push(`${place}: ${link[2]}: an entry of the index links to a page directly in ${DOCS}/, named in lower-case letters, digits and dashes`);
    } else if (KEPT_BY_THE_SITE.has(slugOf(link[2]))) {
      problems.push(`${place}: ${link[2]}: the site keeps this address for its own page`);
    } else if (listed.has(link[2])) {
      problems.push(`${place}: ${link[2]}: the index lists this page twice`);
    } else {
      listed.add(link[2]);
      group.pages.push({ label: plainText(link[1]), file: link[2], slug: slugOf(link[2]), line: index + 1 });
    }
  });
  if (problems.length === 0 && listed.size === 0) {
    problems.push(`${DOCS}/${INDEX}: the index lists no page`);
  }
  if (problems.length > 0) {
    throw new DocsProblems(problems);
  }
  return groups.filter((group) => group.pages.length > 0);
}

/** The groups of the index in the form of Starlight's sidebar. */
export function sidebar(groups) {
  return groups.map((group) => ({
    label: group.label,
    items: group.pages.map(({ label, slug }) => ({ label, slug })),
  }));
}

const slugOf = (file) => file.slice(0, -".md".length);

/** A heading or a link text without its Markdown: no backticks, emphasis or link syntax. */
function plainText(markdown) {
  return markdown
    .replace(/!?\[((?:[^\]\\]|\\.)*)\]\([^)]*\)/g, "$1")
    .replace(/[*`]/g, "")
    .replace(/\\([!-/:-@[-`{-~])/g, "$1")
    .trim();
}

// ---------------------------------------------------------------------------
// Markdown: code and links
// ---------------------------------------------------------------------------

/** For each line of a Markdown text, whether it belongs to a fenced code block, at any indentation. */
function fencedLines(lines) {
  let fence = null;
  return lines.map((line) => {
    const marker = /^[ \t]*(?:>[ \t]*)*(`{3,}|~{3,})(.*)$/.exec(line);
    if (fence === null) {
      // The info string of a backtick fence holds no backtick; otherwise the line is inline code.
      if (marker && !(marker[1][0] === "`" && marker[2].includes("`"))) {
        fence = marker[1];
        return true;
      }
      return false;
    }
    if (marker && marker[1][0] === fence[0] && marker[1].length >= fence.length && marker[2].trim() === "") {
      fence = null;
    }
    return true;
  });
}

/**
 * Returns the Markdown with the target of every link outside code replaced by
 * `mapTarget(target, line)`: inline links, images and reference definitions.
 * Lines and line endings stay as they are.
 */
export function rewriteLinks(markdown, mapTarget) {
  const lines = markdown.split("\n");
  const fenced = fencedLines(lines);
  const result = [];
  let block = [];
  const closeBlock = (nextIndex) => {
    if (block.length > 0) {
      result.push(...rewriteBlock(block.join("\n"), nextIndex - block.length + 1, mapTarget).split("\n"));
      block = [];
    }
  };
  lines.forEach((line, index) => {
    // Links and code spans do not reach across a blank line or a fence.
    if (fenced[index] || line.trim() === "") {
      closeBlock(index);
      result.push(line);
    } else {
      block.push(line);
    }
  });
  closeBlock(lines.length);
  return result.join("\n");
}

function rewriteBlock(text, firstLine, mapTarget) {
  const lineAt = (offset) => firstLine + text.slice(0, offset).split("\n").length - 1;
  // A target that the mapping leaves alone stays as it was written, angle brackets included.
  const mapped = (written, line) => {
    const target = unwrap(written);
    const address = target === "" ? target : mapTarget(target, line);
    return address === target ? written : address;
  };

  const special = /[\\`[]/g;
  const rewrite = (from, to) => {
    let out = "";
    let at = from;
    while (at < to) {
      special.lastIndex = at;
      const found = special.exec(text);
      const next = found && found.index < to ? found.index : to;
      out += text.slice(at, next);
      at = next;
      if (at >= to) {
        break;
      }
      if (text[at] === "\\") {
        out += text.slice(at, at + 2);
        at += 2;
      } else if (text[at] === "`") {
        const end = codeEnd(text, at, to);
        out += text.slice(at, end);
        at = end;
      } else {
        const link = inlineLinkAt(text, at, to);
        if (link) {
          const target = mapped(text.slice(link.targetStart, link.targetEnd), lineAt(link.targetStart));
          out += `[${rewrite(at + 1, link.textEnd)}${text.slice(link.textEnd, link.targetStart)}${target}${text.slice(link.targetEnd, link.end)}`;
          at = link.end;
        } else {
          out += "[";
          at += 1;
        }
      }
    }
    return out;
  };

  // A reference definition: `[label]: target`. A footnote, `[^label]: text`, is none.
  const definition = /^( {0,3}\[(?!\^)(?:[^\]\\]|\\.)+\]:[ \t]*)(<[^>\r]*>|[^\s<]\S*)/;
  return rewrite(0, text.length)
    .split("\n")
    .map((line, index) => line.replace(definition, (_, label, written) => label + mapped(written, firstLine + index)))
    .join("\n");
}

const unwrap = (written) => (written.startsWith("<") && written.endsWith(">") ? written.slice(1, -1) : written);

/**
 * Where the code that starts with the backticks at `start` ends: after the
 * next run of as many backticks, or after the opening run itself when no such
 * run follows and the backticks are plain text.
 */
function codeEnd(text, start, limit) {
  let open = start;
  while (open < limit && text[open] === "`") {
    open += 1;
  }
  let at = open;
  while (at < limit) {
    const tick = text.indexOf("`", at);
    if (tick === -1 || tick >= limit) {
      break;
    }
    let close = tick;
    while (close < limit && text[close] === "`") {
      close += 1;
    }
    if (close - tick === open - start) {
      return close;
    }
    at = close;
  }
  return open;
}

/**
 * The inline link or image whose text opens with the bracket at `start`:
 * `[text](target "title")`, where the text may hold brackets, code and line
 * breaks, and the target may stand in angle brackets. Null when it is none.
 */
function inlineLinkAt(text, start, limit) {
  const textEnd = closingBracket(text, start, limit);
  if (textEnd === -1 || text[textEnd + 1] !== "(") {
    return null;
  }
  const targetStart = afterWhiteSpace(text, textEnd + 2, limit);
  let targetEnd = targetStart;
  if (text[targetStart] === "<") {
    targetEnd = text.indexOf(">", targetStart) + 1;
    if (targetEnd === 0 || targetEnd > limit || text.slice(targetStart, targetEnd).includes("\n")) {
      return null;
    }
  } else {
    let open = 0;
    for (; targetEnd < limit && !/\s/.test(text[targetEnd]); targetEnd += 1) {
      if (text[targetEnd] === "\\") {
        targetEnd += 1;
      } else if (text[targetEnd] === "(") {
        open += 1;
      } else if (text[targetEnd] === ")") {
        if (open === 0) {
          break;
        }
        open -= 1;
      }
    }
    if (open !== 0) {
      return null;
    }
  }
  let end = afterWhiteSpace(text, targetEnd, limit);
  if (end > targetEnd && end < limit && `"'(`.includes(text[end])) {
    const closing = text[end] === "(" ? ")" : text[end];
    end += 1;
    while (end < limit && text[end] !== closing) {
      end += text[end] === "\\" ? 2 : 1;
    }
    end = afterWhiteSpace(text, end + 1, limit);
  }
  if (end >= limit || text[end] !== ")") {
    return null;
  }
  return { textEnd, targetStart, targetEnd, end: end + 1 };
}

/** The bracket that closes the one at `start`, past escapes, code and nested brackets; -1 when none does. */
function closingBracket(text, start, limit) {
  let depth = 0;
  let at = start;
  while (at < limit) {
    if (text[at] === "\\") {
      at += 2;
    } else if (text[at] === "`") {
      at = codeEnd(text, at, limit);
    } else {
      if (text[at] === "[") {
        depth += 1;
      } else if (text[at] === "]") {
        depth -= 1;
        if (depth === 0) {
          return at;
        }
      }
      at += 1;
    }
  }
  return -1;
}

function afterWhiteSpace(text, start, limit) {
  let at = start;
  while (at < limit && /\s/.test(text[at])) {
    at += 1;
  }
  return at;
}

// ---------------------------------------------------------------------------
// Pages
// ---------------------------------------------------------------------------

/**
 * Generates the site's pages from `<repositoryRoot>/docs` into
 * `outputDirectory`, which it replaces. Returns the groups of the index.
 * Throws DocsProblems, and writes nothing, when there is a problem.
 */
export function generate({ repositoryRoot, outputDirectory, base, repository, version }) {
  const docs = join(repositoryRoot, DOCS);
  const groups = readIndex(readFileSync(join(docs, INDEX), "utf8"));
  const pages = groups.flatMap((group) => group.pages);
  const problems = [];

  for (const page of pages.filter((page) => !existsSync(join(docs, page.file)))) {
    problems.push(`${DOCS}/${INDEX}:${page.line}: ${page.file}: the index lists a page that does not exist`);
  }
  const listed = new Set(pages.map((page) => page.file));
  for (const file of markdownFilesIn(docs).filter((file) => file !== INDEX && !listed.has(file))) {
    problems.push(`${DOCS}/${file}: the index ${DOCS}/${INDEX} does not list this page`);
  }

  const slugs = new Map(pages.map((page) => [`${DOCS}/${page.file}`, page.slug]));
  const addressOf = (target) => {
    if (SCHEME.test(target) || target.startsWith("//") || target.startsWith("#")) {
      return { address: target };
    }
    const [, encoded, query, anchor] = /^([^?#]*)(\?[^#]*)?(#.*)?$/s.exec(target);
    let path;
    try {
      path = decodeURIComponent(encoded);
    } catch {
      return { problem: "not a valid address" };
    }
    // A target that starts with a slash is read from the repository root, as GitHub reads it.
    const resolved = posix.normalize(path.startsWith("/") ? `./${path}` : posix.join(DOCS, path)).replace(/\/$/, "");
    if (resolved === ".." || resolved.startsWith("../")) {
      return { problem: "outside the repository" };
    }
    if (resolved === DOCS || resolved === `${DOCS}/${INDEX}`) {
      // The landing page takes the place of the index and has none of its headings.
      return { address: `${base}/` };
    }
    if (slugs.has(resolved)) {
      return { address: `${base}/${slugs.get(resolved)}/${anchor ?? ""}` };
    }
    const entry = statSync(join(repositoryRoot, ...resolved.split("/")), { throwIfNoEntry: false });
    if (!entry) {
      return { problem: "no such file in the repository" };
    }
    if (resolved.startsWith(`${DOCS}/`)) {
      return { problem: `the site has no address for this file in ${DOCS}/` };
    }
    const place = resolved === "." ? "" : `/${resolved.split("/").map(encodeURIComponent).join("/")}`;
    return { address: `${repository}/${entry.isDirectory() ? "tree" : "blob"}/v${version}${place}${query ?? ""}${anchor ?? ""}` };
  };

  const rendered = [];
  for (const page of pages.filter((page) => existsSync(join(docs, page.file)))) {
    const source = `${DOCS}/${page.file}`;
    const markdown = rewriteLinks(readFileSync(join(docs, page.file), "utf8"), (target, line) => {
      const { address, problem } = addressOf(target);
      if (problem) {
        problems.push(`${source}:${line}: ${target}: ${problem}`);
      }
      return address ?? target;
    });
    const { title, body, problem } = splitTitle(markdown);
    if (problem) {
      problems.push(`${source}${problem}`);
      continue;
    }
    rendered.push([
      page.file,
      [
        "---",
        `# Generated from ${source} by scripts/docs-pages.mjs. Edit that file, not this one.`,
        `title: ${JSON.stringify(title)}`,
        `slug: ${JSON.stringify(page.slug)}`,
        `editUrl: ${JSON.stringify(`${repository}/edit/${EDIT_BRANCH}/${source}`)}`,
        "---",
        "",
        body,
      ].join("\n"),
    ]);
  }

  if (problems.length > 0) {
    throw new DocsProblems(problems);
  }
  rmSync(outputDirectory, { recursive: true, force: true });
  mkdirSync(outputDirectory, { recursive: true });
  for (const [file, content] of rendered) {
    writeFileSync(join(outputDirectory, file), content);
  }
  return groups;
}

/** Every Markdown file below a directory, as paths with forward slashes, sorted. */
function markdownFilesIn(directory) {
  return readdirSync(directory, { recursive: true })
    .map((path) => path.split(sep).join("/"))
    .filter((path) => path.toLowerCase().endsWith(".md"))
    .sort();
}

/**
 * Takes the title from the first heading of a page, which must be `# Title`,
 * and returns it with the text without that heading; or the problem, as the
 * rest of a line that starts with the page's path.
 */
function splitTitle(markdown) {
  const lines = markdown.split("\n");
  const fenced = fencedLines(lines);
  const index = lines.findIndex((line, at) => !fenced[at] && /^ {0,3}#{1,6}[ \t]/.test(line));
  if (index === -1) {
    return { problem: ": the page has no heading to take its title from" };
  }
  const heading = /^ {0,3}#[ \t]+(.*?)(?:[ \t]+#+)?[ \t]*\r?$/.exec(lines[index]);
  if (!heading) {
    return { problem: `:${index + 1}: the first heading of a page is its title, as \`# Title\`` };
  }
  const followedByBlank = index + 1 < lines.length && lines[index + 1].trim() === "";
  lines.splice(index, followedByBlank ? 2 : 1);
  return { title: plainText(heading[1]), body: lines.join("\n") };
}

// ---------------------------------------------------------------------------
// Command line
// ---------------------------------------------------------------------------

function main(argv) {
  try {
    const { values } = parseArgs({ args: argv, options: { root: { type: "string" }, out: { type: "string" } } });
    const website = join(import.meta.dirname, "..");
    const groups = generate({
      repositoryRoot: values.root ?? join(website, ".."),
      outputDirectory: values.out ?? join(website, "src", "content", "docs", "generated"),
      base,
      repository,
      version,
    });
    const count = groups.reduce((sum, group) => sum + group.pages.length, 0);
    console.log(`docs-pages: ${count} page${count === 1 ? "" : "s"} generated from ${DOCS}/.`);
    return 0;
  } catch (error) {
    if (error instanceof DocsProblems) {
      for (const problem of error.problems) {
        console.error(problem);
      }
      const count = error.problems.length;
      console.error(`docs-pages: ${count} problem${count === 1 ? "" : "s"}; no page was generated.`);
      return 1;
    }
    console.error(`docs-pages: ${error.message}`);
    console.error(USAGE);
    return 2;
  }
}

// Run as a program, not when the tests or the site's configuration import the functions.
const isProgram = import.meta.main ?? (process.argv[1] !== undefined && realpathSync(process.argv[1]) === import.meta.filename);
if (isProgram) {
  process.exitCode = main(process.argv.slice(2));
}
