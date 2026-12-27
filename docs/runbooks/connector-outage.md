# Connector outage

**Alerts:** `CoveSourceStale`, `CoveSourceFailing`

## What it means
A source has delivered no usable run within its freshness limit, or never, or its latest committed run failed. COVE keeps
showing the last good evidence and marks it as old. Nothing is lost, but readiness figures for that source are dated.

## Confirm
1. `GET /connectors/status` in the site: `status`, last outcome, failure code, lag, backlog, next run.
2. `GET /imports/{id}` for the last run, and the worker's log lines with that `runId`.
3. For a pull source, `POST /connectors/{sourceId}/test`. It really contacts the source and records the test in the audit log.

| Failure code | Look at |
|---|---|
| `source_unavailable`, `interrupted_transfer` | Network path, egress policy, the source system itself |
| `login_failed`, `credential_unavailable`, `permission_denied` | The mounted secret file and the account's rights at the source |
| `delivery_exhausted` | [Growing queues](growing-queues.md) |
| `unsupported_schema`, `source_identity_changed`, `invalid_checkpoint` | [Schema drift](schema-drift.md) |

A file source fails nowhere when nobody sends a file: it only becomes stale. Ask its owner.

## Safe actions
- Repair the network path, or replace the secret file. The credential is read again on every run; no restart is needed.
- Pause the source during planned work: `PATCH /connectors/{sourceId}` with `{"paused": true, "version": "<as last read>"}`.
  A paused source raises no stale alert. Resume it with `{"paused": false, ...}`.

## Do not
- Do not raise the freshness limit to silence the alert.
- Do not reset the checkpoint for an outage. The next run continues where the last one stopped.
- Do not grant the connector account more than read rights.

## Replay
`POST /connectors/{sourceId}/runs` with `{"full": false}` starts a new run from the last committed checkpoint; pages already
committed are not read twice. For a file source send the file again. See [Replay](README.md#replay).

## Done when
`cove_source_failing` is 0 and the freshness age is below its limit.
