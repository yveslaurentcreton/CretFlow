// Starts Astro for the scripts of package.json, with its usage statistics
// switched off on every platform: Astro reads the variable when it runs.

process.env.ASTRO_TELEMETRY_DISABLED = "1";

await import("../node_modules/astro/bin/astro.mjs");
