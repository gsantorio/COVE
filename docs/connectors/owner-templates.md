# Owner and infrastructure templates (`cove.facts`)

Reads statements that owners and infrastructure teams fill in: designation, storage and backup protection, HSM references, signing trust, data lifetime, change paths, lifecycle, supplier responses, segment responsibility, module validation, pilot results and training. Input is one `cove.facts/1` JSON document, or one CSV file per fact kind.

- Schema: `contracts/schemas/cove.facts-1.schema.json`
- CSV headers: `contracts/templates/facts/<kind>.csv`, each with a filled-in `<kind>.example.csv`
- Examples: `fixtures/facts/west`

**Verification: fixture only.** The format belongs to COVE, so there is no live system to test against. The database step after the adapter is not covered by these tests.

## Fill in a CSV template

1. Copy `<kind>.csv`. Keep the header exactly as it is, in the same order. A changed header refuses the file.
2. Put the kind in the first column of every row. It must match the template. The kind is never taken from the file name or a setting.
3. Leave a cell empty when you do not know the value. Do not write "unknown" or `0`.
4. Save as CSV (comma separated, UTF-8). Rows of empty cells are ignored. Comment lines are not supported.
5. Submit it with manifest `format` `csv` and the option `generatedAt`, for example `{"generatedAt":"2026-12-01T18:00:00Z"}`. This is when the file was prepared. It is required, because it decides which of two versions is newer.

A CSV file does not name its source. The registered source it was submitted to is used. `sourceId` may be left out of a file sent to a connection: COVE fills in that connection's code. See [sending-files-by-script.md](sending-files-by-script.md) for a file that carries another code.

## Fields

`subjectKey` is the name as the inventory has it: system, service, segment or host name, account ID or role name. For a `product` subject, `product` is also required and must equal `subjectKey`. `release` is one exact release, never a range. `reference` is a ticket, document or contract number.

| Kind | Subject types | Also required |
|---|---|---|
| `designation` | system, service | at least one attribute |
| `softwareInstall` | asset | `product` |
| `buildDependency` | product | `release`, `dependencyName` |
| `storageProtection` | system, service, asset | none |
| `signingTrust` | system, service, product | `purpose` |
| `dataLifetime` | system, service | none |
| `changePath` | product | `pathKind` |
| `productLifecycle` | product | none |
| `supplierResponse` | product | `supplier`, `response` |
| `segmentResponsibility` | serviceSegment | `party` |
| `moduleValidation` | product | none |
| `pilotResult` | service, product | `clientBuild`, `serverBuild` |
| `trainingRequirement` | role | `course` |
| `trainingAttendance` | person | `course` |
| `roleAssignment` | person | `role` |
| `vpnTunnel` | asset, system, service | `tunnelName`. See [vpn.md](vpn.md) |

The attributes of each kind are the template's columns after `evidenceState`. In JSON every attribute value is text, also numbers and booleans.

| Format | Attributes |
|---|---|
| Date `yyyy-MM-dd` | every name ending in `Date`, and `protectUntil`, `lastInventoryAt`, `testedAt`, `completedOn` |
| `true` or `false` | `highValue`, `criticalFunction`, `backupProtected`, `anchorUpdatable`, `needsOutage`, `needsSupplier`, `needsEquipment`, `fallbackObserved`, `rolledBack` |
| Whole number, no sign or leading zero, at most 9 digits | names ending in `Days`, `Years` or `Bytes`, `lifetimeSeconds`, and the three latency values in milliseconds |
| `sha256:` and 64 lower-case hexadecimal digits | `artifactDigest`, `dependencyDigest` |
| `category` | `operatingSystem`, `product`, `cryptographicProvider` |
| `party` | `customer`, `provider`. For a shared duty, write one row for each |
| `response` | `plannedUpgrade`, `supported`, `notSupported`, `noResponse`, `other` (the same words as `cove.context/1`) |
| `outcome` | `passed`, `failed`, `inconclusive` |
| `pathKind` | `configuration`, `code`, `equipment`, `supplier` |
| `purpose` | `identity`, `software`, `firmware`, `update` |
| `fips199` | `low`, `moderate`, `high` |
| `softwareType` | `cots`, `gots`, `other` |
| `hosting` | `agency`, `commercialCloud`, `governmentCloud`, `hybrid` |
| `ikeVersion` | `1`, `2` |
| `authentication` | `presharedKey`, `rsa`, `ecdsa`, `eddsa`, `mlDsa`, `slhDsa`, `publicKey`, `eap`, `other` |
| `usesPresharedKey` | `yes`, `no` |
| `postQuantumPresharedKey` | `yes`, `optional`, `no` |

Everything else is free text, up to 2000 characters.

