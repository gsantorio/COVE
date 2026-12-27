# Growing queues

**Alerts:** `CoveQueueOld`, `CoveJobsIsolated`

## What it means
The job queue is a table in the database (`Outbox`). A job is written together with the import or report it belongs to. A worker
takes the oldest job that is due, holds it for 60 seconds at a time while it works, and marks it done. When a worker dies, another
one takes the job up after at most a minute.
- `CoveQueueOld`: a job was accepted long ago and is not finished.
- `CoveJobsIsolated`: a job failed on every attempt (five by default). It is marked failed with `delivery_exhausted`, nothing
  unfinished from it was published, and it is set aside: no worker takes it again until you put it back. The waits between the
  attempts are about 5, 20, 80 and 320 seconds, so an interruption of up to seven minutes sets nothing aside.

## Confirm
1. `cove_worker_consumer_connected` and `cove_worker_role_last_success_timestamp_seconds`. If a role is missing, go to
   [Loss of a worker](worker-loss.md).
2. The queue itself, as an administrator of the database:
   ```sql
   SELECT "Topic", count(*) FILTER (WHERE "LeaseUntil" > now()) AS running, count(*) FILTER (WHERE "LeaseUntil" IS NULL OR "LeaseUntil" <= now()) AS waiting,
          max("Attempts") AS attempts, min("CreatedAt") AS oldest
   FROM "Outbox" WHERE "DoneAt" IS NULL AND "DeadAt" IS NULL GROUP BY "Topic";
   ```
   Jobs that were set aside: `SELECT "Id", "Topic", "LastError", "DeadAt" FROM "Outbox" WHERE "DeadAt" IS NOT NULL ORDER BY "DeadAt" DESC;`
3. `GET /imports`, newest first, or the list **Reports received** under Connections in the console: one large file, or many small ones?
4. Worker log lines at level `error`: `The import job … failed on attempt …` names the exception type.

## Safe actions
- Workers healthy but slow: add replicas of the import or report role. Each works on one job of each kind at a time.
- One source floods the queue: pause it (`PATCH /connectors/{sourceId}`) and let the rest drain.
- A job that was set aside: find the cause from its `runId` in the log, fix it, then put the job back as described under Replay.

## Do not
- Do not delete or edit rows of `Outbox`. An import whose job is gone stays `queued` forever, and a queued pull run blocks the next one.
- Do not set a job's status in the database.
- Do not clear `DeadAt` to run a job again. It has no effect: the import or report is already marked failed. Use `requeue`.

## Replay
After the cause is fixed, put the jobs back in the queue. They keep their number and get all their attempts again. Run the command
where the API runs, for one site at a time:

```sh
dotnet /app/api/Cove.Api.dll requeue --site CODE --id imp-000042     # one job: imp-…, rpt-… or the job's ID from the log
dotnet /app/api/Cove.Api.dll requeue --site CODE --queue import      # every import of the site that was set aside; or: report
```

With an installed package, run `/opt/cove/cove requeue --site ...`. With Compose in the source repository, put `tools/compose.sh exec -T api` in front; in a cluster, `kubectl -n cove exec deploy/cove-api --`. It names each
job it put back, and says why one stays: the import failed for a reason of its own, its file is gone, or another run of its
connection is already waiting. The exit code is 0 only when all of them went back. Each one is in the audit trail.

Any other failed job is requested again: see [Replay](README.md#replay).

## Old rows
Workers remove finished jobs after 7 days and jobs that were set aside after 90 days, once an hour. There is nothing to schedule.

## Done when
`cove_queue_oldest_age_seconds` is back to seconds. `cove_queue_dead` is 0, or counts only jobs you decided to leave; those go after 90 days.
