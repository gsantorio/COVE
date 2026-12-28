# Dependencies and licenses

Exact versions are pinned in project files and `packages.lock.json` / `package-lock.json`. This inventory is regenerated at each gate (`tools/licenses.sh` from G2). COVE's own code is distributed under the MIT license (`LICENSE`), the owner's choice of 2026-12-25.

## Build and runtime platform
| Component | Version | License | Use |
|---|---|---|---|
| .NET SDK / runtime | 10.0.405 / 10.0.x | MIT | API, worker, tests |
| Node.js | 22.x | MIT | Console build only |
| PostgreSQL (official container image `postgres:18`, digest `sha256:5bf055c7e002b432aea71501b03b09c53097f68e4456a87529efb48637fae579`) | 18.7 (Debian 18.7-1.pgdg13+5) | PostgreSQL License; the text the image carries is in the offline package under `licenses/postgresql/`. The other programs in the image are Debian 13 packages under their own licenses, whose texts are in the image under `/usr/share/doc`. Version, digest and license were read from the image on 2026-12-25 | Database and job queue |
| SQL Server 2022 (container) | 2022-latest | Microsoft license, accepted by the person who runs the tests | Tests of the Relay connector only. In no package and no image of COVE |
| jq (static program, carried in the offline package as `bin/jq`) | 1.8.1, pinned by SHA-256 in `tools/offline-bundle.sh` | MIT; its license file is in the package under `licenses/jq/` | Sample loader and backup on machines that have no jq |
| Docker Engine / Compose | 29.x / 5.x | Apache-2.0 | Single-host runtime |
| gitleaks | 8.30.1 | MIT | Secret scanning |

