# Cipherazzi Publisher events (`cipherazzi.publisher-jsonl`)

Reads UTF-8 JSONL files of `cipherazzi.event/1` events, one JSON object per line. This is the secondary Cipherazzi path; the Relay database reader is separate. Syslog framing is not handled here.

The Publisher writes no file itself. It sends to the Windows event log or to a syslog server (`docs/Publishing.md` at the commit below). Save the events from there, one JSON body on each line; the console shows the command under Connections, Cipherazzi.

## Compatibility

| Upstream | Pinned at | Journal schema | Event schema | Verification |
|---|---|---|---|---|
| Cipherazzi v1.4 (`NoMoreFood/Cipherazzi`) | commit `a22ef216d0a091ac294f5dede2505ce275d8b127` | 6 | `cipherazzi.event/1` | **Fixture only.** Synthetic files written by COVE. No output of a real Publisher has been read; live verification is pending. |

Field names and meanings were read from the upstream documentation and source at that commit (`Journal.cs`, `Event.schema.json`, `JournalWriter.cpp`, `EndpointCorrelation.cpp`, `Crypto.cpp`, `Engine.cpp`, `Telemetry.cpp`, `Model.cpp`). No upstream code, schema or fixture is copied. COVE's checks are described in `contracts/schemas/cipherazzi.event-1.cove-profile.schema.json`.

## Privileges

Read access to the exported file only. COVE does not touch the capture journal, the monitored host or the Relay, and never acknowledges or advances anything upstream.

## Identity and revisions

| Event type | COVE record | Native key |
|---|---|---|
| `connection` | flow | `{database_id}/{run_id}/{flow_id}` |
| `endpoint` | endpoint report | `{database_id}/{run_id}/endpoint/{id}` |
| `health` | capture health | `{database_id}/{run_id}/health` |
| `policy` | upstream policy result | `{database_id}/policy/{event id}` |

- The revision is the envelope `revision`. It is a journal revision, comparable only within one `database_id`, and never with a Relay revision.
- The upstream event `id` is derived from the database, revision, type and row. Native key plus revision therefore identifies the same delivery, so a retransmitted event is a duplicate.
- The content digest leaves out the event `id`, revision and line number. An updated snapshot with a later `last_us` has a new digest, because its content changed.
- Omission never deletes anything.

## Connection mapping

| COVE field | Publisher field | Notes |
|---|---|---|
| ObservedAt, FirstSeen | `first_us` | Exact microseconds. `timestamp_us` is used, with a reason, when `first_us` is absent |
| LastSeen | `last_us` | |
| Computer | `computer` | The sensor host. It does not identify the remote process |
| Source and destination address, port | same names | A value that is not an IP address is withheld with a reason. Port 0 means no port |
| Transport | `evidence.transport` | |
| Protocol | `protocol` | Kept verbatim, for example `TLS 1.3` or `SSH 2.0`. It is not always TLS |
| ProtocolVersion | `evidence.dtls_version`, `tls_version` | Wire value as text, for example `1.3` |
| Sni, Alpn, ConnectionState | `sni`, `selected_alpn`, `state` | |
| CipherSuiteId, CipherSuiteName | `cipher_id`, `cipher_name` | ID as `0x1302` |
| SelectedGroup, SelectedGroupId | `group_name`, `evidence.selected_group_id` or `group_id` | ID as `0x11EC` |
| KeyExchange, Encryption, KeyBits | same names | |
| Authentication | `authentication` | Text starting with `Encrypted` becomes unknown plus the `encryptedAuthentication` flag |
| HandshakeSignature | `evidence.handshake_signature` or `signature_scheme` | Never inferred from a certificate or cipher |
| CertificateSha256 | `certificate_sha256` | |
| Source and destination process | `*_process`, `*_path`, `*_pid` | Always flagged `processBestEffort` |
| ObservedRole | derived | `client` when only the source process is known, `server` when only the destination process is known, otherwise `unknown` |

