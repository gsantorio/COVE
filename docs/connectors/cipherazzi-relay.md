# Cipherazzi Relay database (`cipherazzi.relay-sqlserver`)

Reads the central Cipherazzi Relay database on SQL Server. This is the primary Cipherazzi path. The adapter only issues parameterized `SELECT` statements. It creates nothing in the Relay database, registers no replication consumer and acknowledges nothing.

## Compatibility

| Upstream | Pinned at | Schema version | Verification |
|---|---|---|---|
| Cipherazzi v1.4 (`NoMoreFood/Cipherazzi`) | commit `a22ef216d0a091ac294f5dede2505ce275d8b127` | 6 | **Fixture only.** SQL Server 2022 with a synthetic database written by COVE (`fixtures/relay`). Never run against a live Relay database, or one filled by a real Relay. |

Table, column and JSON names were read from upstream source at that commit: `Replication.cs`, `DatabaseSource.cs`, `CertificateInventory.cs`, `PolicyEvaluator.cs`, `Journal.cs`, `JournalWriter.cpp`, `EndpointCorrelation.cpp`, `Crypto.cpp`, `Tls.cpp` and `Telemetry.cpp`. No upstream code or schema text is copied. PostgreSQL Relay databases are not supported yet.

## Configuration

| Setting | Required | Meaning |
|---|---|---|
| `server`, `database`, `userName` | yes | SQL Server address (`host`, `host,port` or `host\instance`), database and SQL login |
| `passwordSecret` | yes | **Name** of the credential the host resolves. A password or connection string in the configuration is refused |
| `databaseId` | no, recommended | Pins the expected `metadata.database_id`, so even the first read cannot use the wrong database |
| `encrypt` | no | `mandatory` (default) or `strict`. Unencrypted connections are not supported |
| `trustServerCertificate` | no | Default `false`. `true` disables certificate verification and is meant for tests; the connection test reports it |
| `hostNameInCertificate` | no | Expected certificate name when it differs from `server` |
| `connectTimeoutSeconds`, `commandTimeoutSeconds` | no | Defaults 15 and 60 |
| `overlapRevisions` | no | Default 64. Used only without snapshot isolation |

Only SQL logins are supported. Integrated and Entra authentication are not.

## Minimum privileges

`SELECT` on the columns below, and nothing else. This excludes the certificate bytes (`certificates.der`), Windows account names, HTTP hosts and raw detail. Run in the Relay database, with a login created by its administrator:

```sql
CREATE USER cove_relay_reader FOR LOGIN cove_relay_reader;
GRANT SELECT ON cipherazzi.metadata (id, database_id, schema_version, revision) TO cove_relay_reader;
GRANT SELECT ON cipherazzi.capture_sessions (id, computer_name, source, process_status, status, started_us, updated_us, stopped_us, packets, bytes, capture_lost, queue_lost, storage_lost, process_events_lost, telemetry_lost, truncated, malformed, unsupported, flow_limit, reassembly_limit, active_flows, buffered_bytes, change_revision) TO cove_relay_reader;
GRANT SELECT ON cipherazzi.connections (id, run_id, flow_id, first_us, last_us, source_address, source_port, destination_address, destination_port, tls_version, tls_name, cipher_id, cipher_name, sni, selected_alpn, state, group_name, key_exchange, encryption, key_bits, authentication, certificate_sha256, alert, source_pid, source_process, source_path, destination_pid, destination_process, destination_path, transport, handshake_confirmation, crypto_json, change_revision) TO cove_relay_reader;
GRANT SELECT ON cipherazzi.endpoint_events (id, run_id, timestamp_us, provider, kind, result, peer, port, protocol, cipher, detail_json, change_revision) TO cove_relay_reader;
GRANT SELECT ON cipherazzi.certificates (sha256, metadata_json, change_revision) TO cove_relay_reader;
GRANT SELECT ON cipherazzi.connection_certificates (run_id, flow_id, role, chain_index, sha256, change_revision) TO cove_relay_reader;
GRANT SELECT ON cipherazzi.endpoint_certificates (event_id, sha256) TO cove_relay_reader;
```

A schema-wide grant also works, but it exposes more than COVE needs:

