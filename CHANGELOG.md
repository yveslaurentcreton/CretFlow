# Changelog

## 0.1.0 (2026-12-10)


### Features

* **access:** add the owner account, sign-in, sessions and anti-forgery on Identity (S-004) ([#5](https://github.com/yveslaurentcreton/CretFlow/issues/5)) ([84659b2](https://github.com/yveslaurentcreton/CretFlow/commit/84659b2517b3ed60aa60af6bcc24431b1b2446d2))
* add the container image, compose example and documentation skeleton (S-006, S-008) ([#6](https://github.com/yveslaurentcreton/CretFlow/issues/6)) ([778c1ac](https://github.com/yveslaurentcreton/CretFlow/commit/778c1acd7db7e9211b008210c91aaf25202e554a))
* **api:** add the data directory, the database and the health endpoints (S-003, S-005) ([#3](https://github.com/yveslaurentcreton/CretFlow/issues/3)) ([537889c](https://github.com/yveslaurentcreton/CretFlow/commit/537889c5d6c2c031203d381663bae8b9546af8d3))
* **api:** flow kernel with contracts, node catalogue and the flow aggregate (S-020) ([#22](https://github.com/yveslaurentcreton/CretFlow/issues/22)) ([6016cf3](https://github.com/yveslaurentcreton/CretFlow/commit/6016cf31345b2c9b5d17ebb186070bc71420df1c))
* **api:** shape processor (S-023) ([#26](https://github.com/yveslaurentcreton/CretFlow/issues/26)) ([b5bceed](https://github.com/yveslaurentcreton/CretFlow/commit/b5bceed5810b4d53da3b71c192d530b143bbd302))
* **connections:** add the Google authorization profile and the target calendar (S-013) ([#13](https://github.com/yveslaurentcreton/CretFlow/issues/13)) ([140d845](https://github.com/yveslaurentcreton/CretFlow/commit/140d845645466c3e97511eaf04d216fb592a9dd5))
* **connections:** add the Microsoft 365 authorization profile and its error catalogue (S-012) ([#12](https://github.com/yveslaurentcreton/CretFlow/issues/12)) ([f6c2ea3](https://github.com/yveslaurentcreton/CretFlow/commit/f6c2ea364b6047574cda0680f3710a3f65b625db))
* **connections:** add the shared OAuth client with PKCE, the redirect endpoint and the access-token source (S-010) ([#11](https://github.com/yveslaurentcreton/CretFlow/issues/11)) ([3ea3412](https://github.com/yveslaurentcreton/CretFlow/commit/3ea3412a4f8c951a3033c7c5c72a0237f25c2df9))
* **connections:** add the token vault, the connection aggregate and its endpoints (S-011) ([#10](https://github.com/yveslaurentcreton/CretFlow/issues/10)) ([512e296](https://github.com/yveslaurentcreton/CretFlow/commit/512e2968fb02292e4542a96e35422c482c8da3dc))
* **connections:** complete an authorization from a pasted address (S-014) ([#14](https://github.com/yveslaurentcreton/CretFlow/issues/14)) ([cba4852](https://github.com/yveslaurentcreton/CretFlow/commit/cba48520810aeaec67d90ea7af734a475b5d27c6))
* **connections:** re-authorization, secret expiry and connection attention items (S-015) ([#15](https://github.com/yveslaurentcreton/CretFlow/issues/15)) ([5b7c4f6](https://github.com/yveslaurentcreton/CretFlow/commit/5b7c4f6587646674a8dd1b6226006dab5b474507))
* **connectors:** Google events client, deterministic ids, tags and write pacer (S-024) ([#23](https://github.com/yveslaurentcreton/CretFlow/issues/23)) ([2f629fa](https://github.com/yveslaurentcreton/CretFlow/commit/2f629fa80308286f4b5ee6fc27b686e472ccd9a6))
* **connectors:** Graph calendar client, mailbox gate and the fake Graph (S-022) ([#21](https://github.com/yveslaurentcreton/CretFlow/issues/21)) ([1f85330](https://github.com/yveslaurentcreton/CretFlow/commit/1f85330c11b45d8878ec87fcc2e8dc20f05cf066))
* **web:** add the frontend shell with design tokens, themes, router and message catalogue (S-002) ([#4](https://github.com/yveslaurentcreton/CretFlow/issues/4)) ([f3928e1](https://github.com/yveslaurentcreton/CretFlow/commit/f3928e170b073739102e6efdf7869d72eda2bb88))
* **web:** connections screen and Microsoft 365 wizard (S-016) ([#17](https://github.com/yveslaurentcreton/CretFlow/issues/17)) ([ae7307f](https://github.com/yveslaurentcreton/CretFlow/commit/ae7307f89f5824140559e054cda913c55c6af784))
* **web:** Google path of the wizard and the calendar step (S-042) ([#18](https://github.com/yveslaurentcreton/CretFlow/issues/18)) ([9fb6ab0](https://github.com/yveslaurentcreton/CretFlow/commit/9fb6ab03c4e6064d0e055f39836b1c4b7dd080fd))


### Bug Fixes

* **access:** harden the first start and sign-in after a security review (S-004) ([#7](https://github.com/yveslaurentcreton/CretFlow/issues/7)) ([239afc2](https://github.com/yveslaurentcreton/CretFlow/commit/239afc2875c9a0ba0e1e0c21a06c50362a24d6b9))
* **connections:** harden after the second security review (S-043) ([#16](https://github.com/yveslaurentcreton/CretFlow/issues/16)) ([caef02c](https://github.com/yveslaurentcreton/CretFlow/commit/caef02cfc98011d5ceda0ffeaa7eebbdf8048401))
* **web:** move the focus once the wizard step is rendered (S-016) ([#25](https://github.com/yveslaurentcreton/CretFlow/issues/25)) ([467d927](https://github.com/yveslaurentcreton/CretFlow/commit/467d9271428c72365b5058486476f5f6f995e85d))
