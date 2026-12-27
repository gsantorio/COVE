# COVE observations (`cove.observations`)

Reads the COVE-owned `cove.observations/1` batch from COVE-Build.md §8. Schema: `contracts/schemas/cove.observations-1.schema.json`. The documented request body is a contract fixture at `fixtures/payroll/west/observations-flow-042.json`, and a test compares it with the brief.

**Verification: fixture only.** The HTTP route, authentication and idempotency key belong to the API, not to this adapter.

## Privileges

A machine principal limited to observation ingest for its registered source.

## Mapping

| COVE flow field | Batch field |
|---|---|
| NativeKey | `{sourceId}/{recordId}` |
| Lineage, RunId, FlowId | `cove:{sourceId}`, `-`, `recordId` |
| SourceRevision | `revision` |
| ObservedAt | `observedAt`: ISO 8601 with a zone and at most seven fractional digits. A non-UTC offset is kept |
| Computer, SourceProcess | `client.assetRef`, `client.process` |
| Sni, DestinationPort | `server.name`, `server.port` |
| Transport, Protocol, ProtocolVersion | `transport`, `protocol`, `version` |
| SelectedGroup | `selectedGroup`. Absent means unknown, with a reason |
| HandshakeCompletion, PeerVerification | Same names, checked against the COVE vocabulary. Absent means `unknown` |
| EvidenceState, Method | Same names, checked against the vocabulary |
| ObservedRole | Always `client`, because the batch names the client asset |

- `batchId` is not part of a record's identity, so the same records under a new batch still deduplicate.
- `schema`, `sourceId` and `batchId` must come before `records`.
- Only `function: keyEstablishment` is accepted. Other functions are rejected until G2.
- The adapter accepts every evidence state in the vocabulary. The pipeline must restrict them to those approved for the source.
- `sourceId` may be left out of a file sent to a connection: COVE fills in that connection's code. See [sending-files-by-script.md](sending-files-by-script.md) for a file that carries another code. `POST /api/v1/ingest/observations` still needs it.
- Completion and peer verification are the sender's statements. COVE does not check them independently.
