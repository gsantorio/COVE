# Observability

What COVE measures, where to scrape it, what it logs and how the alert rules are checked. Runbooks are in
[`docs/runbooks`](../../docs/runbooks/README.md).

## Monitoring port

The API and the worker each open a second listener for `/metrics`, `/health/live` and `/health/ready`.

| Setting | Default | Meaning |
|---|---|---|
| `Cove__Monitoring__Port` | `9090` | Port of the monitoring listener |
| `Cove__Monitoring__Enabled` | `true` | `false` turns it off, and with it the worker's probes |
| `Cove__Monitoring__SampleSeconds` | `30` | How long gauges that need a query or a file are reused |
| `Cove__Monitoring__Certificates__<name>` | none | Path of a PEM certificate to watch, at most 20. Mount the certificate, never the key |

The listener asks for no credentials. It is a separate **port**, not a path on the public port, because an ingress routes
to the public port and so cannot reach it by any path or header. The public port does not serve `/metrics`. Keep it that way:

- do not name port 9090 in an ingress, route or load balancer;
- allow it in the NetworkPolicy only from the Prometheus namespace (kubelet probes come from the node).

An API and a worker started on the same host without containers need different ports. A port already in use stops the process at start.

`/health/live` says only that the process answers. `/health/ready` checks the database, applied migrations and the evidence
store. It answers 503 with the failing part. The job queue is in the database, so it needs no check of its own.
The API's own `/health/*` on the public port is unchanged.

```yaml
scrape_configs:
  - job_name: cove
    scrape_interval: 30s
    scrape_timeout: 15s   # a sample may take up to 8 s when the database is slow
    static_configs: [{ targets: ["cove-api:9090", "cove-worker:9090"] }]   # every replica, not a balanced address
rule_files: [alerts.yaml]
```

## What is measured

Counters and histograms are recorded by the process that did the work: sum them over replicas. Gauges marked DB are read
from the database by every API and worker replica, so all replicas report the same value: take `max`, never `sum`. The API
reports them too, so a growing queue stays visible when every worker is gone. A gauge that could not be measured is
**absent, not zero**.

| Required measure | Metric | Status |
|---|---|---|
| Import rates | `cove_import_runs_total{site,adapter,status}`, `cove_import_rows_total{site,adapter,outcome}`, `cove_import_duration_seconds{adapter}` | Measured. Rows count committed runs only. A run that fails in delivery is not in these counters; see `cove_delivery_isolated_total` and `cove_import_failures_24h` |
| Source freshness | `cove_source_freshness_age_seconds`, `cove_source_freshness_limit_seconds`, `cove_source_failing`, `cove_source_stopped` (all `{site,source}`, DB) | Measured. Age of the last committed run that succeeded or was partial, not of the newest observation in it |
| Oldest queue item | `cove_queue_oldest_age_seconds{site,queue}`, `cove_queue_pending{site,queue}`, `cove_queue_dead{queue}` (DB) | Measured. The first two count imports and reports that are queued or running. The third counts jobs that were set aside after their last attempt; they stay on record for 90 days |
| Conflicts | `cove_conflicts_open{site}` (DB), `cove_import_conflicts_total{site}` | Measured: identity matches awaiting a steward, and source revisions that arrived with different content |
| Dropped captures | `cove_capture_dropped_events{site}` (DB) | Approximated: the sum of what capture tools stated in the newest health record of each run. A sensor that reports nothing adds nothing |
| Quarantine size | `cove_quarantine_rows{site}` (DB) | Approximated: rejected rows stated by committed runs, not a count of the diagnostic rows. Rejections in previews are left out |
| Event retries | `cove_delivery_retries_total{consumer}`, `cove_delivery_isolated_total{consumer}` | Measured |
| Evidence storage | `cove_evidence_store_bytes{area}`, `cove_evidence_store_objects{area}` (DB), `cove_evidence_volume_free_bytes`, `cove_evidence_volume_size_bytes` | Bytes and objects approximated from what the database records for `staged` and `reports`; orphaned files are not seen. Volume figures measured for a directory store, absent for S3 |
| Database latency | `cove_database_latency_seconds`, `cove_database_up` | Measured: one `SELECT 1` on an open connection per sample. It is not the latency of real queries |
| Report time | `cove_report_duration_seconds{kind}`, `cove_report_runs_total{kind,status}`, `cove_report_failures_24h{site}` (DB) | Measured: generation and storage, without the wait in the queue |
| Backup age | `cove_backup_age_seconds` | Measured only when the backup tool writes the marker below; absent otherwise |

