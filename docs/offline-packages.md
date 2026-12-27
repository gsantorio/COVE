# Signed offline packages

An offline package carries evidence files from a disconnected site to COVE. Its origin and integrity are verified before any file reaches staging. The library is `src/Cove.Offline`, the command-line tool is `tools/Cove.OfflineTool`, and the manifest schema is `contracts/schemas/cove.offline-package-1.schema.json`.

Status: the library and tool are tested with synthetic files on Linux. The import path does not call them yet.

## Format
A ZIP container with exactly these entries:

| Entry | Content |
|---|---|
| `manifest.json` | The signed statement, schema `cove.offline-package/1` |
| `manifest.sig` | Detached signature over the exact bytes of `manifest.json`, raw binary |
| `files/<relative path>` | The evidence files, each listed in the manifest |

| Manifest field | Meaning |
|---|---|
| `packageId` | UUID, accepted once |
| `site` | Code of the site the evidence was collected at |
| `origin.sourceCode`, `origin.label` | Source instance code registered in COVE, and free text for people |
| `destination.instance`, `destination.site` | The COVE instance and site the package is meant for |
| `createdAt` | UTC with a literal `Z` |
| `signing.keyId`, `signing.algorithm` | Which key signed, and how |
| `files[]` | `path`, `adapterKind`, optional `schemaVersion`, optional `sourceCode` (overrides the origin's), `recordCount`, `length`, `sha256` |

Unknown, duplicate, missing and null members are refused. File names use ASCII letters, digits, `.`, `-`, `_` and inner spaces, up to 240 characters. A name part cannot start with a dot, end with a dot or space, or be a Windows device name. Folder entries, ZIP64, archive comments and data after the archive are refused.

## Signature algorithm
The algorithm is a named field. This release implements one: `ecdsa-p384-sha384`, ECDSA on P-384 with SHA-384 and a DER signature.

**The package signature is classical today.** It does not protect against an attacker with a cryptographically relevant quantum computer, who could forge packages for any key still trusted at that time. The signature protects origin at the moment of transfer, not confidentiality, so signatures recorded today do not expose data later. They do lose value as long-term proof of origin.

It was chosen because the base class library supports it on Linux, Windows and macOS with no added package, and common tools can check it:

    openssl dgst -sha384 -verify public.pem -signature manifest.sig manifest.json

To add an algorithm such as ML-DSA when the platform offers it, implement `ISignatureAlgorithm` and `IPackageSigner`, and add the first to `SignatureAlgorithms`. The format does not change: signatures up to 64 KiB fit. A trusted key is bound to one algorithm, so a package cannot choose a weaker one for an existing key. Older releases refuse the new algorithm with `algorithm_unsupported`; update receivers before senders.

## Verification order
The first failure stops the run. Later checks are reported as `not_run`.

| Check | What must hold | Failure codes |
|---|---|---|
| `container` | A plain ZIP within the size and entry limits | `package_too_large`, `package_malformed`, `too_many_files` |
| `entry_names` | Safe names below `files/`, no duplicates ignoring case, regular files only | `path_unsafe`, `entry_outside_files`, `duplicate_name`, `link_entry` |
| `manifest_present` | Manifest and signature exist and are small enough | `manifest_missing`, `signature_missing`, `manifest_too_large` |
| `signing_key` | Key is trusted, not revoked, inside its validity period, and registered for this algorithm | `key_unknown`, `key_revoked`, `key_expired`, `key_not_yet_valid`, `algorithm_unsupported`, `algorithm_mismatch`, `manifest_invalid` |
| `signature` | Signature matches the manifest bytes | `signature_invalid` |
| `manifest` | Document matches its schema and the limits | `schema_unsupported`, `manifest_invalid`, `path_unsafe`, `entry_outside_files`, `duplicate_name`, `file_too_large`, `total_too_large`, `too_many_files` |
| `origin` | Key is authorized for `site` | `origin_not_authorized` |
| `destination` | Key is authorized for the destination, and it equals this instance's identity | `destination_not_authorized`, `destination_mismatch` |
| `creation_time` | Not in the future, not too old, inside the key's validity period | `created_in_future`, `package_too_old`, `created_outside_key_validity` |
| `replay` | Package ID was never accepted | `package_replayed` |
| `file_list` | Listed files and entries are the same set | `file_missing`, `file_not_listed` |
| `file_content` | Length, SHA-256, size and compression limits, counted on the bytes produced | `length_mismatch`, `hash_mismatch`, `file_too_large`, `total_too_large`, `compression_ratio` |
| `staging` | Files moved into place in one step | `staging_conflict` |

Before the signature is verified, only the key ID and algorithm are read from the manifest.

Files are checked in a private folder, `.incoming-<random>`, inside the staging directory. When every check has passed, the package ID is recorded and the folder is renamed to `<package ID>/`. A refused package leaves nothing behind. After a crash:

- A leftover `.incoming-*` folder is unverified. Delete it; never import from it.
- If the process died between recording the ID and the rename, the package is refused as a replay. Ask the sender for a new package, or remove that ID's replay record after confirming that staging does not hold it.

## Limits and defaults

| Setting | Default |
|---|---|
| Container size | 576 MiB |
| All files, uncompressed | 512 MiB |
| One file, uncompressed | 64 MiB, the default `Cove:Limits:MaxUploadBytes` |
| Files | 1000 |
| Compression ratio | below 100, applied once a file has produced more than 1 MiB |
| Manifest, signature | 1 MiB, 64 KiB |
| Maximum age | 30 days |
| Clock skew for future dates | 5 minutes |

The builder applies the same limits. It stores very compressible files without compression so that the receiver does not take them for a ZIP bomb. Verification needs free disk space for the container plus its uncompressed files.

## Trust store
A JSON file, or a directory whose `*.json` files are read together. Example: `fixtures/offline/trust-store.example.json`.

| Field | Meaning |
|---|---|
| `keyId` | Unique across the store |
| `algorithm` | The only algorithm this key may be used with |
| `publicKey` | SubjectPublicKeyInfo DER, base64 |
| `originSites` | Site codes the key may sign for |
| `destinations` | `instance` and `site` pairs it may address. There are no wildcards |
| `notBefore`, `notAfter` | Validity period, UTC. `notAfter` is the first moment the key is refused |
| `revoked` | `true` refuses every package signed by the key |
| `comment` | Optional |

- Whoever can write to the trust store decides what COVE accepts. Restrict write access, review changes, and mount it read-only for the service.
- Compare a new key's fingerprint with the sending site over a separate channel before adding it. The trust entry does not prove who sent it.
- One invalid entry makes the whole store unusable, so a mistake cannot silently drop a revocation.
- Private keys never belong here. The loader refuses PEM private keys, files with key extensions, and `publicKey` values that are not public keys.
- A loaded store does not change. Load it for each package so that a revocation takes effect.

### Key rotation
1. Create the new key at the sending site, with a new key ID.
2. Add its entry to every receiving trust store. Both keys are now valid.
3. Switch the sender to the new key.
4. Wait until packages signed with the old key have arrived. An expired key is refused even for packages created before it expired.
5. Set the old entry's `notAfter`, or remove the entry.

If a key is exposed, set `revoked` to `true` at once and keep the entry. This also refuses honest packages in transit; have them signed again. Review packages accepted earlier under that key: staged packages keep their manifest and signature.

### Where private keys live
`cove-offline keygen` writes an unencrypted PKCS #8 file with mode 0600 for labs and tests. On Windows the file inherits its folder's access list. In production, hold the key in a hardware module or managed key store and implement `IPackageSigner` for it.

## What is protected
| Protected | Not protected |
|---|---|
| Any change to the manifest or a file | Confidentiality: files are not encrypted. Encrypt the medium |
| Which site and destination a key may name | A sender who signs false evidence. The signature shows who sent it, not that it is true |
| Accepting a package twice | A package that never arrives, or arrives late. COVE sees only what is delivered |
| Path traversal, links, ZIP bombs | Malicious content inside a correct file. The adapters still validate it |
| | `recordCount` and `adapterKind`: signed statements by the sender, not checked against the contents |

## Command line

    cove-offline keygen --private-key west.key --trust-entry west.json --site west --destination hq/west
    cove-offline build --private-key west.key --key-id KEY_ID --site west --source cmdb-west \
      --label "Isolated west plant" --destination hq/west --out west.zip \
      --file cmdb-snapshot.json --kind cmdb.snapshot --records 55
    cove-offline inspect west.zip
    cove-offline verify --trust trust/ --instance hq --site west --replay replay/ --staging staging/ west.zip

`inspect` shows what a package claims and verifies nothing. `verify` without `--staging` stages and records nothing; without `--replay` it says that replay was not checked.

| Exit code | Meaning |
|---|---|
| 0 | Success |
| 1 | Package refused |
| 2 | Usage error |
| 3 | File, key or trust store problem |

## Calling the verifier from the import path

```csharp
var verifier = new PackageVerifier(TrustStore.Load(trustPath), replayStore);
var result = await verifier.VerifyAndStageAsync(stream, new VerifyOptions
{
    Identity = new PackageDestination { Instance = configuredInstanceCode, Site = scopedSiteCode },
    StagingDirectory = stagingPath,
}, ct);
```

`result.Accepted` is the decision, `result.Checks` the report and `result.Failure` the first failed check. `result.Manifest` is set once the signature is verified, also when a later check fails, so it can be audited. `result.Staged.Files` gives `FullPath`, `SourceCode`, `AdapterKind`, `SchemaVersion`, `RecordCount`, `Length` and `Sha256` per file. A refused package is a result. An exception means that the disk, replay store or input failed; staging is clean in that case too.

The caller must:

1. Take `Identity` from COVE's configuration and the caller's site scope, never from the package.
2. Look up each `SourceCode` within that site and refuse the file when no such source is registered or its adapter differs from `AdapterKind`. The manifest never creates a source or selects a site.
3. Pass `Sha256` and `RecordCount` to the import as `FileManifest.ExpectedSha256` and `ExpectedRecords`.
4. Audit the package ID, key ID, `ManifestSha256` and every check, for refused packages too.
5. Delete the staged folder only after every file is durably queued. The package ID stays recorded, so a retry must start from the staged folder.

`DirectoryReplayStore` suits processes that share one local directory. Several replicas need one shared store: implement `IReplayStore` on the database with a unique key on the package ID. Keep replay records at least as long as the maximum age plus the clock skew.
