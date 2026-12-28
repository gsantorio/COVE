# Sending files without a person

For someone who wants a script to send files to COVE. It lists the routes that exist today and says what is missing. The full contract is `contracts/openapi/cove-v1.yaml`.

## Read this first: what is missing

**COVE has no upload key for a connection yet.** Outside a diver, a script has no supported way to sign in:

- A person signs in through a browser session. Do not put a person's session in a scheduled job.
- The API accepts a bearer token for a machine account that is bound to one connection. Only the isolated demo can issue one. COVE refuses that setting in pilot and production, and nothing in the console creates such an account.
- A diver has its own key, but it only delivers what its own script collects. It cannot carry another file.

So the routes below work today in the demo. In a real installation, use the upload on the Connections page until COVE has upload keys. The examples were written from the code; they were not run against a real installation.

## What every request needs

| Header | Value |
|---|---|
| `Authorization` | `Bearer <token>` of the machine account |
| `X-Cove-Site` | The site's code, such as `west`. COVE checks it against what the account may reach. It grants nothing |
| `Idempotency-Key` | Optional, up to 128 characters. For seven days, the same key with the same file returns the first import, and the same key with another file is refused |

`COVE_TOKEN_CONFIG` in the examples is a file with the line `header = "Authorization: Bearer <token>"`, readable by the job only. That keeps the token out of the process list.

The connection's code is in its panel on the Connections page, with a copy button. A machine account can only write to the one connection it is bound to.

Every accepted request answers `202` with the import's `id` and `statusUrl`. **Accepted is not finished.** Read `/api/v1/imports/{id}` until `status` is `succeeded`, `partial` or `failed`, and read `/api/v1/imports/{id}/errors` for the refused rows.

Uncompress files first. A `.gz` or `.zip` file is refused with `compressed_file`.

## Kinds with a one-call route

The file is checked and saved in one request. No person sees the check first.

| Kind of connection | Route | Form |
|---|---|---|
| `cyclonedx.json` | `/api/v1/ingest/cbom` | multipart |
| `tenable.nessus-xml` | `/api/v1/ingest/nessus` | multipart |
| `cove.context` | `/api/v1/ingest/context` | multipart |
| `cove.facts` | `/api/v1/ingest/facts` | multipart |
| `adcs.export` | `/api/v1/ingest/adcs` | multipart |
| `sccm.inventory-export` | `/api/v1/ingest/sccm` | multipart |
| `cipherazzi.publisher-jsonl` | `/api/v1/ingest/cipherazzi` | the file is the body |
| `cove.observations` | `/api/v1/ingest/observations` | the file is the body |

There is also `/api/v1/ingest/tenable-attachments`. No real attachment can be read yet; see [tenable.md](tenable.md).

### Multipart

`manifest` is JSON that names the connection. `file` is the file.

    # CycloneDX
    curl -fsS -K "$COVE_TOKEN_CONFIG" -H 'X-Cove-Site: west' -H 'Idempotency-Key: payroll-5.0.0' \
      -F 'manifest={"sourceCode":"CODE"}' -F 'file=@payroll.cdx.json;type=application/json' \
      https://cove.example.test/api/v1/ingest/cbom

    # Nessus
    curl -fsS -K "$COVE_TOKEN_CONFIG" -H 'X-Cove-Site: west' \
      -F 'manifest={"sourceCode":"CODE"}' -F 'file=@weekly.nessus;type=application/xml' \
      https://cove.example.test/api/v1/ingest/nessus

    # Supplier and certificate context
    curl -fsS -K "$COVE_TOKEN_CONFIG" -H 'X-Cove-Site: west' \
      -F 'manifest={"sourceCode":"CODE"}' -F 'file=@context.json;type=application/json' \
      https://cove.example.test/api/v1/ingest/context

    # An owner template as CSV. generatedAt says when it was prepared
    curl -fsS -K "$COVE_TOKEN_CONFIG" -H 'X-Cove-Site: west' \
      -F 'manifest={"sourceCode":"CODE","format":"csv","options":{"generatedAt":"2026-12-01T18:00:00Z"}}' \
      -F 'file=@designation.csv;type=text/csv' \
      https://cove.example.test/api/v1/ingest/facts

    # AD CS, the JSON the export script writes
    curl -fsS -K "$COVE_TOKEN_CONFIG" -H 'X-Cove-Site: west' \
      -F 'manifest={"sourceCode":"CODE"}' -F 'file=@ca.json;type=application/json' \
      https://cove.example.test/api/v1/ingest/adcs

    # Configuration Manager as CSV. State which classes were collected
    curl -fsS -K "$COVE_TOKEN_CONFIG" -H 'X-Cove-Site: west' \
      -F 'manifest={"sourceCode":"CODE","format":"csv","options":{"schema":"cove.sccm-inventory/1","exportedAt":"2026-12-01T04:30:00Z","collectedClasses":["v_GS_OPERATING_SYSTEM","v_GS_INSTALLED_SOFTWARE"],"unavailableClasses":["v_GS_COVE_CRYPTO_PROVIDER"]}}' \
      -F 'file=@inventory.csv;type=text/csv' \
      https://cove.example.test/api/v1/ingest/sccm

