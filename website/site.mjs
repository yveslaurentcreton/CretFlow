// What the site's configuration, its scripts and its pages need to know about
// where the site and the repository live, and which release the site documents.

import manifest from "../.release-please-manifest.json" with { type: "json" };

/** The released version, from the repository's one version source, which Release Please maintains. */
export const version = manifest["."];
if (typeof version !== "string") {
  throw new Error('.release-please-manifest.json names no version for ".".');
}

/** The site is served at `origin` + `base`, and every address ends with a slash. */
export const origin = "https://yveslaurentcreton.github.io";
export const base = "/CretFlow";

export const repository = "https://github.com/yveslaurentcreton/CretFlow";
