import { readFileSync } from "node:fs";

import starlight from "@astrojs/starlight";
import { defineConfig } from "astro/config";

import { readIndex, sidebar } from "./scripts/docs-pages.mjs";
import { base, origin, repository } from "./site.mjs";

// The navigation follows the index of docs/, the one source of the pages (scripts/docs-pages.mjs).
const index = readFileSync(new URL("../docs/README.md", import.meta.url), "utf8");

export default defineConfig({
  site: origin,
  base,
  trailingSlash: "always",
  integrations: [
    starlight({
      title: "CretFlow",
      description: "Self-hosted automation between the systems you work in.",
      logo: {
        light: "./src/assets/mark-light.svg",
        dark: "./src/assets/mark-dark.svg",
      },
      favicon: "/favicon.svg",
      social: [{ icon: "github", label: "GitHub", href: repository }],
      customCss: ["./src/styles/custom.css"],
      components: { Footer: "./src/components/Footer.astro", Hero: "./src/components/Hero.astro" },
      expressiveCode: {
        themes: ["github-dark", "github-light"],
        useStarlightUiThemeColors: true,
        styleOverrides: { borderRadius: "0.5rem" },
        // A long command wraps instead of running out of sight; its next lines are indented.
        defaultProps: { wrap: true, hangingIndent: 2 },
      },
      sidebar: sidebar(readIndex(index)),
    }),
  ],
});