Also exported: `cove_import_failures_24h{site,reason}`, `cove_worker_consumer_connected{consumer}`,
`cove_worker_role_last_success_timestamp_seconds{role}`, `cove_certificate_not_after_timestamp_seconds{certificate}`,
`cove_certificate_readable{certificate}`, `cove_server_certificate_not_after_timestamp_seconds` (the certificate this
replica answers with; absent behind an ingress or proxy), `cove_metrics_sites_failed`, `cove_metrics_series_dropped_total`.

**Not measured by COVE:** disk space of PostgreSQL and an S3 store, API request latency, certificates not
listed in the configuration, CPU and memory. Use the exporters of those systems.

### Backup marker

After a backup has completed, the backup tool writes `.cove-last-backup.json` to the root of the evidence store: the
directory `Cove__EvidenceStore__DirectoryPath` (to a temporary name first, then renamed), or the root of the bucket with S3:

```json
{ "completedAt": "2026-12-22T02:00:00Z" }
```

With `Cove__EvidenceStore__Kind=Database` there is no such file: the tool sets `"LastBackupAt"` in the one row of `InstanceState`, as an
administrator of the database.

`completedAt` is UTC and ends in `Z`. Other properties are allowed and ignored. COVE reports no age when the file is
missing, unreadable, larger than 64 KiB, has no such time, or states a time more than five minutes in the future. The
marker is a statement by the backup tool, not proof that a restore works.

### Labels

Allowed label names are fixed in `CoveMetrics.AllowedLabels`; any other name is removed before a series is created. There
are no host, user, address, file name or ID labels. Open values are bounded per process, and the rest is merged into `_other`:
50 sites, 500 sources (each created by a platform administrator), 50 adapters and 50 report kinds (both fixed by the
release). No metric holds more than 2000 series; `cove_metrics_series_dropped_total` counts what was refused.

A sample runs about seven short queries per site, at most once per `SampleSeconds` and replica, and only when scraped.

## Logs

The API and the worker write one JSON object per line to standard output: `time`, `level`, `service`, `category`,
`message`, `traceId`, `spanId`, and where known `site`, `runId`, `messageId`, `correlationId` and the named values of the
message. In the API, `correlationId` is the value returned as `X-Correlation-ID` and as `traceId` in a problem response.
The worker starts one trace per queue message; it does not continue the trace of the request. The line that ends an import
carries the correlation ID of the request that queued it; reports do not store one. The one-off commands (`migrate`, `seed-demo`,
`demo-token`) and the configuration errors at start write plain text.

Every line passes one redaction filter, and configuration cannot select another format. It removes connection strings,
passwords, tokens, cookies, authorization headers, private keys and sign-in codes by field name and by shape. Exception
messages are withheld, because databases and parsers quote rejected values in them; the type, SQL error code (`sqlState`) and stack
remain. **Limit:** file content in free text has no shape to recognize. Code must not log content; the filter only withholds
fields with names such as `row`, `payload` or `content`.

## Alert rules

[`alerts.yaml`](alerts.yaml) is a Prometheus rule file. Thresholds are starting points, not agreed objectives. Checks:

- `python3 deploy/observability/check_alerts.py` (needs PyYAML): structure, labels, runbook files, and metric names against `CoveMetrics.cs`;
- `MetricsExpositionTests` in `tests/Cove.UnitTests`: every metric named in a rule is an instrument of the running code;
- `promtool check rules alerts.yaml` and `promtool test rules alerts.test.yaml`, where promtool is available.
