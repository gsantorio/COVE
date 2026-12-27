# AD CS certificate export (`adcs.export`)

Reads `cove.adcs-export/1`: metadata of the certificates that an Active Directory Certificate Services authority issued, as JSON or CSV. Nothing connects to the authority.

**Verification: fixture only.** The layout is COVE's own, not a verified vendor format. No real authority has been read. The export helper `tools/export/adcs-export.ps1` is **untested**: it was written without access to Windows and has never been run.

## What the evidence means

- A certificate is `declared`, with origin `issued`. The authority's record says that it was issued, not that anyone uses it.
- Every certificate is kept, also without a known deployment. Its `Uncertainty` says that the binding is unknown.
- A `bindings` row is a deployment that the exporting team states. It becomes a certificate use with state `declared` and method `statement`. COVE never derives one from a name. Confirming a deployment takes an observation or scan.

## File

`schema` and `exportedAt` (UTC, ending in `Z`) come first, then `certificates`, `bindings` or both. Schema: `contracts/schemas/cove.adcs-export-1.schema.json`. Example: `fixtures/adcs/west-issuing-ca.json`.

A CSV file holds one of the two lists, with the same field names as columns. Set `Format` to `csv` (or content type `text/csv`) and pass the rest as manifest options: `{"schema": "cove.adcs-export/1", "exportedAt": "...", "table": "certificates"}`. Alternative names are separated by semicolons.

| Certificate field | Goes to |
|---|---|
| `caName` (required), `serialNumber` (required) | Native key `{caName}/{serialNumber}`. The serial number is also a field of the record |
| `sha256` (required) | Fingerprint. The certificate hash column of a CA database is not SHA-256, so the exporter has to compute it |
| `subjectCommonName`, `subjectAlternativeNames`, `issuerCommonName`, `issuerSha256`, `subjectKeyAlgorithm`, `subjectKeyBits`, `subjectKeyParameters`, `signatureAlgorithm`, `notBefore`, `notAfter`, `template` | Fields of the same name. Times need a zone and are stored in UTC |
| `caName`, `requestId`, `subject`, `issuer` | `Uncertainty` text, because the shared record has no field for them |
| `status` (`issued`, `revoked`), `revokedAt`, `revocationReason` (RFC 5280 names) | `Uncertainty` text starting with `revocation:`, for the same reason. COVE cannot yet filter or alert on it |

Binding fields: `sha256`, `hostname`, `role` (`serverLeaf`, `clientLeaf`, `intermediate`, `root`) and the optional `port`.

## Revisions

- The revision is a digest of all exported fields, including those kept as text. A revocation is therefore a new revision, and the same row in a later file is a duplicate.
- `exportedAt` is the observation time and is not part of the digest.
- A certificate that returns to an earlier state, such as a released hold, has the digest of the earlier revision and is treated as a duplicate. The record then still shows the hold.
- Leaving a row out of a later file does not delete it.

## Refusals

| Content | Result |
|---|---|
| A field or column that names a secret, or key, certificate or request material | File refused, `prohibited_content` |
| Any other CSV column or document field outside the layout | File refused, `malformed_document` |
| Any other JSON row field outside the layout | Row rejected, `invalid_value` |
| A value that looks like a password, a token, PEM or an encoded certificate | Row rejected, `prohibited_content` |

Messages never repeat a value or an unknown field name. Recognizing secrets inside allowed text is best effort.

## Export helper

    .\adcs-export.ps1 -Config 'HOST\CA name' -OutFile .\ca.json

- It needs Read permission on the authority and uses the read-only view of the CA database. It exports issued and revoked certificates.
- It reads each public certificate into memory to compute the fingerprint, and writes metadata only. It never reads request bodies, archived keys or private keys.
- It accepts no other argument, refuses verbs such as `-revoke` or `-deleterow`, and does not overwrite a file. With `-WhatIf` it reads but writes nothing.
- It lists DNS and IP alternative names only, and writes no `issuerSha256`.
- Check in a lab first: the column names, the time zone of revocation dates, and how the authority stores template names.
