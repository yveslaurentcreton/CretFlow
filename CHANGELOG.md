# Changelog

## [0.2.0](https://github.com/yveslaurentcreton/CretFlow/compare/v0.1.0...v0.2.0) (2026-12-17)


### Features

* "Back up now" on the Settings page, and no daily backup before the owner exists (S-003) ([#53](https://github.com/yveslaurentcreton/CretFlow/issues/53)) ([95f373a](https://github.com/yveslaurentcreton/CretFlow/commit/95f373a146cb1f141b321b944271d8cdc734e00b))
* **docs:** documentation site, landing page and a general README (S-059) ([#52](https://github.com/yveslaurentcreton/CretFlow/issues/52)) ([baedfe1](https://github.com/yveslaurentcreton/CretFlow/commit/baedfe16644af0823732d1212f462bf6655cb059))
* general wording in the documentation, the screens and the error texts (S-058) ([#51](https://github.com/yveslaurentcreton/CretFlow/issues/51)) ([62910c0](https://github.com/yveslaurentcreton/CretFlow/commit/62910c04b8d57366e3a98ce6048b076178510de9))


### Bug Fixes

* an answer to an attention item applies only to what was shown, and survives a run at the same moment (S-055) ([#54](https://github.com/yveslaurentcreton/CretFlow/issues/54)) ([d8d7e59](https://github.com/yveslaurentcreton/CretFlow/commit/d8d7e59d9038c96bc74ad99a7ee96e4a27dc39d9))
* screens that fit a phone, a wizard step without early errors, and exact answers while a flow is deleted (S-056) ([#57](https://github.com/yveslaurentcreton/CretFlow/issues/57)) ([8b63ef0](https://github.com/yveslaurentcreton/CretFlow/commit/8b63ef0a0b19d140a210db471635ec158530035f))
* the wizard names Google's console as it is today, and Microsoft 365 at a localhost address starts without a secret (S-053) ([#56](https://github.com/yveslaurentcreton/CretFlow/issues/56)) ([bdc6fef](https://github.com/yveslaurentcreton/CretFlow/commit/bdc6fef6a1efb1a1e1dd20d5425451060cfca64b))

## 0.1.0 (2026-12-14)


### Features

* **access:** add the owner account, sign-in, sessions and anti-forgery on Identity (S-004) ([#5](https://github.com/yveslaurentcreton/CretFlow/issues/5)) ([84659b2](https://github.com/yveslaurentcreton/CretFlow/commit/84659b2517b3ed60aa60af6bcc24431b1b2446d2))
* add the container image, compose example and documentation skeleton (S-006, S-008) ([#6](https://github.com/yveslaurentcreton/CretFlow/issues/6)) ([778c1ac](https://github.com/yveslaurentcreton/CretFlow/commit/778c1acd7db7e9211b008210c91aaf25202e554a))
* **api:** activity history and retention (S-028) ([#31](https://github.com/yveslaurentcreton/CretFlow/issues/31)) ([265dcf0](https://github.com/yveslaurentcreton/CretFlow/commit/265dcf0a75371e23c91641664912f21b44503da0))
* **api:** add the data directory, the database and the health endpoints (S-003, S-005) ([#3](https://github.com/yveslaurentcreton/CretFlow/issues/3)) ([537889c](https://github.com/yveslaurentcreton/CretFlow/commit/537889c5d6c2c031203d381663bae8b9546af8d3))
* **api:** flow kernel with contracts, node catalogue and the flow aggregate (S-020) ([#22](https://github.com/yveslaurentcreton/CretFlow/issues/22)) ([6016cf3](https://github.com/yveslaurentcreton/CretFlow/commit/6016cf31345b2c9b5d17ebb186070bc71420df1c))
* **api:** mass-deletion guard and source-side reconcile (S-025) ([#41](https://github.com/yveslaurentcreton/CretFlow/issues/41)) ([37a9aaf](https://github.com/yveslaurentcreton/CretFlow/commit/37a9aafb98ce8e889581f53bdfa8e5a0f94f29ad))
* **api:** pause flows for their connections, a missing calendar and a definition that cannot run (S-046) ([#43](https://github.com/yveslaurentcreton/CretFlow/issues/43)) ([8750a3e](https://github.com/yveslaurentcreton/CretFlow/commit/8750a3ecfaf6937a62c14ab7e849f18d0f5c2780))
* **api:** retry set, eighth failure and Google usage-limit pause (S-026) ([#39](https://github.com/yveslaurentcreton/CretFlow/issues/39)) ([1cca3b6](https://github.com/yveslaurentcreton/CretFlow/commit/1cca3b6b901bc95af92093425c26d835a304fbe0))
* **api:** run executor, link store and run records (S-044) ([#27](https://github.com/yveslaurentcreton/CretFlow/issues/27)) ([ba30884](https://github.com/yveslaurentcreton/CretFlow/commit/ba308842b7cc8f376bc520a97672a949c6523880))
* **api:** scheduler and "Run now" (S-021) ([#32](https://github.com/yveslaurentcreton/CretFlow/issues/32)) ([e09e061](https://github.com/yveslaurentcreton/CretFlow/commit/e09e061220fde2bc277bbe340554c27cf2c158a4))
* **api:** shape processor (S-023) ([#26](https://github.com/yveslaurentcreton/CretFlow/issues/26)) ([b5bceed](https://github.com/yveslaurentcreton/CretFlow/commit/b5bceed5810b4d53da3b71c192d530b143bbd302))
* **api:** target-side check of the re-baseline and kept generations of removed mirrors (S-048) ([#45](https://github.com/yveslaurentcreton/CretFlow/issues/45)) ([b9e6f4f](https://github.com/yveslaurentcreton/CretFlow/commit/b9e6f4f961f6c6aac502a1211b3892adeb957169))
* **api:** template and flow management (S-027) ([#30](https://github.com/yveslaurentcreton/CretFlow/issues/30)) ([fff5043](https://github.com/yveslaurentcreton/CretFlow/commit/fff50434c3fcab027efcc6861e0b6fb9535e2b43))
* **connections:** add the Google authorization profile and the target calendar (S-013) ([#13](https://github.com/yveslaurentcreton/CretFlow/issues/13)) ([140d845](https://github.com/yveslaurentcreton/CretFlow/commit/140d845645466c3e97511eaf04d216fb592a9dd5))
* **connections:** add the Microsoft 365 authorization profile and its error catalogue (S-012) ([#12](https://github.com/yveslaurentcreton/CretFlow/issues/12)) ([f6c2ea3](https://github.com/yveslaurentcreton/CretFlow/commit/f6c2ea364b6047574cda0680f3710a3f65b625db))
* **connections:** add the shared OAuth client with PKCE, the redirect endpoint and the access-token source (S-010) ([#11](https://github.com/yveslaurentcreton/CretFlow/issues/11)) ([3ea3412](https://github.com/yveslaurentcreton/CretFlow/commit/3ea3412a4f8c951a3033c7c5c72a0237f25c2df9))
* **connections:** add the token vault, the connection aggregate and its endpoints (S-011) ([#10](https://github.com/yveslaurentcreton/CretFlow/issues/10)) ([512e296](https://github.com/yveslaurentcreton/CretFlow/commit/512e2968fb02292e4542a96e35422c482c8da3dc))
* **connections:** complete an authorization from a pasted address (S-014) ([#14](https://github.com/yveslaurentcreton/CretFlow/issues/14)) ([cba4852](https://github.com/yveslaurentcreton/CretFlow/commit/cba48520810aeaec67d90ea7af734a475b5d27c6))
* **connections:** re-authorization, secret expiry and connection attention items (S-015) ([#15](https://github.com/yveslaurentcreton/CretFlow/issues/15)) ([5b7c4f6](https://github.com/yveslaurentcreton/CretFlow/commit/5b7c4f6587646674a8dd1b6226006dab5b474507))
* **connectors:** Google events client, deterministic ids, tags and write pacer (S-024) ([#23](https://github.com/yveslaurentcreton/CretFlow/issues/23)) ([2f629fa](https://github.com/yveslaurentcreton/CretFlow/commit/2f629fa80308286f4b5ee6fc27b686e472ccd9a6))
* **connectors:** Google mirror action node (S-047) ([#36](https://github.com/yveslaurentcreton/CretFlow/issues/36)) ([d06954c](https://github.com/yveslaurentcreton/CretFlow/commit/d06954cb7907d37d189722ebbec6971299dbc8a3))
* **connectors:** Graph calendar client, mailbox gate and the fake Graph (S-022) ([#21](https://github.com/yveslaurentcreton/CretFlow/issues/21)) ([1f85330](https://github.com/yveslaurentcreton/CretFlow/commit/1f85330c11b45d8878ec87fcc2e8dc20f05cf066))
* **connectors:** Microsoft 365 trigger node (S-045) ([#29](https://github.com/yveslaurentcreton/CretFlow/issues/29)) ([a6c07c1](https://github.com/yveslaurentcreton/CretFlow/commit/a6c07c139274e166b36e10023642f5f3e8edbcad))
* **flows:** delete a flow, keeping or removing its mirrors (S-050) ([#40](https://github.com/yveslaurentcreton/CretFlow/issues/40)) ([5e37e95](https://github.com/yveslaurentcreton/CretFlow/commit/5e37e956860cf59d1afd9d7a610092c91be10476))
* **flows:** rename a flow, its own counts, fixed connections and answerable attention items (S-054) ([#44](https://github.com/yveslaurentcreton/CretFlow/issues/44)) ([40dab2a](https://github.com/yveslaurentcreton/CretFlow/commit/40dab2a3edd9a8758192f5b476d0cdacf73a230f))
* **flows:** stop marker on the target calendar, late flows and the closing privacy check (S-039) ([#47](https://github.com/yveslaurentcreton/CretFlow/issues/47)) ([87ae1a8](https://github.com/yveslaurentcreton/CretFlow/commit/87ae1a834f634132309c59d5e2237eb4ba6a725c))
* **web:** activity screen and the mirror documentation (S-052) ([#38](https://github.com/yveslaurentcreton/CretFlow/issues/38)) ([ebe4efa](https://github.com/yveslaurentcreton/CretFlow/commit/ebe4efa62bb63477d5b6ac74f9efc1bd5f6d6246))
* **web:** add the frontend shell with design tokens, themes, router and message catalogue (S-002) ([#4](https://github.com/yveslaurentcreton/CretFlow/issues/4)) ([f3928e1](https://github.com/yveslaurentcreton/CretFlow/commit/f3928e170b073739102e6efdf7869d72eda2bb88))
* **web:** answer an open attention item of a disabled or otherwise paused flow (S-051) ([#46](https://github.com/yveslaurentcreton/CretFlow/issues/46)) ([486d40d](https://github.com/yveslaurentcreton/CretFlow/commit/486d40d8f8826c53a33ebb6c3a2f61f529ca4aa5))
* **web:** attention list for the flow kinds with their actions (S-051) ([#42](https://github.com/yveslaurentcreton/CretFlow/issues/42)) ([16f47e7](https://github.com/yveslaurentcreton/CretFlow/commit/16f47e7b8941ba0ba98eb7ffaae45d8f74c16fa0))
* **web:** connections screen and Microsoft 365 wizard (S-016) ([#17](https://github.com/yveslaurentcreton/CretFlow/issues/17)) ([ae7307f](https://github.com/yveslaurentcreton/CretFlow/commit/ae7307f89f5824140559e054cda913c55c6af784))
* **web:** flows list, template form and flow page (S-049) ([#35](https://github.com/yveslaurentcreton/CretFlow/issues/35)) ([d98c1a5](https://github.com/yveslaurentcreton/CretFlow/commit/d98c1a5d6f89a85a26f199e4d43008af7fb33003))
* **web:** Google path of the wizard and the calendar step (S-042) ([#18](https://github.com/yveslaurentcreton/CretFlow/issues/18)) ([9fb6ab0](https://github.com/yveslaurentcreton/CretFlow/commit/9fb6ab03c4e6064d0e055f39836b1c4b7dd080fd))


### Bug Fixes

* **access:** harden the first start and sign-in after a security review (S-004) ([#7](https://github.com/yveslaurentcreton/CretFlow/issues/7)) ([239afc2](https://github.com/yveslaurentcreton/CretFlow/commit/239afc2875c9a0ba0e1e0c21a06c50362a24d6b9))
* **connections:** harden after the second security review (S-043) ([#16](https://github.com/yveslaurentcreton/CretFlow/issues/16)) ([caef02c](https://github.com/yveslaurentcreton/CretFlow/commit/caef02cfc98011d5ceda0ffeaa7eebbdf8048401))
* **web:** move the focus once the wizard step is rendered (S-016) ([#25](https://github.com/yveslaurentcreton/CretFlow/issues/25)) ([467d927](https://github.com/yveslaurentcreton/CretFlow/commit/467d9271428c72365b5058486476f5f6f995e85d))
