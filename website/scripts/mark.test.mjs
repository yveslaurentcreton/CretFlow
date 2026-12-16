// The site's favicon is the mark of the product: the file of the frontend, byte for byte.
// Run from website/ with: npm test

import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { join } from "node:path";
import { test } from "node:test";

const ROOT = join(import.meta.dirname, "..", "..");

test("the favicon of the site is the favicon of the frontend", () => {
  const site = readFileSync(join(ROOT, "website", "public", "favicon.svg"));
  const frontend = readFileSync(join(ROOT, "src", "CretFlow.Web", "public", "favicon.svg"));
  assert.ok(site.equals(frontend), "website/public/favicon.svg differs from src/CretFlow.Web/public/favicon.svg; copy the frontend's file.");
});