## NuGet (direct)
| Package | Version | License |
|---|---|---|
| Microsoft.EntityFrameworkCore.Relational / .Design | 10.0.16 | MIT |
| Npgsql.EntityFrameworkCore.PostgreSQL | 10.0.4 | PostgreSQL License |
| Npgsql (transitive) | 10.0.4 | PostgreSQL License |
| Microsoft.AspNetCore.Authentication.JwtBearer / .OpenIdConnect | 10.0.16 | MIT |
| Microsoft.AspNetCore.OpenApi | 10.0.16 | MIT |
| Microsoft.AspNetCore.Mvc.Testing | 10.0.16 | MIT |
| Microsoft.Bcl.Cryptography (explicit transitive pin) | 10.0.16 | MIT |
| Microsoft.Extensions.Hosting | 10.0.16 | MIT |
| Anthropic (official C# SDK; used by COVE AI only when Claude is the provider) | 13.25.0 | Apache-2.0 |
| Microsoft.Extensions.AI.Abstractions (transitive, through Anthropic) | 10.5.1 | MIT |
| Testcontainers.PostgreSql / .MsSql (the second in `Cove.RelayTests` only) | 4.17.0 | MIT |
| xunit / xunit.runner.visualstudio | 2.9.3 / 3.1.4 | Apache-2.0 |
| Microsoft.NET.Test.Sdk | 17.14.1 | MIT |
| coverlet.collector | 6.0.4 | MIT |
| Microsoft.Data.SqlClient (`Cove.Connectors.Relay` only: it reads a Relay database, which runs on SQL Server) | 6.1.8 | MIT |
| JsonSchema.Net (CycloneDX schema validation) | 8.0.5, pinned `[8.0.5]` | MIT. **Do not upgrade to 9.x**: it replaces MIT with a maintenance-fee EULA that needs acceptance |
| JsonPointer.Net / Json.More.Net / Humanizer.Core (transitive of JsonSchema.Net) | 6.0.1 / 2.2.0 / 3.0.1 | MIT |
| dotnet-ef (local tool) | 10.0.16 | MIT |

Container image digests are pinned in `deploy/compose/images.lock` from G1.

## Console (npm, direct; exact versions in `src/Cove.Web/package.json` and `package-lock.json`)
React, React DOM, React Router, TanStack Query (MIT); `qrcode-generator` 2.0.4 (MIT, Kazuhiko Arase, no dependencies of its own; it draws the QR code for two-step sign-in in the browser, and its file is loaded only then); Vite, TypeScript (Apache-2.0), Tailwind CSS, Vitest, Testing Library, ESLint with jsx-a11y, openapi-typescript (MIT) for build and test only. No runtime third-party requests, fonts or analytics. Browser tests use Playwright 1.57.0 (Apache-2.0) in `tests/e2e`.

## Reference only (not a dependency, nothing copied)
Cipherazzi v1.4 (`NoMoreFood/Cipherazzi`, commit `a22ef216d0a091ac294f5dede2505ce275d8b127`, GPL-3.0): its published event format is read to build COVE's own adapter. No Cipherazzi source, schema or fixture is included in this repository.

## Bundled third-party files

- [COVE design reference](web/design/README.md): DM Sans 4.004 and DM Mono 1.000 (SIL Open Font License 1.1) and Lucide 1.8.0 icon paths (ISC and MIT notices). The console uses the Lucide paths too (`src/Cove.Web/src/components/icons.tsx`); until 2026-12-24 it also used the DM fonts. The preview adds no runtime dependency to the console.
- Console typeface, since 2026-12-24 (`src/Cove.Web/src/assets/fonts`): IBM Plex Sans (variable) and IBM Plex Mono, SIL Open Font License 1.1, copyright IBM Corp. "Plex" is a Reserved Font Name, so these are IBM's own files with their bytes unchanged; only the sans files were renamed, to remove spaces ("IBM Plex Sans Var" became "IBMPlexSansVar"). They were taken from IBM's npm packages with `npm pack`. The packages are not dependencies of the console. Never subset or convert the files.

  | File in `src/assets/fonts` | Package and path | SHA-256 |
  |---|---|---|
  | `IBMPlexSansVar-Roman-Latin1.woff2` | `@ibm/plex-sans-variable` 1.0.0, `fonts/split/woff2` | `c9b893129ff599a5ac0e396344631ba5814bec464b5616b985bdc294c82b44e9` |
  | `IBMPlexSansVar-Roman-Latin2.woff2` | same | `9c3d087733ab5cba1672aa3d7ec6c4a5c7cff1b5de880ef9e7c9cadad61698eb` |
  | `IBMPlexSansVar-Roman-Pi.woff2` | same | `5bc90f1c80455a7b988a11ce50236e9f7982b334597d79dc9539ba08e781f8c9` |
  | `IBMPlexMono-Regular-Latin1.woff2` | `@ibm/plex-mono` 2.5.0, `fonts/split/woff2` | `e8993d946649b9d01abb1ed06d574b19d8ea3e66b5c3948602db335c44c18e56` |

  Keep the [license files](web/design/Licenses/) with the corresponding assets; IBM's is `ibm-plex-OFL.txt`.
- `src/Cove.Data/Certificates/public-roots.json`: name, organization, SHA-256 and public key type of the 167 roots in Mozilla's program, 112 of them trusted for web servers. From the [Common CA Database (CCADB)](https://www.ccadb.org/) report [Included CA certificates](https://ccadb.my.salesforce-sites.com/mozilla/IncludedCACertificateReportCSVFormat), read on 2026-12-27. [CDLA-Permissive-2.0](https://www.ccadb.org/rootstores/usage), attribution required. The license text is beside the list as `CDLA-Permissive-2.0.txt`; it goes into the image as `licenses/` in both program folders, and into the offline package under `licenses/ccadb/`. `key` is the report's column "Public Key Algorithm" as it stands (added on 2026-12-27; the same 167 roots; three have `EC secp256r1`). To refresh it, take the same columns from the report and set `readOn`.
- `tests/Cove.BomTests/Sarif/sarif-schema-2.1.0.json`: unmodified JSON schema of the OASIS Standard SARIF 2.1.0 with Errata 01, copyright OASIS Open 2023. The OASIS notice allows unmodified copies that carry it. Source, SHA-256 and notice are in the [README beside it](../tests/Cove.BomTests/Sarif/README.md). Tests only: in no package and no image.
- `contracts/schemas/cyclonedx/1.6` and `1.7`: unmodified CycloneDX JSON schemas from `CycloneDX/specification` tags `1.6.2` and `1.7.2` (Apache-2.0, license file included; SHA-256 values and source URLs in `contracts/schemas/cyclonedx/README.md`). They are embedded in `Cove.Connectors` so validation needs no network.

Licenses in the .NET table were read from each package's nuspec in the local package cache on 2026-12-22, those of Npgsql on 2026-12-25.

## Cluster and test tooling added at G4 (not shipped in the application image)
| Tool | Version | License | Use |
|---|---|---|---|
| Helm | v4.3.3 | Apache-2.0 | lint, render, install the chart |
| kubectl | v1.38.0 | Apache-2.0 | cluster test |
| kind | v0.33.0 | Apache-2.0 | disposable single-machine test cluster |
| SeaweedFS (`chrislusf/seaweedfs`, pinned by digest in `G4StorageTests.cs`) | image of 2026-12 | Apache-2.0 | S3-compatible **test** service that checks request signatures. MinIO images could not be pulled from Docker Hub or quay on 2026-12-22, so it was not used |
| Keycloak (`quay.io/keycloak/keycloak:26.8.4`, digest `sha256:d6fa62cdbf02f731d58ecc23d26dc90d3696a7bd839d6452189ad19b454bb165`) | 26.8.4 | Apache-2.0 | Throwaway identity provider for `tests/install/idp`. Test only: it is in no package and no image of COVE. Digest taken from quay.io and license from the image's own label on 2026-12-25 |

Each binary was downloaded from its project's release site and its published SHA-256 was checked before install.
The S3 client in `src/Cove.Data/Storage/S3Client.cs` is COVE's own code (SigV4 over `HttpClient`); no SDK was added.

