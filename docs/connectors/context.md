# Context evidence file (`cove.context`)

Reads the COVE-owned `cove.context/1` file: supplier statements and public certificate metadata, for sources that have no connector yet. Schema: `contracts/schemas/cove.context-1.schema.json`. Example: `fixtures/context/payroll-context-west.json`.

**Verification: fixture only.** The format belongs to COVE, so there is no live system to test against.

## What the evidence means

- A supplier statement is `claimed`. It never changes observed use.
- A certificate is `declared`, with origin `issued` (from the issuing authority's records) or `declared` (stated by someone else). It implies no deployment and no binding to a service, and every record says so in `Uncertainty`. The origin is the sender's word.

## Mapping

| Record | Native key | Required fields |
|---|---|---|
| `supplierStatement` | `{sourceId}/supplierStatements/{statementId}` | `statementId`, `supplier`, `product`, `statementKind` |
| `certificate` | `{sourceId}/certificates/{sha256}` | `sha256`, `origin` |

- Optional statement fields: `release`, `targetRelease`, `committedDate`, `capability`, `reference`, `followUpDate`. `statementKind` is `plannedUpgrade`, `supported`, `notSupported`, `noResponse` or `other`.
- Optional certificate fields: `subjectCommonName`, `subjectAlternativeNames`, `issuerCommonName`, `issuerSha256`, `serialNumber`, `notBefore`, `notAfter`, `subjectKeyAlgorithm`, `subjectKeyBits`, `subjectKeyParameters`, `signatureAlgorithm`, `template`.
- The revision is a digest of the mapped fields. `generatedAt` is the observation time and orders corrections, but is not part of the digest. The same row in a later file is a duplicate.
- Leaving a row out of a later file does not delete it.

## Rules

- `schema`, `sourceId` and `generatedAt` come before both lists, so the file can be streamed. `generatedAt` must be UTC and end in `Z`.
- Dates use `yyyy-MM-dd`. Certificate times need a zone.
- Unlike the observations batch, a field outside the allowlist is an error. In a row it rejects the row with `invalid_value`. At document level it refuses the file with `malformed_document`.

| Prohibited content | Result |
|---|---|
| A row field named like key or certificate material (`pem`, `der`, `privateKey`, `body`, ...), at any depth | Row rejected, `prohibited_content` |
| Any value that looks like PEM, an encoded certificate, a token or a password | Row rejected, `prohibited_content` |
| Such a field at document level | File refused, `prohibited_content` |

Messages never repeat a value or an unknown field name. Recognizing secrets inside allowed text is best effort.

`sourceId` may be left out of a file sent to a connection: COVE fills in that connection's code. See [sending-files-by-script.md](sending-files-by-script.md) for a file that carries another code.