### The file as the body

    # Cipherazzi events, one JSON object on each line. The header names the connection
    curl -fsS -K "$COVE_TOKEN_CONFIG" -H 'X-Cove-Site: west' -H 'X-Cove-Source: CODE' \
      -H 'Content-Type: application/x-ndjson' --data-binary @cipherazzi.jsonl \
      https://cove.example.test/api/v1/ingest/cipherazzi

    # Observations. sourceId inside the file must be the connection's code
    curl -fsS -K "$COVE_TOKEN_CONFIG" -H 'X-Cove-Site: west' \
      -H 'Content-Type: application/json' --data-binary @observations.json \
      https://cove.example.test/api/v1/ingest/observations

## Kinds that need two calls

These have no one-call route. Send the file to be checked, wait for `previewed`, then save it.

| Kind of connection | Format |
|---|---|
| `zeek.ssl-log` | `ssl.log` or `x509.log`, uncompressed |
| `aws.cloudtrail` | JSON, uncompressed. See [cloudtrail.md](cloudtrail.md) |
| `openssh.sshd-journal` | Lines of `journalctl -o json`. See [sshd.md](sshd.md) |
| `x509.certificate-bundle` | PEM or DER |
| `strongswan.swanctl` | Text, as in [vpn.md](vpn.md) |
| `cloud.key-list` | JSON, as in [key-lists.md](key-lists.md) |
| `osquery.results` | JSON or log lines, see [osquery.md](osquery.md) |
| `defender.vulnerability-export` | JSON or CSV, with the option `exportedAt`, see [defender.md](defender.md) |
| `cmdb.snapshot` | JSON, or one CSV file per table with the options in [cmdb.md](cmdb.md) |

    file=ssl.log   # or certificates.pem, or cmdb.json
    cove() { curl -fsS -K "$COVE_TOKEN_CONFIG" -H 'X-Cove-Site: west' "$@"; }
    url=https://cove.example.test/api/v1

    id=$(cove -F 'manifest={"sourceCode":"CODE"}' -F "file=@$file" "$url/imports/preview" | jq -r .id)
    while run=$(cove "$url/imports/$id"); status=$(jq -r .status <<<"$run"); [ "$status" = queued ] || [ "$status" = running ]; do sleep 2; done
    # Look before you save: stop when the check failed or accepted nothing.
    [ "$status" = previewed ] && [ "$(jq .counts.accepted <<<"$run")" -gt 0 ] || { echo "$run" >&2; exit 1; }
    cove -X POST "$url/imports/$id/commit"

The same two calls work for every kind above that uses multipart.

## The connection's code inside a file

Owner facts, context and observation files in JSON can carry a `sourceId`.

| In the file | Upload on the page (checked by a person first) | One-call route |
|---|---|---|
| No `sourceId` | COVE fills in the code of the connection | Filled in for facts and context. `/ingest/observations` refuses the file, because the file is the only thing that names the connection |
| The code of this connection | Accepted | Accepted |
| A code this site does not have | COVE uses the code of the connection | Every record is refused |
| The code of another connection of the site | Every record is refused | Every record is refused |

The site never comes from a file.

## Files on a signed medium

`/api/v1/ingest/offline-package` takes a signed package for sites without a network link. A person has to present it, so it is not a way to work without one. See [offline-packages.md](../offline-packages.md).
