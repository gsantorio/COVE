# Kubernetes and OpenShift

The chart is `deploy/helm/cove`. It runs the COVE console and API, the worker pools and one migration job. It does not run a database or an object store: the database must exist first, and the object store if you use one. An identity service is optional.

**Status.** The chart was installed on a disposable cluster on one machine (kind, three nodes, `tools/cluster-test.sh`) with a single PostgreSQL without TLS and a test object store. It kept working and lost no import when an API pod or all workers were removed. An upgrade from 0.2.0 with sample data kept every total, and the image of 0.2.0 then ran again on the newer database. That is not evidence of high availability. `helm rollback` itself, an upgrade with an identity provider, the setup code on a cluster, OpenShift and whether the network policies are enforced were not tested. Resource requests and limits are starting points that have not been measured under load.

## What the chart creates

| Object | Purpose |
|---|---|
| Deployment `<name>-api` | Console and API on port 8080 |
| Deployment `<name>-worker-<pool>`, one per `workers` entry | Worker roles `import`, `report`, `scheduler`; each pool has its own replicas, roles and resources |
| Job `<name>-migrate` | Schema migration, before install and before each upgrade; one job, not one per replica |
| Job `<name>-seed-demo` | Only with `demo.sampleDataEnabled`; refused in Production and Pilot |
| Service, optional Ingress, optional OpenShift Route | Both exposures are off by default |
| ConfigMap | Non-secret settings |
| NetworkPolicies, PodDisruptionBudgets, optional HorizontalPodAutoscalers | See below |

The chart needs Kubernetes 1.27 or later.

## Before installing

### Database
Use a PostgreSQL 18 that you operate: a single server for one site, or a cluster with failover for high availability. Set `database.host` to one name that always reaches the server that accepts writes. The chart takes one name, not a list. COVE does not spread reads over replicas.

Your database administrator prepares it once: the database `cove`, the group roles `cove_app` and `cove_reporting`, and two logins. `cove_migrator` owns the database and is used only by the migration job. `cove_service` runs COVE and belongs to `cove_app` and to nothing else. The exact SQL is in [The database](database.md). Neither login may be a superuser or have `BYPASSRLS`: row-level security would then not hold.

**Connection poolers.** A pooler in transaction mode breaks the rule that keeps sites apart. [The database](database.md) says what to use instead.

**Number of connections.** Each API and worker pod opens at most `database.maximumPoolSize` connections (20 by default). `ha.yaml` can reach 6 API and 7 worker pods: 260 connections. The server's `max_connections` is 100 by default. Raise it, or lower the pool size.

**Encryption.** `database.sslMode: VerifyFull` is the default: encrypted, with the server's certificate and name checked. Production and Pilot also accept `VerifyCA`, and nothing weaker. Put a private certificate authority in `trust.caBundleConfigMap`.

**The queue** of waiting work is a table in this database. There is no message broker.

The session key ring is stored in this database by default (`identity.keyRing: database`). Anyone who can read that table can forge a session. Protect database backups accordingly.

### Evidence store
Finished reports and uploads in transit are stored here. `evidenceStore.kind` says where:

