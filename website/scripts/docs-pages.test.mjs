// Tests of scripts/docs-pages.mjs. Run them from website/ with: npm test

import assert from "node:assert/strict";
import { spawnSync } from "node:child_process";
import { existsSync, mkdirSync, mkdtempSync, readdirSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { dirname, join } from "node:path";
import { afterEach, describe, test } from "node:test";

import { DocsProblems, generate, readIndex, rewriteLinks, sidebar } from "./docs-pages.mjs";

const SCRIPT = join(import.meta.dirname, "docs-pages.mjs");

const SITE = { base: "/CretFlow", repository: "https://git.example.com/contoso/cretflow", version: "1.2.3" };

const INDEX = [
  "# Documentation",
  "",
  "These pages describe the product.",
  "",
  "## Run it",
  "",
  "- [Installation](installation.md): start it with one command and",
  "  create the first account.",
  "- [Backup and restore](backup-and-restore.md): what is kept.",
  "",
  "## Use it",
  "",
  "- [The `mirror` flow](mirror.md): what it shows.",
  "",
].join("\n");

const directories = [];
afterEach(() => {
  for (const directory of directories.splice(0)) {
    rmSync(directory, { recursive: true, force: true });
  }
});

/** A repository in a temporary directory with the given files, and an output directory outside it. */
function repositoryWith(files) {
  const root = mkdtempSync(join(tmpdir(), "docs-pages-"));
  directories.push(root);
  for (const [path, content] of Object.entries({ "docs/README.md": INDEX, ...files })) {
    mkdirSync(dirname(join(root, "repo", path)), { recursive: true });
    writeFileSync(join(root, "repo", path), content);
  }
  return { repositoryRoot: join(root, "repo"), outputDirectory: join(root, "out", "generated") };
}

const PAGES = {
  "docs/installation.md": "# Installation\n\nStart it.\n\n## First start\n\nRead the code.\n",
  "docs/backup-and-restore.md": "# Backup and restore\n\nCopy the directory.\n",
  "docs/mirror.md": "# The `mirror` flow\n\nIt mirrors.\n",
};

function problemsOf(action) {
  try {
    action();
  } catch (error) {
    assert.ok(error instanceof DocsProblems, `expected DocsProblems, got ${error.stack}`);
    return error.problems;
  }
  return assert.fail("expected the generation to fail");
}

describe("readIndex", () => {
  test("reads the groups, their order and the names of the pages", () => {
    assert.deepEqual(readIndex(INDEX), [
      {
        label: "Run it",
        pages: [
          { label: "Installation", file: "installation.md", slug: "installation", line: 7 },
          { label: "Backup and restore", file: "backup-and-restore.md", slug: "backup-and-restore", line: 9 },
        ],
      },
      { label: "Use it", pages: [{ label: "The mirror flow", file: "mirror.md", slug: "mirror", line: 13 }] },
    ]);
  });

  test("gives the sidebar the same groups, order and names", () => {
    assert.deepEqual(sidebar(readIndex(INDEX)), [
      {
        label: "Run it",
        items: [
          { label: "Installation", slug: "installation" },
          { label: "Backup and restore", slug: "backup-and-restore" },
        ],
      },
      { label: "Use it", items: [{ label: "The mirror flow", slug: "mirror" }] },
    ]);
  });

  test("ignores list items inside a code block and indented under an entry", () => {
    const index = "## Run it\n\n- [Installation](installation.md): start.\n  - a remark\n\n```\n- [Not a page](other.md)\n```\n";
    assert.deepEqual(readIndex(index), [
      { label: "Run it", pages: [{ label: "Installation", file: "installation.md", slug: "installation", line: 3 }] },
    ]);
  });

  test("refuses an entry outside a group", () => {
    assert.deepEqual(problemsOf(() => readIndex("# Docs\n\n- [Installation](installation.md)\n\n## Run it\n\n- [Mirror](mirror.md)\n")), [
      "docs/README.md:3: an entry of the index stands under a `##` group",
    ]);
  });

  test("refuses an entry that does not start with a link to a page of docs/", () => {
    const index = [
      "## Run it",
      "",
      "- Installation: see [the page](installation.md).",
      "- [Elsewhere](https://example.com/guide.md): another site.",
      "- [Nested](guides/nested.md): in a directory.",
      "- [Part](installation.md#first-start): a part of a page.",
      "- [Text](notes.txt): not Markdown.",
      "- [Index](README.md): the index itself.",
      "- [Shouting](Installation.md): capitals.",
    ].join("\n");
    assert.deepEqual(problemsOf(() => readIndex(index)), [
      "docs/README.md:3: an entry of the index starts with a link to its page, as `- [Name](page.md)`",
      "docs/README.md:4: https://example.com/guide.md: an entry of the index links to a page directly in docs/, named in lower-case letters, digits and dashes",
      "docs/README.md:5: guides/nested.md: an entry of the index links to a page directly in docs/, named in lower-case letters, digits and dashes",
      "docs/README.md:6: installation.md#first-start: an entry of the index links to a page directly in docs/, named in lower-case letters, digits and dashes",
      "docs/README.md:7: notes.txt: an entry of the index links to a page directly in docs/, named in lower-case letters, digits and dashes",
      "docs/README.md:8: README.md: an entry of the index links to a page directly in docs/, named in lower-case letters, digits and dashes",
      "docs/README.md:9: Installation.md: an entry of the index links to a page directly in docs/, named in lower-case letters, digits and dashes",
    ]);
  });

  test("refuses a page listed twice and an address the site keeps for itself", () => {
    const index = "## Run it\n\n- [Installation](installation.md)\n- [Again](installation.md)\n- [Home](index.md)\n- [Lost](404.md)\n";
    assert.deepEqual(problemsOf(() => readIndex(index)), [
      "docs/README.md:4: installation.md: the index lists this page twice",
      "docs/README.md:5: index.md: the site keeps this address for its own page",
      "docs/README.md:6: 404.md: the site keeps this address for its own page",
    ]);
  });

  test("refuses an index without a page", () => {
    assert.deepEqual(problemsOf(() => readIndex("# Docs\n\n## Run it\n\nNothing yet.\n")), ["docs/README.md: the index lists no page"]);
  });
});

describe("rewriteLinks", () => {
  const mark = (markdown) => rewriteLinks(markdown, (target) => `mapped:${encodeURI(target)}`);

  test("maps the target of an inline link and keeps its text and title", () => {
    assert.equal(mark('See [the guide](guide.md) and [more](more.md "More to read").'), 'See [the guide](mapped:guide.md) and [more](mapped:more.md "More to read").');
  });

  test("maps a link whose text breaks over two lines", () => {
    assert.equal(mark("Put [the compose\n   file](../compose.yaml) there."), "Put [the compose\n   file](mapped:../compose.yaml) there.");
  });

  test("maps a link whose text holds code, brackets or an escaped bracket", () => {
    assert.equal(mark("[`compose.yaml`](../compose.yaml)"), "[`compose.yaml`](mapped:../compose.yaml)");
    assert.equal(mark("[a [nested] name](a.md)"), "[a [nested] name](mapped:a.md)");
    assert.equal(mark("[a \\] name](a.md)"), "[a \\] name](mapped:a.md)");
    assert.equal(mark("[a `]` tick](a.md)"), "[a `]` tick](mapped:a.md)");
  });

  test("maps an image, also inside the text of a link", () => {
    assert.equal(mark("![The mark](mark.svg)"), "![The mark](mapped:mark.svg)");
    assert.equal(mark("[![The mark](mark.svg)](home.md)"), "[![The mark](mapped:mark.svg)](mapped:home.md)");
  });

  test("maps a target in angle brackets and a target with parentheses", () => {
    assert.equal(mark("[spaced](<my file.md>)"), "[spaced](mapped:my%20file.md)");
    assert.equal(mark("[odd](a(b).md)"), "[odd](mapped:a(b).md)");
  });

  test("maps the target of a reference definition, and leaves a footnote alone", () => {
    assert.equal(mark('See [the guide][guide].\n\n[guide]: guide.md "The guide"\n'), 'See [the guide][guide].\n\n[guide]: mapped:guide.md "The guide"\n');
    assert.equal(mark("A note.[^1]\n\n[^1]: The note itself.\n"), "A note.[^1]\n\n[^1]: The note itself.\n");
  });

  test("tells the mapper the line of each target", () => {
    const lines = [];
    rewriteLinks("[a](a.md)\n\nText [b\nb](b.md) and\n[c](c.md).\n\n[d]: d.md\n", (target, line) => {
      lines.push(`${target}:${line}`);
      return target;
    });
    assert.deepEqual(lines, ["a.md:1", "b.md:4", "c.md:5", "d.md:7"]);
  });

  test("leaves a link inside inline code as it is", () => {
    assert.equal(mark("Write `[text](page.md)` for a link, or ``[a `tick`](b.md)``."), "Write `[text](page.md)` for a link, or ``[a `tick`](b.md)``.");
    assert.equal(mark("A code span that\nwraps: `[text](page.md)\nmore` and [real](real.md)."), "A code span that\nwraps: `[text](page.md)\nmore` and [real](mapped:real.md).");
  });

  test("leaves a fenced code block as it is, also inside a list", () => {
    const markdown = [
      "1. Download [the file](file.md):",
      "",
      "   ```sh",
      "   curl [not a link](a.md)",
      "   ```",
      "",
      "~~~",
      "[still code](b.md)",
      "```",
      "[and this](c.md)",
      "~~~",
      "",
      "After [the block](after.md).",
    ].join("\n");
    assert.equal(mark(markdown), markdown.replace("(file.md)", "(mapped:file.md)").replace("(after.md)", "(mapped:after.md)"));
  });

  test("reads a fence that never closes as code to the end", () => {
    assert.equal(mark("Before [x](a.md).\n\n```\n[y](b.md)\n"), "Before [x](mapped:a.md).\n\n```\n[y](b.md)\n");
  });

  test("leaves what only looks like a link as it is", () => {
    for (const markdown of ["No link: [x] (y.md).", "An open [a](b.md", "[empty]() and [ref][label] and [shortcut]", "\\[not a link](a.md)", "[a]: \n"]) {
      assert.equal(mark(markdown), markdown);
    }
  });

  test("does not pair a tick with one in another paragraph", () => {
    assert.equal(mark("A lone ` tick and [a](a.md).\n\nAnother ` tick and [b](b.md)."), "A lone ` tick and [a](mapped:a.md).\n\nAnother ` tick and [b](mapped:b.md).");
  });

  test("keeps the line endings of the text", () => {
    assert.equal(mark("[a](a.md)\r\n\r\n[b](b.md)\r\n"), "[a](mapped:a.md)\r\n\r\n[b](mapped:b.md)\r\n");
  });
});

describe("generate", () => {
  test("takes the title from the first heading, which leaves the text, and names the source file", () => {
    const repository = repositoryWith(PAGES);

    generate({ ...repository, ...SITE });

    const page = readFileSync(join(repository.outputDirectory, "installation.md"), "utf8");
    assert.equal(
      page,
      [
        "---",
        "# Generated from docs/installation.md by scripts/docs-pages.mjs. Edit that file, not this one.",
        'title: "Installation"',
        'slug: "installation"',
        'editUrl: "https://git.example.com/contoso/cretflow/edit/main/docs/installation.md"',
        "---",
        "",
        "Start it.",
        "",
        "## First start",
        "",
        "Read the code.",
        "",
      ].join("\n"),
    );
    assert.match(readFileSync(join(repository.outputDirectory, "mirror.md"), "utf8"), /^title: "The mirror flow"$/m);
  });

  test("keeps the front matter whole whatever the title holds: a colon, quotation marks, a backslash, a hash", () => {
    const title = 'Setup: the "first" start, C# and a \\ in it: done';
    const repository = repositoryWith({ ...PAGES, "docs/installation.md": `# ${title.replace("\\", "\\\\")}\n\nStart it.\n` });

    generate({ ...repository, ...SITE });

    const lines = readFileSync(join(repository.outputDirectory, "installation.md"), "utf8").split("\n");
    assert.deepEqual(lines.slice(0, 6), [
      "---",
      "# Generated from docs/installation.md by scripts/docs-pages.mjs. Edit that file, not this one.",
      'title: "Setup: the \\"first\\" start, C# and a \\\\ in it: done"',
      'slug: "installation"',
      'editUrl: "https://git.example.com/contoso/cretflow/edit/main/docs/installation.md"',
      "---",
    ]);
    // A double-quoted scalar of YAML reads these escapes as JSON does.
    assert.equal(JSON.parse(lines[2].slice("title: ".length)), title);
  });

  test("writes one page for each entry of the index and returns the navigation", () => {
    const repository = repositoryWith(PAGES);

    const groups = generate({ ...repository, ...SITE });

    assert.deepEqual(readdirSync(repository.outputDirectory).sort(), ["backup-and-restore.md", "installation.md", "mirror.md"]);
    assert.deepEqual(sidebar(groups), sidebar(readIndex(INDEX)));
  });

  test("turns the links of a page into links of the site, to GitHub, or leaves them", () => {
    const repository = repositoryWith({
      ...PAGES,
      "compose.yaml": "services: {}\n",
      "src/app/main.txt": "main\n",
      "docs/installation.md": [
        "# Installation",
        "",
        "See [Backup and restore](backup-and-restore.md), [the first",
        "start](installation.md#first-start), [restoring](backup-and-restore.md#restore) and",
        "[this part](#first-start). Back to [the index](README.md) or [its part](README.md#run-it).",
        "Put [`compose.yaml`](../compose.yaml) of [the code](../src/app/) there; it sets",
        "[the service](../compose.yaml#L1) and is also [here](/compose.yaml) with [this page](/docs/mirror.md).",
        "Read [the releases](https://git.example.com/contoso/cretflow/releases), write to",
        "[us](mailto:alex@example.com) and see [the CDN](//cdn.example.com/x.js).",
        "",
        "```sh",
        "cat [x](backup-and-restore.md)",
        "```",
        "",
        "Inline `[y](backup-and-restore.md)` stays too.",
        "",
        "## First start",
        "",
      ].join("\n"),
    });

    generate({ ...repository, ...SITE });

    const body = readFileSync(join(repository.outputDirectory, "installation.md"), "utf8").split("---\n")[2];
    assert.equal(
      body,
      [
        "",
        "See [Backup and restore](/CretFlow/backup-and-restore/), [the first",
        "start](/CretFlow/installation/#first-start), [restoring](/CretFlow/backup-and-restore/#restore) and",
        "[this part](#first-start). Back to [the index](/CretFlow/) or [its part](/CretFlow/).",
        "Put [`compose.yaml`](https://git.example.com/contoso/cretflow/blob/v1.2.3/compose.yaml) of [the code](https://git.example.com/contoso/cretflow/tree/v1.2.3/src/app) there; it sets",
        "[the service](https://git.example.com/contoso/cretflow/blob/v1.2.3/compose.yaml#L1) and is also [here](https://git.example.com/contoso/cretflow/blob/v1.2.3/compose.yaml) with [this page](/CretFlow/mirror/).",
        "Read [the releases](https://git.example.com/contoso/cretflow/releases), write to",
        "[us](mailto:alex@example.com) and see [the CDN](//cdn.example.com/x.js).",
        "",
        "```sh",
        "cat [x](backup-and-restore.md)",
        "```",
        "",
        "Inline `[y](backup-and-restore.md)` stays too.",
        "",
        "## First start",
        "",
      ].join("\n"),
    );
  });

  test("fails, naming the file, for a page that the index does not list", () => {
    const repository = repositoryWith({ ...PAGES, "docs/upgrade.md": "# Upgrade\n", "docs/guides/deep.md": "# Deep\n", "docs/notes.txt": "not a page\n" });

    const problems = problemsOf(() => generate({ ...repository, ...SITE }));

    assert.deepEqual(problems, ["docs/guides/deep.md: the index docs/README.md does not list this page", "docs/upgrade.md: the index docs/README.md does not list this page"]);
    assert.equal(existsSync(repository.outputDirectory), false);
  });

  test("fails, naming the file, for an entry of the index without a file", () => {
    const { "docs/mirror.md": _, ...withoutMirror } = PAGES;
    const repository = repositoryWith(withoutMirror);

    const problems = problemsOf(() => generate({ ...repository, ...SITE }));

    assert.deepEqual(problems, ["docs/README.md:13: mirror.md: the index lists a page that does not exist"]);
  });

  test("fails for a page without a title of its own", () => {
    const repository = repositoryWith({
      ...PAGES,
      "docs/installation.md": "Some text first.\n\n## A section\n\n# Too late\n",
      "docs/mirror.md": "No heading at all.\n\n```\n# a comment in code\n```\n",
    });

    const problems = problemsOf(() => generate({ ...repository, ...SITE }));

    assert.deepEqual(problems, [
      "docs/installation.md:3: the first heading of a page is its title, as `# Title`",
      "docs/mirror.md: the page has no heading to take its title from",
    ]);
  });

  test("fails for a link it cannot give an address on the site or on GitHub", () => {
    const repository = repositoryWith({
      ...PAGES,
      "docs/images/mark.svg": "<svg/>",
      "docs/installation.md": [
        "# Installation",
        "",
        "See [a page that is gone](gone.md), ![the mark](images/mark.svg),",
        "[a file that is gone](../missing.yaml) and [outside](../../elsewhere.md).",
        "",
        "[later]: gone.md#part",
      ].join("\n"),
    });

    const problems = problemsOf(() => generate({ ...repository, ...SITE }));

    assert.deepEqual(problems, [
      "docs/installation.md:3: gone.md: no such file in the repository",
      "docs/installation.md:3: images/mark.svg: the site has no address for this file in docs/",
      "docs/installation.md:4: ../missing.yaml: no such file in the repository",
      "docs/installation.md:4: ../../elsewhere.md: outside the repository",
      "docs/installation.md:6: gone.md#part: no such file in the repository",
    ]);
  });

  test("replaces what an earlier run generated", () => {
    const repository = repositoryWith(PAGES);
    mkdirSync(repository.outputDirectory, { recursive: true });
    writeFileSync(join(repository.outputDirectory, "removed.md"), "---\ntitle: Removed\n---\n");

    generate({ ...repository, ...SITE });

    assert.deepEqual(readdirSync(repository.outputDirectory).sort(), ["backup-and-restore.md", "installation.md", "mirror.md"]);
  });

  test("keeps what an earlier run generated when it fails", () => {
    const repository = repositoryWith({ ...PAGES, "docs/upgrade.md": "# Upgrade\n" });
    mkdirSync(repository.outputDirectory, { recursive: true });
    writeFileSync(join(repository.outputDirectory, "installation.md"), "earlier\n");

    problemsOf(() => generate({ ...repository, ...SITE }));

    assert.equal(readFileSync(join(repository.outputDirectory, "installation.md"), "utf8"), "earlier\n");
  });
});

describe("the program", () => {
  const run = ({ repositoryRoot, outputDirectory }) => spawnSync(process.execPath, [SCRIPT, "--root", repositoryRoot, "--out", outputDirectory], { encoding: "utf8" });

  test("generates the pages and says how many", () => {
    const repository = repositoryWith(PAGES);

    const result = run(repository);

    assert.equal(result.status, 0, result.stdout + result.stderr);
    assert.match(result.stdout, /^docs-pages: 3 pages generated from docs\/\.$/m);
    assert.equal(readdirSync(repository.outputDirectory).length, 3);
  });

  test("fails with one line per problem", () => {
    const { "docs/mirror.md": _, ...withoutMirror } = PAGES;
    const repository = repositoryWith({ ...withoutMirror, "docs/upgrade.md": "# Upgrade\n" });

    const result = run(repository);

    assert.equal(result.status, 1);
    assert.match(result.stderr, /^docs\/README\.md:13: mirror\.md: the index lists a page that does not exist$/m);
    assert.match(result.stderr, /^docs\/upgrade\.md: the index docs\/README\.md does not list this page$/m);
    assert.match(result.stderr, /^docs-pages: 2 problems; no page was generated\.$/m);
  });

  test("fails with status 2 when the directory has no documentation", () => {
    const root = mkdtempSync(join(tmpdir(), "docs-pages-empty-"));
    directories.push(root);

    const result = run({ repositoryRoot: root, outputDirectory: join(root, "out") });

    assert.equal(result.status, 2);
    assert.match(result.stderr, /Usage/);
  });
});