```sql
GRANT SELECT ON SCHEMA::cipherazzi TO cove_relay_reader;
```

An automated test runs the adapter with each of these. `replication_sources` is never read. The connection test reports `accountCanWrite` when the account holds `INSERT`, `UPDATE`, `DELETE` or `ALTER` on the schema.

## Windows, paging and checkpoints

Each Relay transfer raises `metadata.revision` by one under a row lock and stamps every row it writes with the new value, so revisions become visible in order.

1. A window covers `from < change_revision <= to`. `from` is the committed watermark. `to` is the central revision when the window opens, and it stays fixed until the window is complete.
2. Tables are read parents first: `capture_sessions`, `certificates`, `connections`, `endpoint_events`, `connection_certificates`, `endpoint_certificates`.
3. Within a table, rows are ordered by revision and then by the full table key. The next page continues strictly after the last revision and key, so rows with equal revisions are neither lost nor repeated.
4. An unchanged session or certificate is included, at its own revision, when a changed row in the window refers to it. A later window can therefore repeat it exactly; key, revision and digest identify the repeat.
5. `WindowComplete` is true only after all six tables were read to the end. Only then does the committed watermark move to `to`.

Each page runs in one `SNAPSHOT` transaction, so its metadata check and rows are consistent. The Relay enables snapshot isolation itself. If the database refuses it, pages use `READ COMMITTED`, the checkpoint and the connection test report `consistency: overlap`, and each later window starts `overlapRevisions` before the watermark. Those repeats are exact and deduplicate. Schedule periodic full reconciliation in that case.

A page holds at most 2,000 rows. The last page of a window can be empty.

**Replay.** The same checkpoint returns the same rows and digests while the database is unchanged. If the Relay updates a row while a window is open, that row leaves the window and appears in the next one with its new revision. The older version no longer exists upstream, so it cannot be returned.

**Full reconciliation** opens a window from revision 0 and keeps the old watermark until it completes. Pass `fullReconciliation` until `More` is false. Omission never deletes anything.

Checkpoint, as JSON:

```json
{"version":1,"databaseId":"…","schemaVersion":6,"committed":10,"consistency":"snapshot",
 "window":{"from":10,"to":14,"full":false,"position":{"table":"connections","revision":12,"key":["57"]},"rows":31}}
```

`window` is absent between windows. The checkpoint can contain run and event identifiers, and no credentials.

## Stop conditions

These raise `AdapterDocumentException`, and the page yields nothing. The connection test returns the same codes.

| Situation | Code |
|---|---|
| `database_id` differs from the checkpoint or the pinned setting | `source_identity_changed` |
| Central revision is below the watermark, or below the end of an open window (restore or rollback) | `source_identity_changed` |
| Schema version is not 6, the metadata row is missing, or a needed table or column does not exist | `unsupported_schema` |
| The account cannot read a needed table or column | `permission_denied` |
| Login refused, or the credential reference cannot be resolved | `login_failed`, `credential_unavailable` |
| Network failure, timeout or other server error | `source_unavailable` (retry the same checkpoint) |
| Unusable configuration or checkpoint | `invalid_configuration`, `invalid_checkpoint` |

After an identity change or rollback, full reconciliation with the old checkpoint is refused too. An operator must review the source and start it again without a checkpoint. Messages never include server error text, logins or hosts.

## Identity and revisions

| Relay table | COVE record | Native key |
|---|---|---|
| `capture_sessions` | capture health | `{database_id}/{run_id}/health` |
| `connections` | flow | `{database_id}/{run_id}/{flow_id}` |
| `endpoint_events` | endpoint report | `{database_id}/{run_id}/endpoint/{id}` |
| `certificates` | certificate | `{database_id}/certificate/{sha256}` |
| `connection_certificates` | certificate use | `{database_id}/{run_id}/{flow_id}/certificate/{role}/{chain_index}` |
| `endpoint_certificates` | certificate use | `{database_id}/{run_id}/endpoint/{event_id}/certificate/{sha256}` |

