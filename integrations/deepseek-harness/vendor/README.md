# Vendored configuration libraries

The local bundle is installed by DeepSeek Harness as a link to this
directory. Node resolves bare imports from the link target, so the Harness
installation's `@deepseek-ai/*` packages are not visible from this checkout.
The two small MIT-licensed packages below are copied here to keep the plugin
self-contained and installable from a local directory without a build or
network step:

- `schemastery` 3.20.0 — configuration schema used by the Host plugin, from
  `@deepseek-ai/schemastery` in DeepSeek Harness 0.3.0-rc.2.
- `cosmokit` 1.10.0 — the dependency of schemastery, from
  `@deepseek-ai/cosmokit` in the same installation.

Their `LICENSE` files are kept beside the copied code. The only source change
is the relative import of cosmokit from schemastery's `index.mjs`.
