# CycloneDX BOM (`cyclonedx.json`)

Imports CycloneDX JSON 1.6 and 1.7, for both CBOM and ordinary SBOM files, and exports a derived BOM in either version. Everything in a BOM is `declared`: a listed library is a dependency of an artifact. It is never proof that code ran or that an algorithm was negotiated.

**Verification: fixtures only.** One fixture has the shape that the public source and documentation of the CBOMkit tools describe; its content is made up. Not tested against BOMs from real tools. See [Unverified](#unverified).

## Schemas

| Version | Release tag | Commit |
|---|---|---|
| 1.6 | `1.6.2` | `e833d732337dd33aceb45ff1991f896796f1e5e7` |
| 1.7 | `1.7.2` | `349314a9d7671d7d2ca5b711a725f49a73979da6` |

The official files are in `contracts/schemas/cyclonedx/`, with hashes in its README, and are embedded in `Cove.Connectors.dll`. References resolve inside each bundle or fail. Nothing is fetched. String formats such as `date-time` are checked. The validator is JsonSchema.Net 8.0.5, the last release under the MIT license.

An image build must copy `contracts/schemas/cyclonedx` into the build stage. The build stops with a clear error if it does not.

## Reading and limits

A BOM is a graph whose references can point anywhere in the file, so the adapter reads the whole document into memory after bounding it. This is the one difference from the streaming adapters.

| Limit | Value | Result |
|---|---|---|
| File size | 32 MiB, or the configured upload limit if lower | `limit_exceeded`, document |
| JSON values | 4,000,000 tokens | `limit_exceeded`, document |
| JSON depth | Configured limit (32) | `limit_exceeded`, document |
| Component nesting | 16 levels. The default JSON depth allows 15 | `limit_exceeded`, document |
| Components plus dependencies plus one | Configured record limit (100,000) | `limit_exceeded`, document |
| `bom-ref` 320 characters, `name`, `version` and `group` 400, `purl` 1,000, other kept text the configured limit (4,096) | | `limit_exceeded`, that row |

In one local measurement, a 16 MB file with 99,000 rows took 8 seconds and 460 MB at peak. Hostile files within the limits reached about 710 MB. Size worker memory for that.

## Refused documents

| Problem | Code |
|---|---|
| `bomFormat` is not `CycloneDX`, or `specVersion` is not 1.6 or 1.7 | `unsupported_schema` |
| Not valid JSON, a repeated property name, or schema-invalid | `malformed_document` |
| Any `bom-ref` defined twice, or two dependency entries for one `ref` | `malformed_document` |
| Truncated file, or a digest or row count that does not match the manifest | `interrupted_transfer` |
| Document version outside the 32-bit range, or an unusable `allowedPropertyPrefixes` | `invalid_value` |

Uniqueness covers every `bom-ref` in the file, including those of services, tools and licenses, as CycloneDX requires. Messages never repeat document content. A schema failure therefore does not say where it is. Use a CycloneDX validator on the original file to find it.

## Records and identity

Rows come in this order: one `bomDocument`, one `bomComponent` for each component (the described root first, then depth first), one `bomDependency` for each dependency entry.

| Record | Native key |
|---|---|
| Document | `{serialNumber}/{version}`, or `sha256:{file digest}` without a serial number |
| Component | `{document key}#{bom-ref}` |
| Dependency | `{document key}/dependencies#{ref}` |

- A missing `version` counts as 1, the CycloneDX default, and is noted.
- With a serial number and a stated version, the revision is the version. If the same version arrives with different content, the pipeline sees an ambiguous revision and does not overwrite anything. Changing the extension allowlist also changes digests, so reimporting an unchanged file can then be reported as ambiguous.
- Otherwise the revision is a digest of the mapped fields.
- The digests cover the fields that release 0.6.0 kept. A bill imported under 0.6.0 and sent again unchanged is a duplicate.
- Places in code (`evidence`), a key's `algorithmRef` and `relatedCryptographicAssets` are kept since then and are in no digest. A bill stored before the upgrade gets them only when its supplier sends it with a higher version. Importing the same version again adds nothing.
- A new document version is a new document. Its components have new keys.
- A component without `bom-ref` gets `cove-synthetic:{position}`, recorded in `Uncertainty`.
- `ArtifactDigest` is the root component's first SHA-2 or SHA-3 digest, SHA-256 preferred. MD5, SHA-1 and others are kept on the component but do not identify an artifact.
- `ComponentCount` and `DependencyCount` count what the document contains, including rejected rows.
- `UnresolvedReferences` lists refs used by dependencies or cryptographic properties that no accepted component defines. This includes refs to rejected components, to services and to other documents. It is not an error.
- A certificate names its signature algorithm and its key by reference, and a key its algorithm. Version 1.7 says this in one list, `relatedCryptographicAssets`. COVE takes an entry from it when there is only one of its kind.
- Dependency cycles are allowed and noted on the document.

## Kept fields

Anything not listed is dropped, and its field name is noted in `Uncertainty`. The full list is the adapter's `FieldAllowlist`.

| Area | Fields |
|---|---|
| Document | `serialNumber`, `version`, `specVersion`, `metadata.timestamp`, `metadata.supplier.name`, `metadata.component` |
| Component | `type`, `mime-type`, `bom-ref`, `supplier.name`, `manufacturer.name`, `publisher`, `group`, `name`, `version`, `versionRange`, `isExternal`, `scope`, `hashes`, `cpe`, `purl`, `omniborId`, `swhid`, `swid` without text and URL, `tags` |
| Licenses | `id`, `name`, `expression`, `acknowledgment` |
| Algorithms | All fields, including the 1.7 family and elliptic curve |
| Protocols | All fields, including cipher suites, TLS groups, signature schemes and IKEv2 transforms |
| Certificates | All fields except `certificateExtensions` and the reasons in `certificateState` |
| Related material | `type`, `id`, `size`, `algorithmRef` and `relatedCryptographicAssets` |
| Evidence | `occurrences` only, and of each only `location` and `line`. The first 500 of a component |
| References | `url`, `type` and `hashes`, for the types below |
| Properties | Names that start with an allowed prefix |

- **Reference types:** advisories, attestation, bom, certification-report, distribution, documentation, exploitability-statement, issue-tracker, license, release-notes, source-distribution, support, vcs, vulnerability-assertion, website. The address must be plain `http(s)` without user information or a query, or a BOM-Link. It is stored as text and never opened.
- **Extension properties:** `cove.cyclonedx-properties/1` allows `cdx:` and `cove:`. Add up to 20 prefixes with `{"allowedPropertyPrefixes": ["example:"]}` in the manifest options. A name that mentions a password, secret, token, credential or key is dropped even when its prefix is allowed.
- **Dropped with everything inside:** `description`, `author`, `authors`, `copyright`, `pedigree`, `releaseNotes`, `modelCard`, `data`, license texts, `signature`, and at document level `services`, `vulnerabilities`, `annotations`, `compositions`, `formulation`, `declarations`, `definitions`, `citations`, `properties` and `externalReferences`.

`PermittedJson` holds the kept fields of one component in a fixed order, without its nested components.

## Secrets

| Content | Result |
|---|---|
| `relatedCryptoMaterialProperties.value` of a `public-key` | Dropped and noted. The component is kept |
| `relatedCryptoMaterialProperties.value` of any other type, or one that says it is a private key | Component rejected, `prohibited_content` |
| `evidence.occurrences[].location` that looks like a secret, is empty or is longer than 400 characters | That place is dropped and noted. The component is kept |
| Kept text that looks like a secret: PEM header, known token formats, `password=`, user information in an address, long encoded blobs | Component or dependency rejected, `prohibited_content` |
| `securedBy`, attachments, properties outside the allowlist | Dropped |

COVE needs only the metadata of a public key: its size and the algorithm it names. Neither a note nor a rejection holds the value. What a tool writes beside a place (`additionalContext`, `symbol`) can be a line of code and is dropped. Children of a rejected component are kept, with a note.

Recognizing secrets in free text is best effort. A short key pasted into a name cannot be told from a name.

A document `signature` sets `HadSignature`. COVE neither verifies nor keeps it.

## Export

`CycloneDxExporter.Export` turns a `BomModel` into UTF-8 JSON and an `ExportReport`. It uses no clock, database or network, and the same input gives the same bytes.

- The derived BOM has a new serial number, derived from the caller's seed, the source revision and the target version. Its version is 1. `cove:source:*` metadata properties name the source document.
- The result is checked against the bundled schema. An invalid result raises an error and is never returned.
- Only existing records are written. Missing components, a missing parent and a missing root are reported as losses. Edges to undefined components are kept and reported.
- Content that the import left out is repeated in the report as a loss.
- `evidence.occurrences` is written with the places the import kept, or those a code review found.
- Document-level metadata that has no COVE field, such as the lineage properties of a derived BOM, is lost when that BOM is imported again.

| Conversion | Recorded as |
|---|---|
| Same version | No conversion. Kept fields are written unchanged |
| 1.6 to 1.7 | No loss. Fields that 1.7 deprecates are kept and noted: `curve`, `signatureAlgorithmRef`, `subjectPublicKeyRef`, `algorithmRef` of related material, `certificateExtension`, `cryptoRefArray`, IKEv2 reference lists |
| 1.7 to 1.6, dropped | `algorithmFamily`, `versionRange`, `isExternal`, TLS groups and signature schemes, certificate serial number, fingerprint, state and lifecycle dates, `relatedCryptographicAssets`, IKEv2 names, key lengths and groups, BLAKE3 and Streebog digests, a license expression next to other licenses |
| 1.7 to 1.6, changed | `ellipticCurve` moves to `curve`, `certificateFileExtension` to `certificateExtension`. Primitive `key-wrap` and newer protocol types become `other`. SPDX identifiers unknown to 1.6 become license names |

`BomComparer.Compare` reports differences in identities, cryptographic properties, relationships and extension properties, and lists other kept fields separately. It leaves out the document's own serial number, versions and time.

## Unverified

- No BOM from a real tool has been imported. Files that the CBOMkit tools write name no product, so the console shows their serial number: [name it before you send it](../operations/code-hosts-and-pipelines.md#5-send-the-list-of-another-tool). Tools that write invalid addresses or repeat the root component under `components` will have their files refused.
- During development, the 160 JSON test files of the two specification releases were run once through import and export. All files marked invalid were refused. One file marked valid, `valid-citations-1.7.json`, was also refused, because it defines `workflow-1` twice. These files are not in this repository, and no test repeats the run.
- Exports have been checked only with the bundled schemas and COVE's own import, not with another CycloneDX tool.
- Matching a BOM to a deployed release belongs to the pipeline.
