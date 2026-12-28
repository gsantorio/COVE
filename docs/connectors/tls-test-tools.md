# Results of testssl.sh and sslyze (`tls.test-tools`)

Reads the JSON a person's own run of testssl.sh or sslyze wrote. A server tested this way gets the same verdict, the same certificate facts and the same "What it takes" as one the network scan tested. COVE starts neither tool and connects to nothing.

**Verification: fixture only.** Tested with synthetic files written in the shape the sources of the tools give. No file of a real run has been read.

## Which versions

| Tool | Read | Tests quantum-safe groups |
|---|---|---|
| testssl.sh | 3.2 and 3.3, `--jsonfile` and `--jsonfile-pretty` | Groups found: since 3.2.0. None found: since 3.2.3, and read from `--jsonfile-pretty` only. The finding is `FS_KEMs` |
| sslyze | 6 and 7, `--json_out` | Since 7.0.0 of November 29, 2026, the check `supported_groups`. Version 6 tests elliptic curves only, so its servers show as not tested |

## Run the test

Test only servers you may test.

    testssl.sh --protocols --fs --server-defaults --jsonfile-pretty results.json www.example.test:443

    sslyze --json_out=results.json www.example.test:443

For Remote Desktop, which the network scan does not speak, sslyze has `--starttls=rdp`:

    sslyze --starttls=rdp --json_out=results.json host.example.test:3389

Prefer `--jsonfile-pretty` to `--jsonfile`: the flat file states neither the version of the tool, nor its command, nor the time of the test. Without the command, "none found" settles nothing, because the tool may have run with `--ssl-native`. For the time, the console sends the day the file was last saved, which changes when the file is edited, and the result says so. A script states it as `testedAt` in the `options` of the manifest.

Do not use `--severity`. It leaves lines out, and a line that is missing settles nothing.

## What is read

| From | Read |
|---|---|
| testssl.sh | `SSLv2`, `SSLv3`, `TLS1`, `TLS1_1`, `TLS1_2`, `TLS1_3`, `FS_KEMs`, `FS_ECDHE_curves`, `DH_groups`, `cert`, `intermediate_cert`. From the structured file also `version`, `startTime`, and from `Invocation` only whether it holds `--ssl-native` or `--basicauth` |
| sslyze | `supported_groups` or `elliptic_curves`, `is_tls_version_supported` of each version, `highest_tls_version_supported`, each certificate chain as PEM, the name sent and the STARTTLS protocol |

Every other line or check is counted on the result: "5 of 16 lines about this server were not read". A known finding with a text that is not known settles nothing, and the result names it.

## What the evidence means

- **Offered.** The server took a quantum-safe group when the tool asked. Not that anyone uses it.
- **Not quantum-safe.** The tool tried such groups and the server refused all, or the server speaks at most TLS 1.2. The second needs a line that says TLS 1.3 is not offered, or the newest version as sslyze states it.
- **Not tested.** No answer about groups in the file: another version of the tool, a check that was not run or that failed, or a filter. testssl.sh 3.2.0 to 3.2.2 says nothing when it found none. With `--ssl-native`, testssl.sh tries only what the OpenSSL of that computer knows, so "none found" counts as not tested. A flat file does not say whether that option was set, so there it counts as not tested too.
- **Several certificates.** A server can have one with an RSA key beside one with an ECDSA key. Each one in the file is kept, up to eight, with its authorities.
- A private address is known by its address, as in the network scan. A public one is known by the name that was tested, because its address can change and be shared.
- A name tested at several addresses keeps the least good result, and says so.
- Neither tool states which group the server prefers. That stays unknown.
- A server the tool could not reach gets no record. It is listed among the rejected rows of the import.

## What is refused

| Content | Result |
|---|---|
| `--basicauth` in the command that testssl.sh writes into its file, or a proxy password in a file of sslyze | File refused whole, `prohibited_content` |
| A private key anywhere in the file | File refused whole, `prohibited_content` |
| Another version of either tool, or another JSON file | `unsupported_schema` |
| A flat file without `testedAt`, or a file without the time of the test | `missing_field` |

The command line, the name of the computer the tool ran on and the settings of the tool are not kept with the results.

## Sources

All read on 2026-12-27, unless a row names another day.

| What | Address |
|---|---|
| testssl.sh 3.2.5 and 3.3dev: how findings, files and groups are written | https://github.com/testssl/testssl.sh, `testssl.sh` on the branches 3.2 and 3.3dev |
| testssl.sh 3.2.0 to 3.2.5: which release writes that it found no group, how several certificates are numbered, and the warning about `--ssl-native`. Read on 2026-12-28 | https://github.com/testssl/testssl.sh, `testssl.sh` at each tag |
| testssl.sh: options and the form of the files | https://github.com/testssl/testssl.sh, `doc/testssl.1.md` |
| testssl.sh: a result the project itself compares with | https://github.com/testssl/testssl.sh, `t/baseline_data/default_testssl.csvfile` |
| sslyze 7.0.0: the protocols of `--starttls`. Read on 2026-12-28 | Same address, `sslyze/cli/command_line_parser.py` and `sslyze/connection_helpers/opportunistic_tls_helpers.py` |
| testssl.sh 3.0.9 has no `FS_KEMs` | The script of that version, same address |
| sslyze 7.0.0 and 6.3.1: models of the results, and an example file | https://github.com/nabla-c0d3/sslyze, `sslyze/json`, `sslyze/plugins`, `tests/json_tests/sslyze_output.json` |
