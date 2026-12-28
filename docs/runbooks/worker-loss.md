# Loss of a worker

**Alerts:** `CoveWorkerRoleLost`, `CoveConsumerLost` (no replica does this work), `CoveWorkerReplicaLost` (fewer than an hour ago)

## What it means
Workers process imports and reports, and run both schedulers. Losing one of several replicas costs speed.
Losing the last one of a role stops that work; the console and uploads keep working and jobs wait. A job that a lost worker
held is free again after at most a minute, and an interrupted import starts again from clean staging, so nothing is counted twice.

`CoveWorkerRoleLost` also fires when workers run but their loop fails, for example because the database is
unreachable. `CoveWorkerReplicaLost` also fires for up to an hour after a wanted scale-down.

## Confirm
1. Are the pods there? `kubectl get pods`, `kubectl describe pod <name>` and `kubectl logs <name> --previous`. On a single
   host: `tools/compose.sh ps` and `tools/compose.sh logs worker`.
2. `GET :9090/health/ready` on a worker names what is missing: `database`, `migrationsApplied`, `migrationsKnown`, `evidenceStore`. `reason` says it in words.
3. Exit code 78 means invalid configuration; the log lists the setting names. A port already in use also ends the process.
4. Killed for memory (`OOMKilled`): which `runId` was logged last?

## Safe actions
- Restart or replace the worker. This is safe at any time.
- If readiness names a dependency, repair that; a restart will not help.
- Add replicas. Any number of workers may run the same role: scheduled runs are claimed, so each starts once.
- A worker that dies again on the same job: pause the source, and raise the memory limit or ask for smaller files.

## Do not
- Do not make liveness depend on the database. Restarts during an outage make it worse.
- Do not run a worker of another version against a database that is not migrated for it.
- Do not edit the queue table or job states to "unblock" a worker.

## Replay
Not needed for interrupted jobs: another worker takes them up. Compare `GET /imports/{id}` before and after. Jobs that ended as
`failed` with `delivery_exhausted` are put back in the queue with `requeue`: see [Growing queues](growing-queues.md#replay).

## Done when
Every role shows a recent `cove_worker_role_last_success_timestamp_seconds`, both consumers report connected, and the queue age falls.