- **`Lineage` is the Relay database's own `database_id`, not the journal's.** The Relay does not store which journal a row came from. The Publisher path uses the journal's `database_id`, so the same connection has different lineage and native keys on the two paths. `run_id` plus `flow_id` is the only fact both share. Do not import one capture scope through both paths unless the pipeline links them on it.
- The revision is the central `change_revision`. It is never comparable with a Publisher (journal) revision.
- A connection certificate use also states the flow's server name and port, so it takes the later of the link's and the flow's revision. `endpoint_certificates` has no revision; the report's is used.
- The digest covers mapped content, including offered groups and the correlated flow, but not the revision or locator.
- Row locators look like `cipherazzi.connections@12:57`. For text keys the last part is `sha256-` and the first 16 hexadecimal digits of the SHA-256 of the UTF-8 key columns joined with U+001F, because a malformed key must not be repeated in an error.

## Mapping

Flows, endpoint reports and capture health go through the same mapper as Publisher events, so completion, peer verification, truncation, partial negotiation and process attribution follow [cipherazzi.md](cipherazzi.md). Differences on this path:

- **Offered groups** come from `crypto_json.offered_groups`, in the order offered, with names verbatim. An empty list has a reason.
- **`CorrelatedFlowId`** is set only when the collector recorded its own unique match (`matched_run_id` and `matched_flow_id`) in the same run. COVE never derives a match.
- `transport` and `handshake_confirmation` fall back to their columns when the JSON is unreadable.
- `tls_name` is kept verbatim as the protocol, for example `SSH 2.0`.
- Missing, invalid or over 65,536-character JSON keeps the row and sets `metadataUnavailable` (and `truncated` when oversized). Duplicate property names reject the row.
- Capture loss stays on the capture health record. It is not copied to flows.

**Certificates** are public metadata with origin `observed`. Common names are taken from the recorded subject and issuer text. Contradictory validity dates are withheld. The Relay does not date certificates, so `ObservedAt` is empty.

**Certificate uses.** Chain position 0 is `serverLeaf` or `clientLeaf`. Later positions are `intermediate`, or `root` when subject and issuer text are equal, which is not proof of a self-signature. For endpoint reports, role and position come from the report's own `server_certificates` and `client_certificates` lists. If the report does not list the certificate, the role is unknown and the row is rejected with `missing_field`. Server name and port are given only for certificates presented by the server.

## Field allowlist

Columns: exactly those in the grants above. `Describe().FieldAllowlist` lists every field.

| JSON column | Properties read |
|---|---|
| `connections.crypto_json` | `transport`, `dtls_version`, `offered_groups`, `selected_group_id`, `group_id`, `handshake_signature`, `signature_scheme`, `handshake_confirmation`, `peer_verified`, `endpoint_confirmations[]` (`success`, `protocol`, `local_role`, `peer_verified`) |
| `endpoint_events.detail_json` | `success`, `peer_verified`, `group_id`, `selected_group_id`, `signature_scheme`, `role`, `matched_run_id`, `matched_flow_id`, `server_certificates[]`, `client_certificates[]` |
| `certificates.metadata_json` | `subject`, `issuer`, `serial`, `not_before_us`, `not_after_us`, `public_key_type`, `public_key_bits`, `signature_algorithm`, `dns_names[]` |

The JSON columns cross the network whole, and other properties are dropped in memory. The schema holds no packet bytes, private keys or traffic secrets; if such a property were added to the JSON, it would not be read.

## Not verified

- Any live Relay database, real collector output, or sizes and timing under real load.
- SQL Server versions other than 2022, Azure SQL, availability groups, and encryption with a trusted certificate.
- A real Relay writing during a read. A test simulates it with concurrent transfers of its own.

## Known gaps

- A restore that is later overtaken by new transfers has a higher revision than the watermark and cannot be detected. Reconcile fully after any restore.
- Offered versions, cipher suites, signatures and ALPN, encrypted ClientHello, retry, resumption mode, and connection end time have no place in the COVE flow record and are not read.
- Upstream has no revision index on `capture_sessions` or `endpoint_events`, so each window scans them. COVE does not add indexes.
- Row uniqueness relies on the upstream primary keys.
- Pruning in local journals does not remove central rows, and COVE does not look for deleted ones.
