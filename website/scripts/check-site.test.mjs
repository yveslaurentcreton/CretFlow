// Tests of scripts/check-site.mjs. Run them from website/ with: npm test

import assert from "node:assert/strict";
import { spawnSync } from "node:child_process";
import { mkdirSync, mkdtempSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { dirname, join } from "node:path";
import { afterEach, describe, test } from "node:test";

import { base, origin } from "../site.mjs";
import { checkSite, referencesOf, styleReferences } from "./check-site.mjs";

const SCRIPT = join(import.meta.dirname, "check-site.mjs");
const SITE = { origin: "https://docs.example.com", base: "/CretFlow" };

const page = (body, head = "") => `<!DOCTYPE html><html lang="en"><head><meta charset="utf-8">${head}</head><body>${body}</body></html>`;

// A small site as a build leaves it: the landing page, the page for "not found", two pages, a style sheet and a font.
const BUILD = {
  "index.html": page('<h1 id="_top">Home</h1><a href="/CretFlow/installation/">Install</a> <a href="https://git.example.com/contoso/cretflow">GitHub</a>', '<link rel="stylesheet" href="/CretFlow/_astro/site.css"><link rel="icon" href="/CretFlow/favicon.svg"><link rel="canonical" href="https://docs.example.com/CretFlow/">'),
  "404.html": page('<h1 id="_top">Not found</h1><a href="/CretFlow/">Back</a>'),
  "installation/index.html": page('<h1 id="_top">Installation</h1><h2 id="start">Start</h2><a href="#start">Start</a> <a href="/CretFlow/mirror/#what-it-shows">Mirror</a> <a href="../mirror/">Mirror again</a> <a href="mailto:alex@example.com">Mail</a><img src="/CretFlow/_astro/mark.svg" alt=""><script type="module" src="/CretFlow/_astro/page.js"></script>'),
  "mirror/index.html": page('<h1 id="_top">Mirror</h1><h2 id="what-it-shows">What it shows</h2><a href="/CretFlow/installation/#start">Start</a>'),
  "_astro/site.css": '@font-face{font-family:Example;src:url(/CretFlow/_astro/example.woff2) format("woff2")}body{background:url("mark.svg")}',
  "_astro/example.woff2": "font",
  "_astro/mark.svg": "<svg xmlns='http://www.w3.org/2000/svg'/>",
  "_astro/page.js": "export {};",
  "favicon.svg": "<svg xmlns='http://www.w3.org/2000/svg'/>",
};
const PAGES = ["installation", "mirror"];

const directories = [];
afterEach(() => {
  for (const directory of directories.splice(0)) {
    rmSync(directory, { recursive: true, force: true });
  }
});

function write(root, files) {
  for (const [path, content] of Object.entries(files)) {
    mkdirSync(dirname(join(root, path)), { recursive: true });
    writeFileSync(join(root, path), content);
  }
}

/** A build in a temporary directory: the small site with the given files added or, when null, left out. */
function buildWith(files = {}) {
  const directory = mkdtempSync(join(tmpdir(), "check-site-"));
  directories.push(directory);
  write(directory, Object.fromEntries(Object.entries({ ...BUILD, ...files }).filter(([, content]) => content !== null)));
  return directory;
}

const check = (files, options = {}) => checkSite({ directory: buildWith(files), pages: PAGES, ...SITE, ...options }).map(({ page, target, reason }) => `${page}: ${target}: ${reason}`);

describe("referencesOf", () => {
  test("reads the ids, the links and what a page loads", () => {
    const html = page(
      '<h2 id="start">Start</h2><a name="old">x</a><a href="/CretFlow/a/?q=1&amp;r=2#p">A</a><img src=\'mark.svg\' srcset="a.png 1x, b.png 2x"><video poster=p.png></video><p style="background: url(bg.png)">t</p>',
      '<link rel="stylesheet" href="site.css"><link rel="canonical" href="https://docs.example.com/CretFlow/"><style>@import "more.css"; a{background:url(dot.svg)}</style><script src="page.js"></script>',
    );
    const { ids, references } = referencesOf(html);
    assert.deepEqual([...ids].sort(), ["old", "start"]);
    assert.deepEqual(
      references.map(({ target, loads }) => `${loads ?? "link"} ${target}`),
      [
        "a <link rel=\"stylesheet\"> site.css",
        "a <style> more.css",
        "a <style> dot.svg",
        "a <script> page.js",
        "link /CretFlow/a/?q=1&r=2#p",
        "an <img> mark.svg",
        "an <img> a.png",
        "an <img> b.png",
        "a <video> p.png",
        "a style attribute bg.png",
      ],
    );
  });

  test("reads the addresses that a link pings as something the page loads", () => {
    const html = page('<a href="/CretFlow/a/" ping="https://count.example.com/hit /CretFlow/hit">A</a>');
    assert.deepEqual(referencesOf(html).references, [
      { target: "/CretFlow/a/" },
      { target: "https://count.example.com/hit", loads: "an <a>" },
      { target: "/CretFlow/hit", loads: "an <a>" },
    ]);
  });

  test("reads tags whatever their letter case", () => {
    const html = '<HTML><BODY><A HREF="/CretFlow/a/" ID="top">A</A><SCRIPT>const a = \'<a href="/gone/">x</a>\';</SCRIPT><IMG SRC="mark.svg"></BODY></HTML>';
    const { ids, references } = referencesOf(html);
    assert.deepEqual([...ids], ["top"]);
    assert.deepEqual(references, [{ target: "/CretFlow/a/" }, { target: "mark.svg", loads: "an <img>" }]);
  });

  test("leaves a <link> alone that names an address and loads nothing", () => {
    const html = page("", '<link rel="canonical" href="https://docs.example.com/CretFlow/404/"><link rel="sitemap" href="/CretFlow/sitemap-index.xml"><link rel="alternate icon" href="/CretFlow/favicon.ico">');
    assert.deepEqual(referencesOf(html).references, [{ target: "/CretFlow/favicon.ico", loads: 'a <link rel="alternate icon">' }]);
  });

  test("reads no link from a comment, from a script or from code shown as text", () => {
    const html = page('<!-- <a href="/gone/">x</a> --><script>const a = \'<a href="/gone/">x</a>\';</script><pre><code>&lt;a href="/gone/"&gt;x&lt;/a&gt;</code></pre>');
    assert.deepEqual(referencesOf(html).references, []);
  });
});

describe("styleReferences", () => {
  test("reads what a style sheet loads, but no data and no reference within the document", () => {
    const css = '@import url("a.css");@import \'b.css\';.a{background:url( c.png )}.b{background:url(data:image/png;base64,AAAA)}.c{fill:url(#gradient)}';
    assert.deepEqual(styleReferences(css), ["a.css", "b.css", "c.png"]);
  });
});

describe("checkSite", () => {
  test("passes on a build whose links, anchors and files resolve", () => {
    assert.deepEqual(check(), []);
  });

  test("fails, naming the page and the link, for a link to a page that does not exist", () => {
    const problems = check({ "mirror/index.html": page('<h2 id="what-it-shows">x</h2><a href="/CretFlow/upgrade/">Upgrade</a> <a href="../gone/">Gone</a>') });
    assert.deepEqual(problems, ["mirror/index.html: /CretFlow/upgrade/: no such page", "mirror/index.html: ../gone/: no such page"]);
  });

  test("fails, naming the page and the link, for an anchor that does not exist", () => {
    const problems = check({ "mirror/index.html": page('<h2 id="what-it-shows">x</h2><a href="#nowhere">a</a> <a href="/CretFlow/installation/#stop">b</a> <a href="/CretFlow/#top">c</a>') });
    assert.deepEqual(problems, [
      "mirror/index.html: #nowhere: no element with the id `nowhere` on mirror/index.html",
      "mirror/index.html: /CretFlow/installation/#stop: no element with the id `stop` on installation/index.html",
      "mirror/index.html: /CretFlow/#top: no element with the id `top` on index.html",
    ]);
  });

  test("reads an anchor as the browser does, with its escapes", () => {
    const pageWithAnchor = page('<h2 id="what-it-shows">x</h2><h2 id="répertoire-1">y</h2><a href="#r%C3%A9pertoire-1">a</a> <a href="#">top</a>');
    assert.deepEqual(check({ "mirror/index.html": pageWithAnchor }), []);
  });

  test("fails, naming the page and the link, for a resource from another host", () => {
    const problems = check({
      "mirror/index.html": page(
        '<h2 id="what-it-shows">x</h2><img src="https://images.example.com/a.png" alt=""><img srcset="//images.example.com/b.png 2x" alt=""><script src="https://cdn.example.com/a.js"></script><p style="background:url(https://images.example.com/c.png)">t</p>',
        '<link rel="stylesheet" href="https://fonts.example.com/css"><link rel="preconnect" href="https://fonts.example.com"><style>@import "https://fonts.example.com/more.css";</style>',
      ),
      "_astro/site.css": "@font-face{font-family:Example;src:url(https://fonts.example.com/example.woff2)}",
    });
    assert.deepEqual(problems, [
      'mirror/index.html: https://fonts.example.com/css: a <link rel="stylesheet"> loads from another host',
      'mirror/index.html: https://fonts.example.com: a <link rel="preconnect"> loads from another host',
      "mirror/index.html: https://fonts.example.com/more.css: a <style> loads from another host",
      "mirror/index.html: https://images.example.com/a.png: an <img> loads from another host",
      "mirror/index.html: //images.example.com/b.png: an <img> loads from another host",
      "mirror/index.html: https://cdn.example.com/a.js: a <script> loads from another host",
      "mirror/index.html: https://images.example.com/c.png: a style attribute loads from another host",
      "_astro/site.css: https://fonts.example.com/example.woff2: the style sheet loads from another host",
    ]);
  });

  test("fails for a file of the site that a page loads and the build does not hold", () => {
    const problems = check({ "_astro/example.woff2": null, "_astro/page.js": null });
    assert.deepEqual(problems, ["installation/index.html: /CretFlow/_astro/page.js: no such file", "_astro/site.css: /CretFlow/_astro/example.woff2: no such file"]);
  });

  test("fails for an address outside the site's base path and for a page address without its slash", () => {
    const problems = check({ "mirror/index.html": page('<h2 id="what-it-shows">x</h2><a href="/installation/">a</a> <a href="/CretFlow/installation">b</a> <a href="/CretFlow">c</a>') });
    assert.deepEqual(problems, [
      "mirror/index.html: /installation/: outside the site, whose addresses start with /CretFlow/",
      "mirror/index.html: /CretFlow/installation: the address of a page ends with a slash",
      "mirror/index.html: /CretFlow: the address of a page ends with a slash",
    ]);
  });

  test("accepts a link to another site and the site's own full address", () => {
    const problems = check({
      "mirror/index.html": page('<h2 id="what-it-shows">x</h2><a href="https://git.example.com/contoso/cretflow/blob/v1.2.3/compose.yaml#L1">a</a> <a href="https://docs.example.com/CretFlow/installation/#start">b</a> <a href="https://docs.example.com/CretFlow/gone/">c</a>'),
    });
    assert.deepEqual(problems, ["mirror/index.html: https://docs.example.com/CretFlow/gone/: no such page"]);
  });

  test("fails when the build lacks the landing page, the page for not found or a page of the index", () => {
    const problems = check({ "index.html": null, "404.html": null, "mirror/index.html": null, "installation/index.html": page('<h2 id="start">Start</h2>') });
    assert.deepEqual(problems, [
      "index.html: the landing page: the build does not hold it",
      "404.html: the page for an address that does not exist: the build does not hold it",
      "mirror/index.html: the page of docs/mirror.md: the build does not hold it",
    ]);
  });

  test("checks the links to the site in the repository's own files", () => {
    const text =
      '<a href="https://docs.example.com/CretFlow/installation/">Install</a>\n\nRead [the mirror](https://docs.example.com/CretFlow/mirror/#what-it-shows), [the upgrade](https://docs.example.com/CretFlow/upgrade/)\n' +
      "and [the start](https://docs.example.com/CretFlow/installation/#begin). Elsewhere: https://docs.example.com/Other/x/, https://docs.example.com/CretFlowing/ and <https://docs.example.com/CretFlow/>.\n" +
      "The site is at https://docs.example.com/CretFlow/.\n";
    const problems = check({}, { linking: [{ name: "README.md", text }] });
    assert.deepEqual(problems, [
      "README.md: https://docs.example.com/CretFlow/upgrade/: no such page",
      "README.md: https://docs.example.com/CretFlow/installation/#begin: no element with the id `begin` on installation/index.html",
    ]);
  });
});

describe("the program", () => {
  // The program checks the site at its real address, so its build is the small site moved there.
  const moved = (text) => text.replaceAll(SITE.origin, origin).replaceAll(SITE.base, base);

  /** A repository with the index of two pages, a README and a build in website/dist. */
  function repositoryWith(build = {}, readme = "# Example\n") {
    const root = mkdtempSync(join(tmpdir(), "check-site-program-"));
    directories.push(root);
    write(root, {
      "README.md": moved(readme),
      "docs/README.md": "# Docs\n\n## Run it\n\n- [Installation](installation.md): start.\n- [Mirror](mirror.md): what it shows.\n",
    });
    const files = Object.entries({ ...BUILD, ...build }).filter(([, content]) => content !== null);
    write(join(root, "website", "dist"), Object.fromEntries(files.map(([path, content]) => [path, moved(content)])));
    return root;
  }
  const run = (root) => spawnSync(process.execPath, [SCRIPT, "--root", root, "--dist", join(root, "website", "dist")], { encoding: "utf8" });
  const lineOf = (text) => new RegExp(`^${moved(text).replace(/[\\^$.*+?()[\]{}|]/g, "\\$&")}$`, "m");

  test("passes on a sound build and says what it checked", () => {
    const result = run(repositoryWith());
    assert.equal(result.status, 0, result.stdout + result.stderr);
    assert.match(result.stdout, lineOf("check-site: no problem in 4 pages, 1 style sheet and 2 files of the repository."));
  });

  test("fails with one line per problem, with the page and the link", () => {
    const root = repositoryWith(
      { "mirror/index.html": null, "installation/index.html": page('<h2 id="start">Start</h2><a href="/CretFlow/mirror/">Mirror</a>') },
      "[Docs](https://docs.example.com/CretFlow/mirror/)\n",
    );
    const result = run(root);
    assert.equal(result.status, 1);
    assert.match(result.stdout, lineOf("mirror/index.html: the page of docs/mirror.md: the build does not hold it"));
    assert.match(result.stdout, lineOf("installation/index.html: /CretFlow/mirror/: no such page"));
    assert.match(result.stdout, lineOf("README.md: https://docs.example.com/CretFlow/mirror/: no such page"));
    assert.match(result.stdout, lineOf("check-site: 3 problems in 3 pages, 1 style sheet and 2 files of the repository."));
  });

  test("leaves the changelog alone, which records addresses as they were", () => {
    const root = repositoryWith();
    write(root, { "CHANGELOG.md": moved("* add [a page](https://docs.example.com/CretFlow/moved-since/)\n") });
    const result = run(root);
    assert.equal(result.status, 0, result.stdout + result.stderr);
    assert.match(result.stdout, lineOf("check-site: no problem in 4 pages, 1 style sheet and 2 files of the repository."));
  });

  test("fails with status 2 when there is no build", () => {
    const root = mkdtempSync(join(tmpdir(), "check-site-nothing-"));
    directories.push(root);
    const result = run(root);
    assert.equal(result.status, 2);
    assert.match(result.stderr, /Usage/);
  });
});
