# Database unavailable

**Alerts:** `CoveDatabaseUnavailable`, `CoveSitesNotMeasured`

## What it means
COVE could not read its figures from the database within 8 seconds, or no COVE process is scraped. The job queue is in the database too: no job runs while it is away.
Queue, source and report gauges are then absent, so **the other alerts are silent, not healthy**. `CoveSitesNotMeasured` is the same for single sites.

## Confirm
1. Is `cove_database_up` 0, or missing? Missing means the scrape fails: check the pods, port 9090 and the NetworkPolicy.
2. `GET /health/ready`: `database`, and `migrationsApplied` or `migrationsPending`.
3. The log line `The database could not be measured` names the exception type; EF Core lines beside it carry `sqlState`, the PostgreSQL error code.
4. Ready, but 0: the database answers slowly. Look at `cove_database_latency_seconds` before the gap and at the database server's load (`pg_stat_activity`).

## Safe actions
- Repair the database, its disk, the network path or the login. The processes reconnect by themselves.
- Pending migrations: run the migration job once.

## Do not
- Do not restart all replicas at once; it adds load and repairs nothing.
- Do not raise the login's rights or turn row-level security off.

## Replay
Jobs accepted before the outage continue. During it no job could be accepted, so clients send their requests again. Jobs that
ran out of attempts are put back in the queue with `requeue`: see [Growing queues](growing-queues.md#replay).

## Done when
`cove_database_up` is 1 and `cove_metrics_sites_failed` is 0. Then look at the other alerts.