Capture quality flags: `truncated` (envelope `truncated`), `metadataUnavailable`, `partialNegotiation` (a TLS negotiation without a cipher, or without a group where one was expected), `resumedSession` (a pre-shared key was selected; resumption and external keys cannot be told apart), `encryptedAuthentication`, `processBestEffort`.

## What counts as confirmed completion

A visible ClientHello and ServerHello show a negotiation. They do not show that the handshake finished, because the end of a TLS 1.3 handshake is encrypted. COVE reports `endpointConfirmed` only when the collector matched an endpoint's own report to that connection. Two published fields carry this:

- `evidence.handshake_confirmation`: a summary with fixed wording.
- `evidence.endpoint_confirmations`: up to 16 matched reports, each with `success`. The Publisher drops this list when it exceeds 2,048 characters, so the summary has to stand on its own.

| Evidence, in order of precedence | HandshakeCompletion |
|---|---|
| `Endpoint confirmed completion`, or no summary and every listed report succeeded | `endpointConfirmed` |
| `Endpoint confirmed failure`, or no summary and every listed report failed | `failed` |
| `Conflicting endpoint outcomes`, or summary and list disagree | `unknown`, with a reason |
| A visible alert other than those below | `failed` |
| State `ssl2_error` or `ssh_no_common_algorithm` | `failed` |
| A server selection was seen (state, cipher or group) | `unconfirmed` |
| Anything else, such as a ClientHello only | `unknown` |

- Alerts `close_notify`, `user_canceled`, `unrecognized_name` and `100` (no renegotiation) do not by themselves prove failure.
- Reports with protocol `Raw` describe application-level encryption, and are ignored for completion.
- Unknown summary wording confirms nothing.
- A separate `endpoint` event never confirms a flow. The Publisher does not export the matched flow ID, so `CorrelatedFlowId` stays empty and the pipeline must not guess the link.

**Peer verification** comes from `peer_verified` in the successful reports. Upstream writes `1`, `0` or `-1` (not reported); booleans are also accepted. The client's decision is preferred over a server's statement about its client. Disagreement is `unknown`.

## Other event types

- **endpoint**: provider, kind, result, peer, port, protocol, cipher, `evidence.success`, `peer_verified`, `group_id` and `signature_scheme`. The result text is kept but never interpreted. The group's public name is looked up from its numeric ID; the signature scheme stays numeric.
- **health**: status, process status, start and stop times, and all published counters under their upstream names. An absent counter is recorded as uncertainty, not as zero.
- **policy**: attributed input only. It is never a COVE assessment.

## Refusals

| Situation | Outcome |
|---|---|
| First line is not a JSON object, or is not a Cipherazzi event | Document refused |
| Any invalid UTF-8 | Document refused (`malformed_document`) |
| Every row has an unsupported schema version | Document refused (`unsupported_schema`), after the rows were reported |
| Incomplete final line, fewer rows than the manifest states, or digest mismatch | Document refused (`interrupted_transfer`) |
| File or row-count limit exceeded | Document refused (`limit_exceeded`) |
| A line over 32 KiB (the Publisher's own limit is 16 KiB), an overlong value or excessive nesting | Row rejected (`limit_exceeded`) |
| Bad JSON, duplicate property names, missing or mistyped fields | Row rejected |
| Control characters in optional text, such as a forged SNI | Value withheld with a reason; the flow still counts |

A document can be refused after rows were already yielded, because the file is streamed. The pipeline must publish nothing until the read completes. When resuming, the earlier rows are trusted and skipped, but the whole file is still counted and hashed.

Optional setting `databaseIds` lists the journals a source may deliver. It takes effect when passed as the manifest options; other journals are rejected with `source_identity_changed`.

## Known limits of this feed

- Offered groups are not published, so `OfferedGroups` is always empty. Use the Relay path for offers.
- Capture loss is known only per capture run, from `health` events. The adapter does not copy it to flows.
- Intermediate updates can be coalesced upstream, and a snapshot can precede its completion or certificate evidence.
- TLS 1.3 certificates and handshake signatures are normally invisible to packet capture.
- Two sensors can observe the same connection. COVE keeps them as separate observations.
