# Fixtures

Everything here is synthetic. People, hosts, identifiers and certificate fingerprints are invented. Names use `example.test` and addresses use documentation ranges. No file came from a real Cipherazzi, ServiceNow or other system, so passing these fixtures is not live verification.

## Regenerate

    python3 fixtures/payroll/generate.py   # rewrites every generated file
    fixtures/payroll/check.sh              # regenerates to a temporary directory and compares bytes

Python 3.10 or later, standard library only. The clock is fixed and identifiers are hashes of labels. Edit the generator, never the output.

## `payroll/`: Baseline A, 2026-12-01 UTC

| File | Content |
|---|---|
| `west/cmdb-snapshot.json` | Payroll and Timekeeping: applications, services, gateway, two application servers, workstations `ws-011` to `ws-020`, OpenJDK installs, relationships and service segments |
| `west/cipherazzi-baseline-a.jsonl` | 26 events from nine sensors, each with its own journal: 9 connections, 7 endpoint reports, 9 health events and 1 policy result |
| `west/observations-flow-042.json` | The documented request body of `cove.observations/1`. It is the tenth Payroll flow |
| `west/cipherazzi-replay.jsonl` | One retransmitted event (`ws-011`) and one later snapshot of an existing flow (`ws-012`) with unchanged metric fields. Import it twice |
| `west/cipherazzi-ambiguous.jsonl` | A flow from `ws-099`, which the CMDB does not list, and a flow to a server name no endpoint has. Both must stay visible as unresolved |
| `east/cmdb-snapshot.json` | Benefits Portal, a different service that reuses the hostname `payroll.example.test` |
| `east/cipherazzi-east.jsonl` | Two classical flows to that hostname, one of them confirmed. They must never reach west totals |
| `expected.json` | Expected counts, rates and native keys, given its `importOrder` |

| Workstation | Selected group | Completion | Java release |
|---|---|---|---|
| `ws-011` to `ws-015` | X25519MLKEM768 | endpoint-confirmed | 21.0.5 |
| `ws-016` | X25519MLKEM768 | unconfirmed | 21.0.5 |
| `ws-017` (observation batch) | X25519 | unknown | 17.0.9 |
| `ws-018`, `ws-019` | X25519 | endpoint-confirmed | 17.0.9 |
| `ws-020` | none visible, truncated event | unconfirmed | 21.0.5 |

Three deliberate departures from what a real collector would show:

- A certificate fingerprint is present although TLS 1.3 normally hides it from packet capture.
- `key_exchange` is empty on hybrid flows. The collector would repeat the group name there, but the secret scanner mistakes that for a credential.
- The link between Java releases and groups is invented for the scenario. It says nothing about real OpenJDK versions.

## `code/`

`example-payroll.zip` is a made-up project of ten small files, with three dependency files, and `example-payroll-earlier.zip` is the same project before it had a quantum-safe key exchange. `tools/sample-data.sh` uploads both as Ana Reyes, the earlier one first, so the demo has one project in West, "Example payroll (synthetic)", with two reviews and what changed between them. The repository address it gives is made up. No line in the files holds a key or a password. `python3 fixtures/code/generate.py` writes both again with the same bytes; edit that file, never a zip.

## `malformed/`

One directory per connector. `expected.json` lists the outcome of every file under the default limits: either a document error, or accepted and rejected rows. Coverage: malformed JSON, missing field, incompatible version, invalid UTF-8, oversized line, duplicate, late correction, interrupted transfer, and unlisted fields with planted values that must never appear in output.

## `vpn/`

Invented output of strongSwan's `swanctl --list-sas` and `--list-conns`, in the layout of its own source. `malformed/` holds files that must be refused, some with invented secrets that must never appear anywhere. `generate.py` writes them and `check.sh` compares.

## `zeek/` and `certificates/`

`zeek/ssl.tsv` and `zeek/ssl.jsonl` are the same ten invented handshakes in Zeek's two layouts, and `zeek/x509.jsonl` is one invented certificate entry. `certificates/bundle.crt` holds two real but meaningless certificates from a throwaway authority whose keys were deleted. `certificates/time-left.json` lists certificates by days left and the step each belongs to; the console and the server test the same list. These files are written by hand and have no generator.

`zeek/real/ssl.tsv` and `zeek/real/x509.tsv` were written by a real sensor, Zeek 9.0.2 (the `zeek/zeek:lts` image), on 2026-12-24. It watched one private container network on which five test handshakes were made with OpenSSL 3.5 against a throwaway server: X25519MLKEM768, X25519 and secp256r1 under TLS 1.3, and an ECDHE and an RSA key transport handshake under TLS 1.2. The addresses are that container network's, the certificate is self-signed for `zeek-test.example`, and its key was deleted with the container. Nothing else was on that network.

## `identity/`

SAML metadata, an OpenID configuration, its key set and the DNSSEC records of `example.test`, all made up. They hold public halves only, and every key number is a hash of a label, so no private key exists for any of them. The certificate is the first one of `certificates/bundle.crt`. `python3 fixtures/identity/generate.py` writes them, and `check.sh` compares.

## `cloudtrail/` and `sshd/`

`cloudtrail/cloudtrail.json` holds eight invented calls in the layout of AWS's published examples, and `sshd/journal.jsonl` five invented journal lines around the warning in the source of OpenSSH 10.6. Values marked `PLANTED`, and the account number `111122223333` that AWS uses in its own examples, must never be stored. Each directory has a `generate.py`, and `check.sh` proves the file is what it writes.

## `cmdb/`

`table-api-export.json` is what `tools/export/cmdb-export.sh` wrote from an invented Table API answer. It shows the shape of the output, not a real instance.

## `tls-tools/`

Results of testssl.sh (flat and structured) and of sslyze 7 for servers under `example.test`, all made up: no tool ran. The shape follows the sources of the tools, see [`docs/connectors/tls-test-tools.md`](../docs/connectors/tls-test-tools.md). The certificates are those of `certificates/bundle.crt`. `python3 fixtures/tls-tools/generate.py` writes them, and `check.sh` compares.
