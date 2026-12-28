# Several API and worker processes

You can run any number of API and worker processes on one database, on one machine or on several. This page says what keeps them right when they work at the same time, and when one dies in the middle.

All of them use the same database, the same key ring (in the database) and the same evidence store. The clocks of the machines must agree to within a few seconds.

## Work that runs by itself

| What | With several at once | When one dies in the middle | Test |
|---|---|---|---|
| Jobs: imports, reports, pipeline packages | Each job goes to one worker, with a lease of 60 seconds that it renews | The lease ends and another worker takes the job. What was already recorded is not recorded twice | `QueueTests` |
| Starting scheduled imports | A source starts once for each due time | The start and the job are one transaction | `G2EvidenceTests.Two_workers_racing_for_a_due_source_start_one_run` |
| Starting scheduled reports | As above | As above | `G3ReportTests.A_due_schedule_yields_exactly_one_job_when_workers_race` |
| Alerts to the webhook | One worker at a time looks after a site. The next one sees what was sent | See [Alerts](#alerts) | `SeveralProcessesTests` |
| Removing old data | One worker at a time, and each deletion checks again what is still there | The next pass goes on. The file of an old upload can stay behind; in the database it goes after a day, in a folder or bucket it stays | `RetentionTests.Workers_that_purge_at_the_same_time_delete_and_record_each_thing_once` |
| Daily figures | One row for each day | The next pass writes it | `CapabilityHistoryTests.Workers_that_record_at_the_same_time_leave_one_row_and_none_fails` |
| COVE's own certificate, trusted authorities | Every process reads them again every 3 seconds | Nothing is half-done: a change is one transaction | `ServerCertificateFaultTests` |

## What a process keeps in memory

| What | Why several are safe | Test |
|---|---|---|
| Sessions, one-time values of a sign-in through a provider | They are in the browser's encrypted cookie. Every machine reads it with the shared key ring | `ProviderTests`, `PromoteTests` |
| The first key of the ring | One process makes it while the others wait | `SeveralProcessesTests` |
| Setup codes, two-step codes, recovery codes | The database accepts each once | `AccountTests` |
| Waits after wrong passwords and codes | In the database, for each username, account and browser | `SignInSafetyTests` |
| Sign-in attempts from one address in a minute | Counted in the database, over all machines. See [Addresses](#addresses) | `SeveralProcessesTests` |
| Settings of sign-in providers | Their version is read from the database at each use | `ProviderTests` |
| Other limits: requests, ingest, uploads, tests of a connection, questions to the assistant | **Counted by each process.** With three machines, up to three times as many get through. They protect a machine from overload. Guessing does not get easier: their callers are signed in or hold a random key | None |
| Metrics | Each process has its own. Add them up in your monitoring system | None |

## Addresses

- **Let each person keep their own address.** Behind a balancer that hides it, everyone shares one: 60 calls a minute from anyone then block sign-in with a password for everyone, on all machines. Pass TCP through in a way that keeps the sender's address.
- The table `SignInWaits` holds an address as a SHA-256 value, not in the clear. That is no protection against someone who can read the table or a backup: trying every IPv4 address finds it within hours. A row goes about a day after its last use.

## Alerts

A worker sends first and records afterwards. If it dies in the moment between, another worker sends the same alerts **once more**. The other order could lose an alert, and a certificate that expires unseen is worse than a repeated message. The same can happen when a standby database takes over before it received the record.

Each entry in `items` has a `key`. The receiver can use it to drop a repetition.

## Versions

A process compares its version with the database, at most every 5 seconds.

| State | `/health/ready` | Worker |
|---|---|---|
| They fit | 200 | Works |
| The database is older: the update of the database has not run | 503, with the reason | Takes no job |
| The database is newer: this machine was not updated | 503, with the reason | Takes no job |

The log names the older side once. When both fit again, the process goes on by itself; it needs no restart. Requests that still arrive are not refused, so let your balancer follow `/health/ready`.

To run an earlier version on a newer database on purpose, set `Cove__Database__AcceptNewerSchema=true` on that machine. Do it only when the release notes allow it, and remove it afterwards. The Helm chart sets it by default (`database.acceptNewerSchema`), so the pods of the earlier image keep serving during a rolling upgrade; the offline package does not.

## Which processes run

Each process writes a row into the table `RunningProcesses` once a minute: `Machine`, `Role` (`api` or `worker`), `Version`, `StartedAt` and `SeenAt`. A process that stops in order removes its row. One not seen for 3 minutes is gone; its row is cleared after a day.

```sql
SELECT "Machine", "Role", "Version", "StartedAt", "SeenAt", "SeenAt" > now() - interval '3 minutes' AS "Running"
FROM "RunningProcesses" ORDER BY "Machine", "Role";
```

Run it as the database administrator. No site can read the table. `Cove__Machine` sets the name; otherwise it is the host name, which in a container is the container's ID or the pod's name.

## A main database and a standby

List both in the connection string: `Host=192.0.2.11:5432,192.0.2.12:5432`. Each process then asks both every 5 seconds which one is the main database.

- **When you promote the standby**, every process moves to it by itself. In the test, people could sign in again 5 to 16 seconds after the promote, and sessions from before stayed valid. A job whose worker was lost started again when its lease ended; the two jobs that were running were done 55 seconds after the promote.
- **When the former main database comes back**, it accepts writes, and it may be first in the list. PostgreSQL starts a new timeline at each takeover. A process starts with the database on the highest timeline, and later moves only to a higher one. So it never returns to the former one, and never goes to a copy that was started without `standby.signal`.
- **When a host turns out to be another installation**, for example a backup restored into a new server, a running process does not use it and logs an error once. To change to it on purpose, list only that host and restart COVE.
- **When a process starts and finds two different installations that accept writes**, it uses neither, logs an error and is not ready: what is written to the wrong one cannot be merged back. Take the wrong one out of the connection string and restart COVE.

Limits:

- COVE does not promote a standby. A person does, or your own tool.
- What the main database had confirmed but not yet passed on is lost when it fails, unless replication is synchronous. A job may then run again.
- A process that can reach only the former main database, and never saw the new one, cannot know that it is the wrong one. **Keep the former main database switched off** until it is set up again as a standby.
- The same holds for a process that starts while the main database is silent and only a wrong one answers: it uses the wrong one until it is restarted.
- Writes that were on their way to the former main database when it went silent can still be completed there when it returns. They are not in the new one.

The test uses two PostgreSQL 18 containers on one machine. One case stops the main database, the other freezes it. A real network between two machines was not tested.

## Sources

Read on 2026-12-28:

- Several hosts and `Target Session Attributes`: <https://www.npgsql.org/doc/failover-and-load-balancing.html>. That the first writable host in the list wins: `NpgsqlMultiHostDataSource.cs` of Npgsql 10.0.4, <https://github.com/npgsql/npgsql/tree/v10.0.4>
- Timelines: <https://www.postgresql.org/docs/18/continuous-archiving.html>. `pg_control_system` and `pg_walfile_name`: <https://www.postgresql.org/docs/18/functions-info.html>, <https://www.postgresql.org/docs/18/functions-admin.html>
- When a process looks for keys it does not know: `KeyRingProvider.cs` of ASP.NET Core 10.0.0, <https://github.com/dotnet/aspnetcore/tree/v10.0.0>
