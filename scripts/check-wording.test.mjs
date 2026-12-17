// Tests of scripts/check-wording.mjs. Run them from the repository root with:
// node --test "scripts/*.test.mjs"

import assert from "node:assert/strict";
import { execFileSync, spawnSync } from "node:child_process";
import { mkdirSync, mkdtempSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { dirname, join } from "node:path";
import { after, describe, test } from "node:test";

import { findPronouns, findWording } from "./check-wording.mjs";

const SCRIPT = join(import.meta.dirname, "check-wording.mjs");

describe("findWording", () => {
  test("finds each refused wording with its line", () => {
    const text = "CretFlow runs flows.\nA tool for a freelance developer.\n\nAsk the consultant.\nIt runs personal automations.\n";
    assert.deepEqual(findWording(text), [
      { line: 2, found: "freelance" },
      { line: 4, found: "consultant" },
      { line: 5, found: "personal automation" },
    ]);
  });

  test("finds them in any spelling of upper and lower case", () => {
    assert.deepEqual(findWording("Freelance\nFREELANCER\nfreeLance"), [
      { line: 1, found: "Freelance" },
      { line: 2, found: "FREELANCE" },
      { line: 3, found: "freeLance" },
    ]);
    assert.deepEqual(findWording("Consultant\nCONSULTANTS\nconSultant"), [
      { line: 1, found: "Consultant" },
      { line: 2, found: "CONSULTANT" },
      { line: 3, found: "conSultant" },
    ]);
    assert.deepEqual(findWording("Personal automations\nPERSONAL AUTOMATION\npersonal Automation"), [
      { line: 1, found: "Personal automation" },
      { line: 2, found: "PERSONAL AUTOMATION" },
      { line: 3, found: "personal Automation" },
    ]);
  });

  test("finds the two words where a paragraph wraps between them, at the line of the first", () => {
    assert.deepEqual(findWording("CretFlow runs personal\n  automations between systems."), [
      { line: 1, found: "personal automation" },
    ]);
  });

  test("finds every place on one line, in the order of the text", () => {
    assert.deepEqual(findWording("a consultant, freelance, and another consultant"), [
      { line: 1, found: "consultant" },
      { line: 1, found: "freelance" },
      { line: 1, found: "consultant" },
    ]);
  });

  test("leaves the words alone that only resemble them", () => {
    const text = [
      "Google's user type Personal and personal data stay as they are.",
      "A personal account on GitHub. Automation you run yourself.",
      "The personal appointments of an automation are consulted freely.",
    ].join("\n");
    assert.deepEqual(findWording(text), []);
  });
});

describe("findPronouns", () => {
  test("finds a person named as he or she in a comment, with its line", () => {
    const text = [
      "// Everything the owner enters about his app registration.",
      "const label = connection.label; // until he types one",
      "/* An appointment the owner organized",
      "   himself. She, her, hers and herself as well. */",
    ].join("\n");
    assert.deepEqual(findPronouns(text), [
      { line: 1, found: "his" },
      { line: 2, found: "he" },
      { line: 4, found: "himself" },
      { line: 4, found: "She" },
      { line: 4, found: "her" },
      { line: 4, found: "hers" },
      { line: 4, found: "herself" },
    ]);
  });

  test("leaves code and words that only contain them alone", () => {
    const text = [
      "const his = 1; const label = 'he';",
      "// The owner chooses; they see the other history here, in the shell.",
      "/* Their own theme and others' hereafter. */",
    ].join("\n");
    assert.deepEqual(findPronouns(text), []);
  });
});

describe("the program", () => {
  const repo = mkdtempSync(join(tmpdir(), "check-wording-"));
  after(() => rmSync(repo, { recursive: true, force: true }));

  const write = (path, content) => {
    mkdirSync(dirname(join(repo, path)), { recursive: true });
    writeFileSync(join(repo, path), content);
    execFileSync("git", ["-C", repo, "add", path]);
  };
  const run = (...args) => spawnSync(process.execPath, [SCRIPT, "--root", repo, ...args], { encoding: "utf8" });

  execFileSync("git", ["-C", repo, "init", "--quiet"]);

  test("passes on files without the wording", () => {
    write("README.md", "# CretFlow\n\nSelf-hosted automation between the systems you work in.\n");
    write("docs/guide.md", "# Guide\n\nThe user type Personal is Google's own term.\n");
    const result = run();
    assert.equal(result.status, 0, result.stdout + result.stderr);
    assert.match(result.stdout, /^check-wording: no refused wording in 2 files\.$/m);
  });

  test("fails and names the file and the line of each pattern", () => {
    write("README.md", "# CretFlow\n\nFor the Freelance developer.\n");
    write("docs/guide.md", "# Guide\n\n\nAsk a CONSULTANT.\n");
    write("src/app.txt", "one\ntwo\nthree\nfour\nIt runs Personal\nAutomations.\n");
    const result = run();
    assert.equal(result.status, 1);
    assert.match(result.stdout, /^README\.md:3: "Freelance" is wording that REQ-082 refuses$/m);
    assert.match(result.stdout, /^docs\/guide\.md:4: "CONSULTANT" is wording that REQ-082 refuses$/m);
    assert.match(result.stdout, /^src\/app\.txt:5: "Personal Automation" is wording that REQ-082 refuses$/m);
    assert.match(result.stdout, /^check-wording: 3 places with refused wording in 3 files; .*$/m);
  });

  test("an untracked file does not count", () => {
    write("README.md", "# CretFlow\n");
    write("docs/guide.md", "# Guide\n");
    write("src/app.txt", "one\n");
    writeFileSync(join(repo, "notes.txt"), "a freelance consultant\n");
    assert.equal(run().status, 0);
  });

  test("the check and its tests may name the wording", () => {
    write("scripts/check-wording.mjs", "// refuses freelance, consultant and personal automation\n");
    write("scripts/check-wording.test.mjs", "// a freelance consultant\n");
    write("scripts/other.mjs", "// neither\n");
    const result = run();
    assert.equal(result.status, 0, result.stdout);
  });

  test("another file with the same name in another directory is checked", () => {
    write("website/scripts/check-wording.mjs", "// a consultant\n");
    const result = run();
    assert.equal(result.status, 1);
    assert.match(result.stdout, /^website\/scripts\/check-wording\.mjs:1: "consultant" is wording that REQ-082 refuses$/m);
    write("website/scripts/check-wording.mjs", "// nothing\n");
  });

  test("fails on a comment of a source file that names a person as he, and names the file and the line", () => {
    write("src/Contoso/Connection.cs", "namespace Contoso;\n\n// The owner enters his app registration.\npublic sealed class Connection;\n");
    write("src/web/app.ts", "const his = 'he'; // the label they type\n");
    write("docs/note.md", "A page that quotes his words is not a comment of the code.\n");
    const result = run();
    assert.equal(result.status, 1);
    assert.match(result.stdout, /^src\/Contoso\/Connection\.cs:3: "his" in a comment names a person as he or she; .*$/m);
    assert.doesNotMatch(result.stdout, /app\.ts|note\.md/);
    write("src/Contoso/Connection.cs", "namespace Contoso;\n\n// The owner enters their app registration.\npublic sealed class Connection;\n");
    assert.equal(run().status, 0, run().stdout);
  });

  test("a binary file is not read as text", () => {
    writeFileSync(join(repo, "image.png"), Buffer.concat([Buffer.from([0x89, 0x50, 0x4e, 0x47, 0, 0]), Buffer.from("freelance")]));
    execFileSync("git", ["-C", repo, "add", "image.png"]);
    assert.equal(run().status, 0);
  });

  test("fails with status 2 when the directory is not a repository", () => {
    const empty = mkdtempSync(join(tmpdir(), "check-wording-empty-"));
    try {
      const result = run("--root", empty);
      assert.equal(result.status, 2);
      assert.match(result.stderr, /Usage/);
    } finally {
      rmSync(empty, { recursive: true, force: true });
    }
  });

  test("fails with status 2 when the repository tracks no file, instead of passing on nothing", () => {
    const untracked = mkdtempSync(join(tmpdir(), "check-wording-untracked-"));
    try {
      execFileSync("git", ["-C", untracked, "init", "--quiet"]);
      writeFileSync(join(untracked, "notes.txt"), "a freelance consultant\n");
      const result = run("--root", untracked);
      assert.equal(result.status, 2, result.stdout + result.stderr);
      assert.match(result.stderr, /^check-wording: .* tracks no file/m);
    } finally {
      rmSync(untracked, { recursive: true, force: true });
    }
  });
});
