# Knowing when something is wrong

COVE can tell you about trouble in three ways. Use the first two together: the alerts are sent by the worker, so they stop when the worker stops.

1. **Alerts to one address (webhook).** For the people who use COVE.
2. **Metrics and health addresses.** For your monitoring system.
3. **The Connections page.** For a look by hand.

## Which one tells you what

| What went wrong | Webhook | Metric rule (`deploy/observability/alerts.yaml`) | In the console |
|---|---|---|---|
| A connection went silent | Yes, once a day | `CoveSourceStale` | Connections: "Out of date" |
| A connection fails or was stopped | Yes, once a day | `CoveSourceFailing`, `CoveSourceStopped` | Connections |
| A diver went silent | Yes, once a day, if the diver reports on a schedule | None | Connections, under the divers |
| Every record of the last delivery was rejected | Yes, once a day | `CoveRejectedRowsRising` when more than 100 rows an hour are rejected | Connections: "Nothing accepted" |
| Only some records were rejected | No | `CoveRejectedRowsRising`, as above | The import, with the reason for each row |
| A certificate will expire | Yes, once, if someone made an alert under Certificates | Only for the files you list in `Cove__Monitoring__Certificates__<name>` | Certificates |
| The worker is down | **No.** The worker sends the alerts | `CoveWorkerRoleLost`, `CoveConsumerLost`, `CoveWorkerReplicaLost` | Nothing direct: imports stay "queued" |
| The database is down | No | `CoveDatabaseUnavailable` | The console does not work |
| The evidence volume is filling | No | `CoveEvidenceVolumeFull` (under 15 % free), `CoveEvidenceVolumeCritical` (under 5 %) | No |
| **The database disk is filling** | No | **None. COVE does not measure it** | No |
| The backup is old or missing | No | `CoveBackupStale` (over 26 hours) | No |

A diver counts as silent after two missed intervals and half an hour. A diver that runs only once is never counted as silent.

What to do for each metric rule: [runbooks](../runbooks/README.md).

## Webhook

COVE sends a JSON message to one address that you set for the whole installation. Nobody can change it from the browser. It is off until you set it.

| | Docker Compose (`.local/demo.env`) | Helm |
|---|---|---|
| Address | `COVE_WEBHOOK_URL` | `notifications.webhookUrl` |
| Token, sent as `Authorization: Bearer` (optional) | `COVE_WEBHOOK_TOKEN_FILE`: full path of a file | `notifications.existingSecret` |
| Minutes between checks | `COVE_WEBHOOK_POLL_MINUTES` (15) | `notifications.pollMinutes` (15) |
| Way out | The worker has an outgoing network | `networkPolicy.egress.notifications.to` |

- Outside Demo and Development the address must be `https`.
- With Compose, the token file must be readable by other users, because the container runs as another user. Keep its folder closed. Start the stack again with `tools/compose.sh up -d` after a change.
- The message holds the names of servers, certificates and connections. Send it only to a place that may know them.
- The field `text` holds a readable message, which many chat tools show as it is. `items` holds each thing by itself: `key`, `kind`, `title` and `text`.
- If the address does not answer with success, COVE tries again at the next check. The worker log says so. Every message that was sent is in the audit trail.
- Set the address on every machine that runs a worker. Together they send each alert once. In one rare case it comes twice, with the same `key`: [Alerts](several-processes.md#alerts).

The Compose and Helm settings were checked by reading and rendering the files. No message has been sent from a running container with them.

## Health addresses

| Address | Port | Says |
|---|---|---|
| `/health/live` | API: 8080 and 9090. Worker: 9090 | The process answers |
| `/health/ready` | API: 8080 and 9090. Worker: 9090 | The database and the evidence store are usable, and the database fits this version. Answers 503 with a `reason` when not. See [Versions](several-processes.md#versions) |
| `/health/sign-in` | API: 8080 | The identity provider can be reached and trusted, so people can sign in. Answers 503 with a reason (`unreachable`, `certificate`, `settings`) when not; the log line that starts "Sign-in at" says what to check. With the built-in sign-in it answers `builtIn` |
| `/health/certificate` | API: 8080 | Always 200. The certificate COVE itself answers with: `status` (`ok`, `expiring` below 30 days, `expired`, `notYetValid`, or `none` where an ingress or proxy ends HTTPS), `daysLeft`, `source` (`installer` or `console`) and `selfSigned`. See [server-certificate.md](server-certificate.md) |
| `/metrics` | 9090 only | Figures for Prometheus |

Port 9090 asks for no sign-in. Do not make it public. In Kubernetes, name your Prometheus in `networkPolicy.monitoring.from`. The supplied Compose file does not publish port 9090; there, check the API with `curl -fsS http://127.0.0.1:8080/health/ready` and the worker with `tools/compose.sh ps worker`.

Which processes run, on which machine and in which version: [Which processes run](several-processes.md#which-processes-run).

The metrics, and how to scrape them, are described in [deploy/observability](../../deploy/observability/README.md). Its limits are starting points, not agreed targets.

## Watch these yourself

COVE does not measure them:

- **Database disk.** When it is full, PostgreSQL stops and COVE with it. Watch the free space. `SELECT pg_size_pretty(pg_database_size('cove'));` shows the size of the data; the write-ahead log in `pg_wal` comes on top and grows when a replication slot or an archive command is stuck. With Compose, `docker system df -v` shows the size of each volume.
- **The standby database,** if you have [several machines](several-machines.md). No alert and no metric covers it. When it is away and the main machine restarts, COVE is down until a person acts. Run `./cove db status` every few minutes on both machines with a database; it fails when something is wrong. [Watch the pair](several-machines.md#watch-the-pair) has the lines for `cron`.
- **The disk of an S3 evidence store.**
- **Memory and processor** of every part.
- **The way to your webhook address.** Silence can mean that all is well or that nothing arrives. Have your monitoring system watch the worker, as in the table above.
