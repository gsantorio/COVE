# ADR 0002 — PostgreSQL for the data and for the job queue

Date: 2026-12-25 · Status: accepted · Replaces decisions 3 and 4 of [ADR 0001](0001-foundation-choices.md)

## Context
COVE 0.1 needed SQL Server and RabbitMQ. SQL Server has a license that each operator must accept, needs 2 GiB of memory by itself and made the offline package large. RabbitMQ was a second store to run, watch and secure, and a message lost there could not be sent again. The owner decided that COVE 0.2 runs on PostgreSQL only, keeps its queue there, and starts with an empty database.

## Decisions
1. **PostgreSQL 18**, through EF Core and Npgsql. No other database is supported, and no code chooses between two. Version 18 is the lowest, because COVE searches text with a collation that ignores letter case, and older versions cannot do that.
2. **One new first migration.** The 23 migrations for SQL Server are gone. Data of a 0.1 installation is not carried over.
3. **Sites are kept apart twice, as before:** by the application, and by row-level security on the session setting `cove.site_id`. The policies are forced, so they bind the owner of the tables as well. The setting is written each time a connection is taken from the pool. Two functions, for sign-in and for claiming a job, answer before a site is known; nothing else looks past the site.
4. **Four roles.** `cove_migrator` owns the database, `cove_app` is a group with the rights to read and write data, `cove_service` is the login of the API and the workers, `cove_reporting` reads the reporting views. None is a superuser, and COVE does not start with an application login that is one or that owns the tables.
5. **The queue is the table `Outbox`.** A job is written in the transaction that records its work. A worker claims the oldest due job with `FOR UPDATE SKIP LOCKED` and holds it with a lease of 60 seconds that it renews. When the lease ends, the work is cancelled by the worker's own clock, whether a renewal failed, hung or came late. After five failed attempts, with waits of 5, 20, 80 and 320 seconds between them, a job is set aside. The command `requeue` puts it back. Finished jobs are removed after 7 days, jobs that were set aside after 90 days.
6. **A job can run twice, and must do no harm then.** A worker that was paused longer than its lease does not know that another one has its job. So each attempt at an import writes its own mark on the run. Each write of an attempt first locks the run's row and looks for its mark; a publication keeps that lock to its commit. A new attempt waits for a publication under way and then finds it done. An attempt that was replaced stops with an error and writes nothing. A report is closed once: the second result is thrown away.
7. **Workers ask for jobs twice a second** and are not notified. `LISTEN` would need a connection that is held open for each worker and still needs the polling as a fallback.

## Consequences
- One service to run, back up and watch. A backup of the database holds the queue too.
- Nobody has to accept a license to run COVE. The connector for Cipherazzi Relay still reads SQL Server, and only its tests still need one.
- The queue is as available as the database, and its load falls on the database. It is meant for imports and reports, some thousands a day, not for a stream of events.
- The worker role `outbox` no longer exists.
- Times are kept to the microsecond. SQL Server kept them to 100 nanoseconds. COVE's own clock gives whole microseconds, so a time in memory equals the same time read back.
- Readers do not wait for writers. A snapshot or a report made during an import would miss rows that carry an earlier time, so both wait until no publication is under way in their site.
- A site setting cannot be locked for a session, as SQL Server could. Nothing in COVE depended on that; the guide for reporting accounts says what it means there.
- A pooler that shares one connection between sessions (transaction mode) must not stand in front of the database. See [The database](../operations/database.md).

## Checked by
`tests/Cove.IntegrationTests`: `SecurityBoundaryTests`, `DatabaseRoleTests`, `PostgresTests`, `QueueTests`, `ImportOverlapTests`, each against a real PostgreSQL 18.
