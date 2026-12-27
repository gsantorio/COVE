# CycloneDX JSON schema bundles

Unmodified copies from the official `CycloneDX/specification` repository (Apache-2.0, see `LICENSE`), downloaded read-only on 2026-12-22. Each specification version has its own bundle because the shared files differ between releases.

| Bundle | Release tag | Commit |
|---|---|---|
| 1.6 | `1.6.2` | `e833d732337dd33aceb45ff1991f896796f1e5e7` |
| 1.7 | `1.7.2` | `349314a9d7671d7d2ca5b711a725f49a73979da6` |

Both tags are lightweight, so the tag and the commit are the same object.

| File | SHA-256 | Source |
|---|---|---|
| `1.6/bom-1.6.schema.json` | `18f57f7482593bad9f21b4feed09084640cbeff419d62ad5090c5ceccca5b37d` | https://raw.githubusercontent.com/CycloneDX/specification/e833d732337dd33aceb45ff1991f896796f1e5e7/schema/bom-1.6.schema.json |
| `1.6/jsf-0.82.schema.json` | `8bae002c25e723db7ee1f26afde680ae1a2b1a8f6b4b4b0fd65dc3becb090aae` | https://raw.githubusercontent.com/CycloneDX/specification/e833d732337dd33aceb45ff1991f896796f1e5e7/schema/jsf-0.82.schema.json |
| `1.6/spdx.schema.json` | `c41917196639055e9f9670811bac23ef777732144f3ff5a2f39686f61580dbe6` | https://raw.githubusercontent.com/CycloneDX/specification/e833d732337dd33aceb45ff1991f896796f1e5e7/schema/spdx.schema.json |
| `1.7/bom-1.7.schema.json` | `73308edec3ab2d38bfffd993e96a042b594314143b6971a6e9ed98bbb6bd76ce` | https://raw.githubusercontent.com/CycloneDX/specification/349314a9d7671d7d2ca5b711a725f49a73979da6/schema/bom-1.7.schema.json |
| `1.7/cryptography-defs.schema.json` | `027b059a729a06d591bac79a584ef04f83fc32d91a826fdba6ad3c98a10e5b44` | https://raw.githubusercontent.com/CycloneDX/specification/349314a9d7671d7d2ca5b711a725f49a73979da6/schema/cryptography-defs.schema.json |
| `1.7/jsf-0.82.schema.json` | `8bae002c25e723db7ee1f26afde680ae1a2b1a8f6b4b4b0fd65dc3becb090aae` | https://raw.githubusercontent.com/CycloneDX/specification/349314a9d7671d7d2ca5b711a725f49a73979da6/schema/jsf-0.82.schema.json |
| `1.7/spdx.schema.json` | `4b345e2329f209f34e960ae2a8e7cb46a166907e6a45e94978565925dc47b359` | https://raw.githubusercontent.com/CycloneDX/specification/349314a9d7671d7d2ca5b711a725f49a73979da6/schema/spdx.schema.json |
| `LICENSE` | `6c29f22a4a7385285c6f579ec9f33c5e989f00739d6b257243a0b082ec9447ae` | https://raw.githubusercontent.com/CycloneDX/specification/349314a9d7671d7d2ca5b711a725f49a73979da6/LICENSE |

- `bom-*.schema.json` refers to the other files in its folder by relative `$ref`. They are registered by `$id` when `Cove.Connectors` starts to validate. Nothing is fetched. A reference that the bundle cannot resolve is an error.
- The files are embedded in `Cove.Connectors.dll`. The build stops if any is missing.
- 1.7 also needs `cryptography-defs.schema.json`, which lists algorithm families and curves. The companion data file `cryptography-defs.json` is not referenced by the schema and is not bundled.
- To update a bundle, replace the whole folder from one release tag, then update both tables. A test compares the hashes here with the files and with the embedded copies.