The last nine columns of `designation`, from `criticalFunction` on, fill the reports for auditors (see [Reports](../reports.md)). A CSV file with the former header, which ends at `approvedBy`, is still accepted. So is one for `moduleValidation` that ends at `assuranceReviewer`, without `sunsetDate` and `approvedAlgorithms`. [Validated modules](../operations/changing-cryptography.md#validated-modules) says what to copy from a certificate and how it is judged.

## Evidence state

| Kind | Permitted | When left empty |
|---|---|---|
| `supplierResponse` | `claimed` | `claimed` |
| `pilotResult` | `declared`, `claimed`, `tested` | `declared` |
| All others | `declared`, `claimed` | `declared` |

`tested` must be written out, and needs both `outcome` and `testedAt`. A template can never state `installed`, `configured`, `offered` or `observed`: those come from connectors that read the system in question.

## Identity and corrections

- With an `id`, the record key is `{sourceId}/facts/{kind}/id/{id}`. Use one whenever you can.
- Without an `id`, the key is a digest of subject, product, release and the attributes below. Changing one of these creates a new fact and leaves the old one in place.

| Kind | Attributes in the key |
|---|---|
| `softwareInstall` | `architecture` |
| `buildDependency` | `artifactDigest`, `dependencyType`, `dependencyName`, `dependencyVersion` |
| `storageProtection` | `dataSet`, `medium` |
| `signingTrust` | `purpose` |
| `dataLifetime` | `dataSet` |
| `changePath` | `pathKind` |
| `productLifecycle` | `edition` |
| `supplierResponse` | `supplier`, `function` |
| `segmentResponsibility` | `party` |
| `moduleValidation` | `validationReference`, `operatingEnvironment` |
| `pilotResult` | `clientBuild`, `serverBuild`, `algorithm`, `testedAt` |
| `trainingRequirement`, `trainingAttendance` | `course` |
| `roleAssignment` | `role` |
| `vpnTunnel` | `tunnelName` |

- `validFrom` and `validTo` are not part of the key. Successive periods, a repeated course or a second responsibility of the same party therefore need their own `id`.
- Two rows of one file with the same key and different content: the first is accepted, the later one is rejected with `ambiguous_revision`.
- The revision is a digest of the mapped fields. `generatedAt` is the observation time and orders corrections, but is not part of the digest. The same row in a later file is a duplicate.
- Leaving a row out of a later file does not delete it. To end a fact, submit it again with `validTo`.

Missing inputs that planning needs are listed in the record's `Uncertainty`, for example `protectUntil: not stated`.

## How storage and signing are judged

Each algorithm gets the verdict it has everywhere else. The worst part decides the whole: not quantum-safe, weak today, not known, quantum-safe.

| Kind | Judged apart |
|---|---|
| `storageProtection` | `encryptionAlgorithm`, the cipher on the data, and `wrappingMethod`, what protects its key. AES-256 holds. RSA or ECDH around its key does not |
| `signingTrust` | `signatureAlgorithm` and `trustAnchorAlgorithm`. `anchorUpdatable` says whether that anchor can be updated |

- An empty cell is "Not known", never safe. So is a text without an algorithm in it, and one that names a classical and a post-quantum algorithm without a known name for the two together.
- `none` as `encryptionAlgorithm` means that the data is not encrypted. As `wrappingMethod` it says nothing.
- Without a `wrappingMethod`, a `keyReference` that names a key of a [key list](key-lists.md) gives the type of that key.
- `dataLifetime` with the same `dataSet` and system gives the day the data stops being secret, which is compared with the threat date.

The result stands on the page of the system, on Exposure, in All figures as numbers, and in the cryptography list (CBOM) of the system as "Stated by an owner or listed by a key service".

## What is refused

| Content | Result |
|---|---|
| Any field, attribute or column outside the contract | File refused, `malformed_document` |
| Any field, attribute or column named like a secret (`password`, `token`, `privateKey`, `pin`, `psk`, ...), at any depth | File refused, `prohibited_content` |
| A value that looks like PEM, a token, a password or an encoded key | Row rejected, `prohibited_content` |
| `keyReference`, `hsmReference`, or the name or an algorithm of a tunnel, that looks like a key: 32 or more hexadecimal digits, or long base64 | Row rejected, `prohibited_content` |
| A value in the wrong format, or an unknown kind, subject type or word | Row rejected, `invalid_value` |
| An evidence state the kind does not permit | Row rejected, `evidence_state_not_permitted` |

Messages never repeat a refused value or an unknown field name. A CSV column appears in messages as `attributes.<column>`.

A key identifier that is itself 32 or more hexadecimal digits, such as a SHA-1 key ID, is refused as well, because it cannot be told from a key. Use the key's label, or a UUID with hyphens. Recognizing secrets is best effort: a short key typed into a label is not detected.
