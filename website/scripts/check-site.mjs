// Checks the built site: what `npm run build` left in dist/.
//
//   - The build holds the landing page, the page for an address that does not
//     exist, and one page for each page that the index docs/README.md lists.
//   - Every link to the site resolves: a page address ends with a slash and
//     has its page, a file is there, and an anchor (`#part`) is the id of an
//     element of the page it points into. An address of the site starts with
//     the base path; one without it would leave the site.
//   - No page loads anything from another host: no script, style sheet, font,
//     image or other resource. A link that a reader follows may lead anywhere
//     and is not fetched.
//   - The links to the site in the repository's own Markdown (the files at
//     the repository root and the index of docs/) resolve in the same way;
//     the link check of the repository leaves addresses with a scheme alone.
//     The changelog is left out: it records what was, and is not rewritten
//     when a page moves.
//
// It reads the pages and the style sheets. It does not read what a script
// loads while it runs.
//
// Usage: node scripts/check-site.mjs [--dist <dir>] [--root <dir>]
//
//   --dist <dir>  check this build instead of dist/ beside this script
//   --root <dir>  read the index and the Markdown files of this directory
//                 instead of the repository that holds this script
//
// Prints one line per problem, `page: link: reason`, and one summary line.
// Exit status: 0 when the build is sound, 1 when there is a problem, 2 when
// the check could not run, as without a build.

import { readdirSync, readFileSync, realpathSync, statSync } from "node:fs";
import { join, sep } from "node:path";
import { parseArgs } from "node:util";

import { base, origin } from "../site.mjs";
import { readIndex } from "./docs-pages.mjs";

const USAGE = "Usage: node scripts/check-site.mjs [--dist <dir>] [--root <dir>]";

