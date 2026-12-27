# Offline package examples

Synthetic, public material only. Tests create their own keys at run time; no private key or signed package is stored here.

| File | Content |
|---|---|
| `manifest.sample.json` | A manifest written by `cove-offline build` for two files of `fixtures/payroll/west`. It shows the format; it has no signature here |
| `trust-store.example.json` | A trust store with one public key. Its private key was deleted after the example was made |

The format is described in `docs/offline-packages.md`.
