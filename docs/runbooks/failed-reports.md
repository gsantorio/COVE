# Failed reports

**Alert:** `CoveReportsFailed`

## What it means
At least one report job in the site ended as `failed` in the last 24 hours. No partial file is offered for download.

## Confirm
1. `GET /reports` in the site, then `GET /reports/{id}`: `failureCode`. The list shows only kinds your role may read.
2. Worker log: the line `Report rpt-… finished as failed`, and earlier lines with the same `traceId`.
3. For a scheduled report, `GET /report-schedules`: `stoppedReason` and the last report.

| Failure code | Meaning | Action |
|---|---|---|
| `authorization_changed` | The requester lost a role, membership or the export entitlement | Correct as designed. Someone entitled requests the report |
| `report_too_large` | Over 128 MiB | Narrow the window or the filters |
| `delivery_exhausted` | Generation failed on every attempt | Find the exception type in the worker log; check the database and [the disk](full-disks.md) |
| other | The request no longer fits the data, for example a snapshot | Read the code, then request it again with valid values |

## Safe actions
- Repair the cause and request the report again.
- A schedule that stopped itself is resumed by its **owner** with `PATCH /report-schedules/{id}` and `{"paused": false}`. It
  runs at its next regular time; the missed run is not made up for.

## Do not
- Do not give someone the export entitlement only to clear the alert.
- Do not copy files out of the evidence store. A download checks authorization and digest, and writes an audit entry.
- Do not change the job's status in the database.

## Replay
A report that failed with `delivery_exhausted` can be put back in the queue: see [Growing queues](growing-queues.md#replay). For any other,
read `from`, `to`, `asOf`, kind and format from `GET /reports/{id}`; it does not return the
filters, so ask the requester. Send them to `POST /reports` with a new `Idempotency-Key` or none. The old key returns the failed
job for seven days. With the same `asOf` the new report uses the same data cutoff.

## Done when
The new report has succeeded. The alert looks back 24 hours and clears by itself after that.