| Kind | Needs | High availability |
|---|---|---|
| `s3` (default) | A private bucket that already exists, with versioning and access rules set by you. COVE never creates buckets. Addressing is path style. Production and Pilot require an `https` endpoint | Yes, as far as the bucket has it |
| `database` | Nothing more: no claim, no bucket, no Secret. The files are in PostgreSQL. [Files in the database](database.md#files-in-the-database) says how much room they take and when S3 is better | Yes, as far as the database has it |
| `directory` | An existing PersistentVolumeClaim shared by the API, import and report pods. More than one node needs a ReadWriteMany claim. With ReadWriteOnce all these pods must run on the same node, and losing it stops all of them | Only with ReadWriteMany. Set `readWriteMany: true` only when it is true: the chart cannot check it |

`database` was rendered and checked with `helm template`, not installed on a cluster.

### Identity
Nothing has to exist before the installation. COVE has accounts of its own, and the first one is made in the browser with a setup code: see [First launch](#first-launch). Sign-in providers (OpenID Connect) are added in the console afterwards; [Sign-in and first access](sign-in.md) has the steps.

API pods must reach each provider. Name their addresses in `networkPolicy.egress.identity`, or no sign-in through them can work. The port is 443 unless you give `ports`.

The values `identity.authority`, `clientId`, `audience` and `existingSecret` add one more provider from the chart, as in 0.2.0. Its redirect address is `https://<console host>/auth/callback`. Leave them empty if you do not need it. A program that calls the API with a token of its own still needs this provider.

### Secrets
The chart refers to existing Secrets and never contains or creates a value. Create them with your own secret process.

| Value | Default keys | Mounted in |
|---|---|---|
| `database.existingSecret` | `password` | API, workers |
| `migration.existingSecret` | `password` | migration job only |
| `identity.existingSecret` | `client-secret` | API; only with `identity.authority`. Leave the name empty for a public client |
| `evidenceStore.s3.existingSecret` | `access-key`, `secret-key` | API, import, report |
| `connectors.existingSecret` | one key per reference name | API, import |
| `notifications.existingSecret` | `token` | pools with the role scheduler |
| `ingress.tlsSecret`, `route.tlsSecret` | standard TLS Secret | the ingress controller or router |
| `image.pullSecrets` | standard pull Secret | node image pulls |

Secrets are read at startup. After rotating one, restart the Deployments: `kubectl -n cove rollout restart deployment -l app.kubernetes.io/instance=cove`.

## Install

```bash
helm lint deploy/helm/cove -f my-values.yaml
helm template cove deploy/helm/cove -n cove -f my-values.yaml > rendered.yaml   # review this
helm install cove deploy/helm/cove -n cove -f my-values.yaml --wait --timeout 15m
```

Run `helm template` as well as `helm lint`: lint checks the value schema but does not stop on the combination checks below.

Start from an example in `deploy/helm/cove/examples/`:

| File | Shape |
|---|---|
| `single-site.yaml` | One replica of each component, evidence on an existing claim |
| `ha.yaml` | Three API replicas, two or more of each worker, one replica per node, S3 |
| `disconnected.yaml` | Private registry by digest, private certificate authority, OpenShift Route |

`values.yaml` documents every value and `values.schema.json` refuses unknown ones. Rendering also stops when:

- the environment is Production or Pilot and demo sign-in, sample data, a demo token key, a fixed clock or login provisioning is set, the database connection is not verified and encrypted, or the S3 endpoint is not `https`;
- the migrator and the application would share a login or a Secret key;
- a worker role is in no enabled pool;
- `highAvailability.enabled` is set with fewer than two API replicas, an evidence directory not marked ReadWriteMany, no disruption budgets or no spread across nodes;
- network policies are on and a required destination has no peer.

If the first migration fails, the release is marked failed. Read `kubectl -n cove logs job/cove-migrate`, fix the cause and run `helm upgrade --install`. The job and its NetworkPolicy are Helm hooks: they stay after success for their logs, and `helm uninstall` does not remove them.

### First launch
Open the console. Until there is a root administrator, it shows only the Setup page, which asks for a setup code. Read it with:

```bash
kubectl -n cove exec deploy/cove-api -- dotnet /app/api/Cove.Api.dll setup-code
```

Each run prints a new code; only the newest works, and only once. Whoever may run commands in the API pod can read it, so limit that right. When COVE is set up, the command prints no code and ends with exit code 3. If the root administrator's password is lost, the same command with `reset-root` in place of `setup-code` gives a new temporary one.

### Disconnected sites
Load the image into the private registry and set `image.registry` and `image.digest`. Nothing in the chart refers to a public registry, and `pullPolicy` is `IfNotPresent`. Put a private certificate authority in a ConfigMap and name it in `trust.caBundleConfigMap`; it is added to the image's own roots. Offline package intake needs `offline.instance` and `offline.trustStoreConfigMap` with public keys only.

## Health and availability

| Pod | Ready when | Restarted when |
|---|---|---|
| API | Database reachable, its version fits, evidence store available | `/health/live` fails for about a minute |
| import, report pools | Database reachable, its version fits, and the evidence store available where the pool uses it | `/health/live` on the monitoring port fails, or the process exits |
| scheduler pool | Database reachable, its version fits | The same |

Being ready does not prove that messages are processed: watch the age of the oldest queue item as well. The worker's checks use the monitoring port described at the end of this guide. What to watch, and how to send alerts: [Knowing when something is wrong](monitoring.md).

API readiness depends on shared services. When the database or evidence store is down, every API replica becomes not ready and the console is unavailable. That is one shared failure, and more replicas do not help.

The version fits when the database has exactly the migrations that the image knows. Otherwise `/health/ready` answers 503 with a `reason`, and a worker takes no job. What keeps several replicas right, with the test for each: [Several API and worker processes](several-processes.md).

### Failure domains

| Lost | Effect with `ha.yaml` and replicated services | Still depends on |
|---|---|---|
| One API pod or node | Other replicas serve; sessions are valid on any replica | Spare capacity on another node |
| One worker | Its unfinished jobs are picked up again; a finished job has no second effect | Another replica of that pool |
| The PostgreSQL server that accepts writes | Requests and work stop until failover finishes, then go on | Your PostgreSQL cluster |
| Object store, with `s3` | API not ready, reports and imports fail | The store's own replication |
| Identity service | New sign-ins fail; existing sessions last up to 8 hours | The issuer |

`topologySpread.hostname: DoNotSchedule` leaves a replica pending rather than place two on one node. `ha.yaml` therefore needs at least three schedulable nodes. Zones are a preference by default.

### Connection retry

| Connection | Behavior |
|---|---|
| PostgreSQL, application | Short failures are retried; then the request or the attempt at the job fails |
| PostgreSQL, migration job | Retried, then the pod fails; the job starts up to 3 more pods within 30 minutes |
| Failed job | Repeated after about 5, 20, 80 and 320 seconds, each with up to a quarter more. After five attempts it is set aside. `requeue` puts it back: `kubectl -n cove exec deploy/cove-api -- dotnet /app/api/Cove.Api.dll requeue --site CODE --queue import`. See [Growing queues](../runbooks/growing-queues.md) |

### Scaling
Worker pools scale by `replicas`; each replica handles one job at a time. `autoscaling` adds a CPU-based autoscaler and needs a metrics server. Import and report work is often limited by the database, so CPU is a weak signal. **Scaling on queue depth is not provided**: it needs an external metrics adapter and your own autoscaler.

There is no limit on concurrent imports per source. `Cove:Limits:MaxConcurrentImportsPerSource` exists in the configuration but is not enforced, so the chart does not offer it. More import replicas can mean more parallel load on a source.

## Network policies
Every pod of the release is denied traffic in both directions, except:

- API: in from `networkPolicy.ingress.from` on port 8080; out to the database, object store, identity and connectors.
- import: database, object store and connectors. report: the same without connectors. scheduler: database, and the alert address (`networkPolicy.egress.notifications`) when `notifications.webhookUrl` is set.
- release jobs: database.
- all: DNS.

Peers use Kubernetes syntax (`ipBlock`, `namespaceSelector`, `podSelector`). A CIDR cannot name a host, so update it when a service moves. Ports apply after Service translation: give `ports` when the target pod listens on another port. `connectors.to` is empty until you pull from a source over the network.

The policies need a network plug-in that enforces them, and do not cover other pods in the namespace. If the namespace already denies all traffic, the hook brings its own policy for the first migration.

The API trusts `X-Forwarded-Proto` and `X-Forwarded-For` (`api.trustForwardedHeaders`), which sign-in behind a TLS proxy needs. The ingress policy is what stops another pod from sending them. If you turn policies off, restrict access another way.

Traffic from the ingress controller to the pod is plain HTTP inside the cluster.

## OpenShift
- Leave `podSecurity` unset. The pods run under `restricted-v2` settings: arbitrary non-root user, read-only root file system, no capabilities, no privilege escalation, the runtime's default seccomp profile. OpenShift supplies the user and volume group.
- On other platforms the image's user 1654 is used. Set `podSecurity.fsGroup: 1654` if a mounted claim is not writable.
- Set `networkPolicy.egress.dns` to namespace `openshift-dns` and port 5353, and let in the router by the label `network.openshift.io/policy-group: ingress`. A router on the host network may need a different peer.
- The Route ends TLS at the router, redirects HTTP and disables sticky cookies. `route.tlsSecret` uses the `externalCertificate` field: it needs a release that supports it and permission for the router to read that Secret. Leave it empty to use the router's certificate.
- The release jobs use the namespace's `default` service account, because they run before the chart's own exists. No pod mounts a service account token.

## Upgrade and rollback
Schema changes follow expand, backfill, contract, so the previous image keeps working on the new schema until a contract release.

1. Back up the database and evidence store at one cutoff.
2. Read the release notes. If the release contains a contract step, confirm that no older image is still running and that you will not need to go back to one.
3. Take the chart of the new release, change `image.tag` or `image.digest`, and run `helm upgrade ... --wait`. The job migrates first. If it fails, the old pods stay in place.
4. New API pods become ready only when no migration is pending. Old pods are replaced one at a time.

**Old pods and a newer database.** By itself, an image from 0.9.0 on is not ready once the database is newer than it is. The chart switches that check off (`database.acceptNewerSchema: true`, which sets `Cove__Database__AcceptNewerSchema`), so the pods of the earlier image keep serving after the job until the rolling update replaces them, as before 0.9.0. Set it to `false` if an earlier image must never serve on a newer database; the console is then unavailable from the end of the job until the first new pod is ready. A pod that is newer than the database is never ready, whatever this value says.

**From 0.2.0 to 0.3.0:** keep your values. The provider in `identity.*` goes on working, and nothing changes at the provider. Use the chart of 0.3.0 together with the image of 0.3.0: the image of 0.2.0 does not start without `identity.authority`. Afterwards an administrator can create the root administrator with a setup code. It was run on the test cluster with sample data, not with an identity provider.

**From 0.1.0 there is no upgrade.** It kept its data in SQL Server. Install the present version as a new release in its own namespace, with a new database. No data is carried over.

If an update of the database takes too long or your site wants to review it first, a database administrator can apply `migrations/cove-idempotent.sql` of the [offline package](offline-install.md) as `cove_migrator`. It skips what is already there. Then run `helm upgrade`: the job finds nothing left to do. This was not rehearsed.

To go back to the previous image, run `helm rollback cove`. It does not run the migration job, and nothing removes the newer schema. With `database.acceptNewerSchema: true` (the default) its pods become ready on the newer schema; with `false` they do not. This is safe after an expand or backfill release. After a contract release, restore the database backup instead; that loses later data.

Check settings as well as the image when rolling back: an older image may not know a newer one. In particular, an image from before the database key ring needs `identity.keyRing: path` in Production. Changing the key ring signs everyone out.

## Not provided
- PostgreSQL, object storage, or their backups and monitoring.
- Certificates, an ingress controller, a secret manager or image signature checks.
- Queue-depth scaling, a metrics adapter or dashboards. Alert rules for Prometheus are in `deploy/observability/alerts.yaml`; the chart does not install them.
- Encryption between the ingress controller and the pods.
- Failover between clusters or regions.
- An enforced limit on concurrent imports per source.

## Test dependencies
`deploy/helm/test-deps/` holds a single PostgreSQL 18 and SeaweedFS for a disposable namespace. **They are for tests only and must never carry real data.** Each file lists the Secrets the caller creates. The bucket is created after SeaweedFS is ready:

```bash
kubectl -n "$NS" exec test-seaweedfs-0 -- sh -c "echo 's3.bucket.create -name cove-evidence' | weed shell"
```

Neither uses TLS here, so COVE must run with `environment: Demo` or `Development`. Deleting the namespace deletes the data.

## Monitoring port
Every API and worker pod serves `/metrics`, `/health/live` and `/health/ready` without authentication on `monitoring.port` (default 9090). The Service, Ingress and Route do not expose it. Worker readiness and liveness use it. Allow your Prometheus pods with `networkPolicy.monitoring.from`; empty means nobody can scrape. Set `monitoring.enabled: false` only for an image built before gate G4. Workers then have no liveness check, and are ready when they hold a connection to the database.