// A comment, a script or style element with its content, or the start tag of any other element.
const TAG = /<!--[\s\S]*?-->|<(script|style)\b((?:[^>"']|"[^"]*"|'[^']*')*)>([\s\S]*?)<\/\1\s*>|<([a-z][^\s/>]*)((?:[^>"']|"[^"]*"|'[^']*')*)>/gi;
const ATTRIBUTE = /([^\s"'<>/=]+)(?:\s*=\s*(?:"([^"]*)"|'([^']*)'|([^\s"'=<>`]+)))?/g;
// A <link> of these kinds names an address and makes the browser fetch nothing; every other kind loads a resource.
// The canonical address of the page for "not found" is one that does not exist, so these are left alone.
const LINKS_THAT_LOAD_NOTHING = new Set(["canonical", "alternate", "sitemap", "prev", "next", "author", "license", "help"]);
const ENTITIES = { amp: "&", lt: "<", gt: ">", quot: '"', apos: "'" };

function decodeEntities(text) {
  return text.replace(/&(?:#(\d+)|#x([0-9a-f]+)|([a-z]+));/gi, (entity, decimal, hex, name) => {
    if (decimal || hex) {
      return String.fromCodePoint(decimal ? Number(decimal) : parseInt(hex, 16));
    }
    return ENTITIES[name.toLowerCase()] ?? entity;
  });
}

/** What a style sheet loads: the targets of `url(...)` and `@import`, without data and references within the document. */
export function styleReferences(css) {
  const pattern = /@import\s+(?:url\(\s*)?(?:"([^"]*)"|'([^']*)'|([^)\s;]+))|url\(\s*(?:"([^"]*)"|'([^']*)'|([^)\s]*))\s*\)/g;
  return [...css.matchAll(pattern)]
    .map((match) => match.slice(1).find((target) => target !== undefined))
    .filter((target) => target !== "" && !target.startsWith("#") && !/^data:/i.test(target));
}

/**
 * Reads a page: the ids that an anchor can point to, and its references in the
 * order of the text, each as { target, loads }. `loads` names the element that
 * makes the browser fetch the target; a link that a reader follows has none.
 */
export function referencesOf(html) {
  const ids = new Set();
  const references = [];
  const loadedBy = (element, target) => references.push({ target, loads: `${/^[aeio]/.test(element) ? "an" : "a"} <${element}>` });

  for (const [, raw, rawAttributes, content, other, otherAttributes] of html.matchAll(TAG)) {
    const element = (raw ?? other)?.toLowerCase();
    if (element === undefined) {
      continue; // a comment
    }
    const attributes = [...(rawAttributes ?? otherAttributes).matchAll(ATTRIBUTE)].map(([, name, double, single, bare]) => [
      name.toLowerCase(),
      decodeEntities(double ?? single ?? bare ?? ""),
    ]);
    const rel = attributes.find(([name]) => name === "rel")?.[1] ?? "";
    for (const [name, value] of attributes) {
      if (name === "id" || (name === "name" && element === "a")) {
        ids.add(value);
      } else if (name === "href" && (element === "a" || element === "area")) {
        references.push({ target: value });
      } else if (name === "href" && element === "link") {
        if (!rel.toLowerCase().split(/\s+/).every((kind) => LINKS_THAT_LOAD_NOTHING.has(kind))) {
          references.push({ target: value, loads: `a <link rel="${rel}">` });
        }
      } else if (["href", "xlink:href", "src", "poster"].includes(name) || (name === "data" && element === "object")) {
        loadedBy(element, value);
      } else if (name === "srcset") {
        for (const candidate of value.split(",")) {
          loadedBy(element, candidate.trim().split(/\s+/)[0]);
        }
      } else if (name === "ping") {
        // A link with `ping` tells these addresses that it was followed.
        for (const address of value.split(/\s+/)) {
          loadedBy(element, address);
        }
      } else if (name === "style") {
        for (const target of styleReferences(value)) {
          references.push({ target, loads: "a style attribute" });
        }
      }
    }
    if (element === "style") {
      for (const target of styleReferences(content)) {
        loadedBy(element, target);
      }
    }
  }
  return { ids, references: references.filter(({ target }) => target !== "") };
}

/** The addresses of the site in a text, such as a README: every address that starts with the site's own. */
function siteLinksIn(text, site) {
  const escaped = site.replace(/[\\^$.*+?()[\]{}|]/g, "\\$&");
  return [...text.matchAll(new RegExp(`${escaped}(?![\\w-])[^\\s"'<>)\\]]*`, "g"))].map(([address]) => address.replace(/[.,;:!?]+$/, ""));
}

/**
 * Checks the build in `directory` of a site served at `origin` + `base`.
 * `pages` holds the addresses of the pages the build must hold, as the index
 * names them; `linking` the texts outside the site that link to it, as
 * { name, text }. Returns the problems as { page, target, reason }.
 */
export function checkSite({ directory, origin, base, pages, linking = [] }) {
  const files = new Set(
    readdirSync(directory, { recursive: true })
      .filter((path) => statSync(join(directory, path)).isFile())
      .map((path) => path.split(sep).join("/")),
  );
  const read = (file) => readFileSync(join(directory, ...file.split("/")), "utf8");
  const pagesRead = new Map();
  const pageOf = (file) => {
    if (!pagesRead.has(file)) {
      pagesRead.set(file, referencesOf(read(file)));
    }
    return pagesRead.get(file);
  };
  const addressOf = (file) => `${origin}${base}/${file.replace(/(^|\/)index\.html$/, "$1")}`;
  const problems = [];

  const expected = [
    ["index.html", "the landing page"],
    ["404.html", "the page for an address that does not exist"],
    ...pages.map((page) => [`${page}/index.html`, `the page of docs/${page}.md`]),
  ];
  for (const [page, target] of expected.filter(([file]) => !files.has(file))) {
    problems.push({ page, target, reason: "the build does not hold it" });
  }

  /** Why a reference from the address `from` does not hold, or null when it does. */
  const reasonAgainst = (from, { target, loads }) => {
    let url;
    let path;
    let id;
    try {
      url = new URL(target, from);
      path = decodeURIComponent(url.pathname);
      id = decodeURIComponent(url.hash.slice(1));
    } catch {
      return "not a valid address";
    }
    if (url.protocol !== "http:" && url.protocol !== "https:") {
      return null; // mailto:, data: and the like reach no other host
    }
    if (url.origin !== origin) {
      return loads ? `${loads} loads from another host` : null;
    }
    if (path === base) {
      return "the address of a page ends with a slash";
    }
    if (!path.startsWith(`${base}/`)) {
      return `outside the site, whose addresses start with ${base}/`;
    }
    let file = path.slice(base.length + 1);
    if (file === "" || file.endsWith("/")) {
      file += "index.html";
      if (!files.has(file)) {
        return "no such page";
      }
    } else if (!files.has(file)) {
      return files.has(`${file}/index.html`) ? "the address of a page ends with a slash" : "no such file";
    }
    if (id !== "" && file.endsWith(".html") && !pageOf(file).ids.has(id)) {
      return `no element with the id \`${id}\` on ${file}`;
    }
    return null;
  };
  const follow = (page, from, reference) => {
    const reason = reasonAgainst(from, reference);
    if (reason !== null) {
      problems.push({ page, target: reference.target, reason });
    }
  };

  const sorted = [...files].sort();
  for (const file of sorted.filter((file) => file.endsWith(".html"))) {
    for (const reference of pageOf(file).references) {
      follow(file, addressOf(file), reference);
    }
  }
  for (const file of sorted.filter((file) => file.endsWith(".css"))) {
    for (const target of styleReferences(read(file))) {
      follow(file, addressOf(file), { target, loads: "the style sheet" });
    }
  }
  for (const { name, text } of linking) {
    for (const target of siteLinksIn(text, `${origin}${base}`)) {
      follow(name, target, { target });
    }
  }
  return problems;
}

/** The Markdown files at the root of a repository, without its changelog, and the index of its docs/, as { name, text }. */
function linkingFilesOf(root) {
  const names = readdirSync(root)
    .filter((name) => name.toLowerCase().endsWith(".md") && name !== "CHANGELOG.md" && statSync(join(root, name)).isFile())
    .sort();
  return [...names, "docs/README.md"].map((name) => ({ name, text: readFileSync(join(root, ...name.split("/")), "utf8") }));
}

function main(argv) {
  try {
    const { values } = parseArgs({ args: argv, options: { dist: { type: "string" }, root: { type: "string" } } });
    const website = join(import.meta.dirname, "..");
    const directory = values.dist ?? join(website, "dist");
    const root = values.root ?? join(website, "..");
    if (!statSync(directory, { throwIfNoEntry: false })?.isDirectory()) {
      throw new Error(`there is no build in ${directory}; run \`npm run build\` first`);
    }
    const pages = readIndex(readFileSync(join(root, "docs", "README.md"), "utf8")).flatMap((group) => group.pages.map((page) => page.slug));
    const linking = linkingFilesOf(root);
    const problems = checkSite({ directory, origin, base, pages, linking });
    for (const { page, target, reason } of problems) {
      console.log(`${page}: ${target}: ${reason}`);
    }
    const built = readdirSync(directory, { recursive: true }).map(String);
    const counted = (count, one, many) => `${count} ${count === 1 ? one : many}`;
    console.log(
      `check-site: ${problems.length === 0 ? "no problem" : counted(problems.length, "problem", "problems")} in ` +
        `${counted(built.filter((path) => path.endsWith(".html")).length, "page", "pages")}, ` +
        `${counted(built.filter((path) => path.endsWith(".css")).length, "style sheet", "style sheets")} and ` +
        `${counted(linking.length, "file", "files")} of the repository.`,
    );
    return problems.length === 0 ? 0 : 1;
  } catch (error) {
    console.error(`check-site: ${error.message}`);
    console.error(USAGE);
    return 2;
  }
}

// Run as a program, not when the tests import the functions.
const isProgram = import.meta.main ?? (process.argv[1] !== undefined && realpathSync(process.argv[1]) === import.meta.filename);
if (isProgram) {
  process.exitCode = main(process.argv.slice(2));
}
