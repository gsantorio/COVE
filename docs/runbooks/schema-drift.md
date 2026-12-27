# Schema drift

**Alerts:** `CoveSourceStopped`, `CoveSchemaDrift`, `CoveRejectedRowsRising`

## What it means
A source changed its format, version or identity. COVE refuses what it does not recognize. For a change of identity, an
unsupported schema or an invalid checkpoint, a pull source also **stops itself** and reads nothing more until someone has
reviewed it. `CoveRejectedRowsRising` is the weaker sign: files are accepted but more rows are refused.

## Confirm
1. `GET /connectors/status`: `stoppedReason` and the last failure code.
2. `GET /imports/{id}/errors`: row, field and code. Rejected values are never shown.
3. Ask the source's owner what changed: an upgrade, a restored or replaced database, a new export layout.

| Code | Meaning |
|---|---|
| `unsupported_schema` | The format or version is not one the adapter was tested with |
| `source_identity_changed` | The source is a different database than before, or was rolled back |
| `invalid_checkpoint` | The stored position does not fit the source any more |
| `adapter_changed` | COVE was upgraded between accepting and processing the file. Send it again |

## Safe actions
- **New format:** keep the source stopped until a COVE release supports it, or have the owner restore the old export.
- **Identity change that is understood and wanted:** `PATCH /connectors/{sourceId}` with
  `{"resetCheckpoint": true, "version": "<as last read>"}`. This clears the stop and starts a new epoch: the source is read
  from the beginning, and its records are kept apart from the old ones.
- Back up before a reset. It cannot be undone through the API.

## Do not
- Do not reset the checkpoint to make the alert go away. After a rollback at the source it would mix two histories.
- Do not edit a file until it passes. Changed evidence is false evidence.
- Do not clear `StoppedReason` in the database.

## Replay
After the cause is settled: `POST /connectors/{sourceId}/runs` with `{"full": false}`; a stopped source answers
`409 source_stopped`. For a file, send the corrected export as a new import. See [Replay](README.md#replay).

## Done when
`cove_source_stopped` is 0 and a new run has succeeded. `CoveSchemaDrift` looks back 24 hours and clears by itself after that.
