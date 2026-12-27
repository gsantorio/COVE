# Runbooks

One page per alert topic. The rules are in [`deploy/observability/alerts.yaml`](../../deploy/observability/alerts.yaml);
the metrics, log fields and what is not measured are in [`deploy/observability/README.md`](../../deploy/observability/README.md).

| Runbook | Alerts |
|---|---|
| [Connector outage](connector-outage.md) | `CoveSourceStale`, `CoveSourceFailing` |
| [Schema drift](schema-drift.md) | `CoveSourceStopped`, `CoveSchemaDrift`, `CoveRejectedRowsRising` |
| [Growing queues](growing-queues.md) | `CoveQueueOld`, `CoveJobsIsolated` |
| [Certificate rollover](certificate-rollover.md) | `CoveCertificateExpiring`, `CoveCertificateUnreadable` |
| [Failed reports](failed-reports.md) | `CoveReportsFailed` |
| [Full disks](full-disks.md) | `CoveEvidenceVolumeFull`, `CoveEvidenceVolumeCritical` |
| [Loss of a worker](worker-loss.md) | `CoveWorkerRoleLost`, `CoveConsumerLost`, `CoveWorkerReplicaLost` |
| [Stale backup](stale-backup.md) | `CoveBackupStale` |
| [Database unavailable](database-unavailable.md) | `CoveDatabaseUnavailable`, `CoveSitesNotMeasured` |

These procedures were written from the code. They have not been rehearsed on a production cluster.

## Calling the API

All routes below start with `/api/v1`. Name the site in the header `X-Cove-Site`. With a bearer token nothing else is
needed; a browser session also needs `X-CSRF-Token` on every change. Requesting a connector run needs the role
`integrationOperator` or `platformAdministrator`; sending files needs `integrationOperator` or the source's machine identity.

## Replay

**A job that was set aside** (failure `delivery_exhausted`) can be put back in the queue under its own number, with the command
`requeue`: see [Growing queues](growing-queues.md#replay). Every other finished job, failed or not, stays as it is, and a repeat is a
new job with a new ID:

| Job | Look it up by ID | Repeat it |
|---|---|---|
| Import from a pull source | `GET /imports/{id}` (also `GET /jobs/{id}`) | `POST /connectors/{sourceId}/runs` with `{"full": false}`. It continues from the last committed checkpoint. If a run is already queued or running, that run is returned and none is added |
| Import from a file | `GET /imports/{id}`, rejected rows at `GET /imports/{id}/errors` | Send the file again: `POST /imports/preview`, then `POST /imports/{previewId}/commit`; or the ingest route used before. Use a **new** `Idempotency-Key`: for seven days the old key returns the old, failed job |
| Report | `GET /reports/{id}` | `POST /reports` with the same kind, format, filters, `from`, `to` and `asOf`, and a new `Idempotency-Key` or none |

Why repeating an import is safe: a source revision is stored once, by source, epoch, record key, revision and content. Rows
that already arrived are counted as `duplicate` and change nothing. Committing the same preview twice returns the first commit.

Clearing the mark on a job that was set aside (`DeadAt` in the table `Outbox`) does **not** replay it. The import or report is
already marked failed, and the worker skips finished work. `requeue` opens both again. A row you leave is removed after 90 days.
