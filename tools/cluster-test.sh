#!/usr/bin/env bash
# Deploys the chart to a DISPOSABLE kind cluster and exercises replica loss. Everything is synthetic.
#
#   tools/cluster-test.sh              create kind cluster "cove-test", run the drills, delete the cluster
#   COVE_CLUSTER_KEEP=1 ...            keep the cluster afterwards for inspection
#   COVE_CLUSTER_PREVIOUS=<image tag>  also run the upgrade and rollback drill from that earlier cove/app image (0.2.0 or
#                                      later: an older one does not know PostgreSQL)
#
# It refuses any context that is not the kind cluster it created. A single-machine cluster shows that the chart
# installs and that the application tolerates losing a pod; it is NOT evidence of availability across real nodes,
# zones or a highly available database: the test services here are single instances.
set -euo pipefail
cd "$(dirname "$0")/.."
export PATH="/usr/local/bin:$PATH"
TAG=cluster-test   # not cove/app:dev: the demo and the lab run on that one
NAME=cove-test; CTX="kind-$NAME"; NS=cove-test; REL=cove; PORT="${COVE_CLUSTER_PORT:-18080}"
OUT=artifacts/cluster-test; mkdir -p "$OUT"; LOG="$OUT/drills.log"; : > "$LOG"
say() { echo "$*" | tee -a "$LOG"; }
die() { say "cluster-test: FAILED: $*"; exit 1; }
for t in kind kubectl helm docker jq curl; do command -v "$t" >/dev/null || die "$t is required"; done
k() { kubectl --context "$CTX" -n "$NS" "$@"; }
PF=""
cleanup() {
  [ -z "$PF" ] || kill "$PF" 2>/dev/null || true
  if [ "${COVE_CLUSTER_KEEP:-0}" != 1 ]; then kind delete cluster --name "$NAME" >/dev/null 2>&1 || true; docker image rm "cove/app:$TAG" >/dev/null 2>&1 || true; fi
}
trap cleanup EXIT

say "== chart: lint and render"
for e in single-site ha disconnected; do
  helm lint deploy/helm/cove -f "deploy/helm/cove/examples/$e.yaml" >/dev/null || die "helm lint $e"
  helm template cove deploy/helm/cove -n cove -f "deploy/helm/cove/examples/$e.yaml" >/dev/null || die "helm template $e"
done
say "  three examples lint and render"

say "== disposable cluster $NAME (one control plane, two workers)"
kind delete cluster --name "$NAME" >/dev/null 2>&1 || true
kind create cluster --name "$NAME" --wait 180s --config - >/dev/null 2>&1 <<'KIND' || die "kind could not create the cluster"
kind: Cluster
apiVersion: kind.x-k8s.io/v1alpha4
nodes: [{ role: control-plane }, { role: worker }, { role: worker }]
KIND
[ "$(kubectl config current-context)" = "$CTX" ] || die "unexpected kubectl context"

say "== images: build the application image and load everything into the cluster (no pulls inside it)"
docker build -q -t "cove/app:$TAG" -f deploy/images/Dockerfile . >/dev/null
IMAGES=("cove/app:$TAG" postgres:18 chrislusf/seaweedfs:latest)
[ -z "${COVE_CLUSTER_PREVIOUS:-}" ] || IMAGES+=("cove/app:$COVE_CLUSTER_PREVIOUS")
# 'kind load' imports every platform of an image and fails when only this machine's platform is stored locally, so each
# image is saved for this platform and imported node by node.
for i in "${IMAGES[@]}"; do
  docker image inspect "$i" >/dev/null 2>&1 || die "image $i is not present locally"
  docker save --platform linux/amd64 "$i" -o "$OUT/image.tar" || die "could not save $i"
  for n in $(kind get nodes --name "$NAME"); do docker exec -i "$n" ctr --namespace=k8s.io images import --platform linux/amd64 - < "$OUT/image.tar" >/dev/null 2>&1 || die "could not load $i into $n"; done
done
rm -f "$OUT/image.tar"

say "== test services (single instances, test only) with generated credentials"
kubectl --context "$CTX" create namespace "$NS" >/dev/null
gen() { head -c 24 /dev/urandom | base64 | tr -dc 'A-Za-z0-9' | head -c 28; }
ADMIN="$(gen)"; DBP="$(gen)"; S3A="cove$(gen | tr 'A-Z' 'a-z' | head -c 10)"; S3S="$(gen)"
k create secret generic test-postgres --from-literal=password="$ADMIN" >/dev/null
k create secret generic test-seaweedfs --from-literal=s3.json="{\"identities\":[{\"name\":\"cove\",\"credentials\":[{\"accessKey\":\"$S3A\",\"secretKey\":\"$S3S\"}],\"actions\":[\"Admin\",\"Read\",\"Write\",\"List\"]}]}" >/dev/null
k create secret generic cove-db --from-literal=password="$DBP" >/dev/null
k create secret generic cove-demo --from-literal=token-key="$(gen)$(gen)" >/dev/null
k create secret generic cove-s3 --from-literal=access-key="$S3A" --from-literal=secret-key="$S3S" >/dev/null
unset ADMIN DBP S3S
k apply -f deploy/helm/test-deps/ >/dev/null
for s in test-postgres test-seaweedfs; do k rollout status "statefulset/$s" --timeout=420s >/dev/null || { k get pods; k describe pod "$s-0" | tail -20; die "$s did not become ready"; }; done
for _ in $(seq 1 30); do k exec test-seaweedfs-0 -- sh -c "echo 's3.bucket.create -name cove-evidence' | weed shell" >/dev/null 2>&1 && break; sleep 2; done

VALUES="$OUT/values.yaml"
cat > "$VALUES" <<'VAL'
environment: Demo
highAvailability: { enabled: true }
image: { repository: cove/app }
database: { host: test-postgres, user: cove_service, existingSecret: { name: cove-db }, sslMode: Disable, maximumPoolSize: 10 }
migration: { user: postgres, existingSecret: { name: test-postgres }, provisionApplicationLogin: true }
demo: { signInEnabled: true, sampleDataEnabled: true, machineTokenSecret: { name: cove-demo } }
evidenceStore: { kind: s3, s3: { endpoint: "http://test-seaweedfs:8333", bucket: cove-evidence, existingSecret: { name: cove-s3 } } }
api: { replicas: 2 }
# The default (ScheduleAnyway) let both replicas land on one node in one run of this test; the HA rule is the hard one.
topologySpread: { hostname: DoNotSchedule }
networkPolicy:
  ingress: { from: [{ podSelector: { matchLabels: { role: test-client } } }] }
  egress:
    database: { to: [{ podSelector: { matchLabels: { app: test-postgres } } }] }
    objectStore: { to: [{ podSelector: { matchLabels: { app: test-seaweedfs } } }] }
VAL
install() { # image-tag [extra helm arguments]
  local tag="$1"; shift
  helm --kube-context "$CTX" upgrade --install "$REL" deploy/helm/cove -n "$NS" -f "$VALUES" --set image.tag="$tag" "$@" --wait --timeout 10m >/dev/null 2>"$OUT/helm.err" || { cat "$OUT/helm.err" | tail -5; k get pods; k logs -l app.kubernetes.io/component=migrate --tail=20 2>/dev/null | cut -c1-300; die "helm install of $tag failed"; }
}
FIRST="${COVE_CLUSTER_PREVIOUS:-$TAG}"
say "== helm install (image $FIRST): migration job once, then two API replicas and the worker pools"
# An image from before the monitoring port needs the older worker probe.
PREV_ARGS=(--set monitoring.enabled=false)
if [ -n "${COVE_CLUSTER_PREVIOUS:-}" ]; then install "$FIRST" "${PREV_ARGS[@]}"; else install "$FIRST"; fi
k get pods -o wide --no-headers | awk '{print "  "$1" "$3" "$7}' | tee -a "$LOG"
apis() { k get pods -l app.kubernetes.io/component=api --field-selector=status.phase=Running -o json | jq -r '.items[] | select(.metadata.deletionTimestamp==null) | select(any(.status.conditions[]; .type=="Ready" and .status=="True")) | .metadata.name'; }
[ "$(apis | wc -l)" -ge 2 ] || die "fewer than two ready API pods"
[ "$(k get pods -l app.kubernetes.io/component=api -o json | jq -r '[.items[].spec.nodeName] | unique | length')" -ge 2 ] || die "the API replicas are on one node"
say "  API replicas run on separate nodes"
[ "$(k get jobs -o json | jq '[.items[] | select(.metadata.name|test("migrate")) | .status.succeeded] | add')" = 1 ] || die "the migration job did not run exactly once"

forward() { # target (pod/x or svc/x)
  [ -z "$PF" ] || { kill "$PF" 2>/dev/null || true; wait "$PF" 2>/dev/null || true; }
  # kubectl itself, not the function k: $! would then be a shell around it, and the old tunnel would stay up when that is
  # killed, so that a check of one pod would go on asking another.
  kubectl --context "$CTX" -n "$NS" port-forward "$1" "$PORT:8080" >/dev/null 2>"$OUT/port-forward.log" & PF=$!
  for _ in $(seq 1 40); do kill -0 "$PF" 2>/dev/null || break; curl -fsS -m 2 "http://127.0.0.1:$PORT/health/live" >/dev/null 2>&1 && return 0; sleep 0.5; done
  tail -3 "$OUT/port-forward.log"; die "could not reach $1"
}
export COVE_URL="http://127.0.0.1:$PORT"
# shellcheck source=tools/lib/api.sh
source tools/lib/api.sh
trap 'rm -rf "$COVE_TMP"; cleanup' EXIT
W='from=2026-12-01T00:00:00Z&to=2026-12-02T00:00:00Z'
totals() { echo "$(cove_get west "/api/v1/coverage?$W" | jq -c '[.eligible,.full,.partial,.stale,.unseen]') $(cove_get west "/api/v1/capability?$W" | jq -c '[.total,.offered,.negative,.untested]') services=$(cove_get west "/api/v1/services?$W" | jq '.items|length') imports=$(cove_get west /api/v1/imports | jq '[.items[]|select(.status=="succeeded")]|length')"; }
load() {
  cove_login demo:ops
  cove_import_file west west-cmdb fixtures/payroll/west/cmdb-snapshot.json true >/dev/null
  cove_import_file west west-cipherazzi fixtures/payroll/west/cipherazzi-baseline-a.jsonl >/dev/null
  cove_import_file east east-cmdb fixtures/payroll/east/cmdb-snapshot.json true >/dev/null
}
mapfile -t A < <(apis)
forward "pod/${A[0]}"
say "== load synthetic fixtures through the API on ${A[0]} (API -> object store -> queue in the database -> worker)"
load
cove_login demo:ana.west
BEFORE="$(totals)"; say "  totals: $BEFORE"

say "== drill 1: the session made on ${A[0]} is honored by ${A[1]}"
forward "pod/${A[1]}"
[ "$(curl -s -o /dev/null -w '%{http_code}' -b "$JAR" "$COVE_URL/api/v1/me")" = 200 ] || die "the second replica rejected the session"
[ "$(totals)" = "$BEFORE" ] || die "the second replica reports different totals"
say "  ok: same session, same totals"

say "== drill 2: lose API replica ${A[0]}"
t0=$(date +%s); k delete pod "${A[0]}" --wait=false >/dev/null
[ "$(curl -s -o /dev/null -w '%{http_code}' -b "$JAR" "$COVE_URL/api/v1/me")" = 200 ] || die "the surviving replica stopped serving"
[ "$(totals)" = "$BEFORE" ] || die "totals changed after losing a replica"
k rollout status deployment -l app.kubernetes.io/component=api --timeout=300s >/dev/null
for _ in $(seq 1 120); do [ "$(apis | wc -l)" -ge 2 ] && break; sleep 1; done
NEW="$(apis | grep -v "^${A[1]}$" | head -1)"; [ -n "$NEW" ] || die "no replacement replica"
forward "pod/$NEW"
code="$(curl -s -o /dev/null -w '%{http_code}' -b "$JAR" "$COVE_URL/api/v1/me" || true)"
[ "$code" = 200 ] || { k logs "$NEW" --tail 15 | cut -c1-400 | tee -a "$LOG"; k get pods --no-headers | tee -a "$LOG"; die "the replacement replica $NEW answered $code to the earlier session"; }
[ "$(totals)" = "$BEFORE" ] || die "the replacement replica reports different totals"
say "  ok: survivor kept serving; replacement $NEW ready after $(( $(date +%s) - t0 ))s and honors the earlier session"

say "== drill 3: lose every import worker while an import is queued"
WSEL="$(k get deploy -o json | jq -r '.items[] | select(.metadata.labels["app.kubernetes.io/component"]!="api") | .metadata.name' | tr '\n' ' ')"
say "  worker deployments: $WSEL"
cove_login demo:ops
for d in $WSEL; do k scale deploy "$d" --replicas=0 >/dev/null; done
k wait --for=delete pod -l 'app.kubernetes.io/component notin (api,migrate,seed-demo)' --timeout=120s >/dev/null 2>&1 || true
forward "pod/$NEW"   # port-forward sessions do not survive long idle spells reliably; open a fresh one
id="$(curl -fsS -b "$JAR" -H "X-Cove-Site: west" -H "X-CSRF-Token: $(cove_csrf)" --form-string 'manifest={"sourceCode":"west-cipherazzi","completeSnapshot":false}' -F "file=@fixtures/payroll/west/cipherazzi-replay.jsonl" "$COVE_URL/api/v1/imports/preview" | jq -r .id)"
sleep 3
[ "$(cove_get west "/api/v1/imports/$id" | jq -r .status)" != previewed ] || die "an import was processed with no worker running"
say "  import $id accepted by the API and waiting: $(cove_get west "/api/v1/imports/$id" | jq -r .status)"
t0=$(date +%s); for d in $WSEL; do k scale deploy "$d" --replicas=1 >/dev/null; done
cove_wait_import west "$id" previewed >/dev/null || die "the queued import was not processed after the workers returned"
id2="$(curl -fsS -b "$JAR" -H "X-Cove-Site: west" -H "X-CSRF-Token: $(cove_csrf)" -X POST "$COVE_URL/api/v1/imports/$id/commit" | jq -r .id)"
# Kill the worker pods again right after the commit is queued: the job must be picked up again, and applied once.
k delete pod -l 'app.kubernetes.io/component notin (api,migrate,seed-demo)' --wait=false >/dev/null
st="$(cove_wait_import west "$id2" 'succeeded|partial')" || die "the import did not finish after worker loss: $st"
say "  ok: finished $st $(( $(date +%s) - t0 ))s after the workers returned, counts $(cove_get west "/api/v1/imports/$id2" | jq -c .counts)"
cove_import_file west west-cipherazzi fixtures/payroll/west/cipherazzi-replay.jsonl >/dev/null
cove_login demo:ana.west
AFTER="$(totals)"; say "  totals after replay: $AFTER"
[ "${AFTER% imports=*}" = "${BEFORE% imports=*}" ] || die "a redelivered or replayed import changed the totals"
say "  ok: redelivery and replay changed no total"

if [ -z "${COVE_CLUSTER_PREVIOUS:-}" ]; then
  say "== monitoring port: metrics from an API pod and a worker pod"
  for target in "$NEW" "$(k get pods -l app.kubernetes.io/component=worker-import -o name | head -1)"; do
    kubectl --context "$CTX" -n "$NS" port-forward "$target" 19090:9090 >/dev/null 2>&1 & MP=$!
    for _ in $(seq 1 20); do curl -fsS -m 2 http://127.0.0.1:19090/health/live >/dev/null 2>&1 && break; sleep 0.5; done
    n="$(curl -fsS -m 10 http://127.0.0.1:19090/metrics | grep -c '^cove_' || true)"; kill "$MP" 2>/dev/null || true; wait "$MP" 2>/dev/null || true
    [ "$n" -gt 0 ] || die "$target serves no cove_ metrics on the monitoring port"
    say "  ${target#pod/}: $n metric samples"
  done
  # The public port answers unknown paths with the console page, so look at the content, not the status.
  ! curl -s "$COVE_URL/metrics" | grep -q '^cove_' || die "the public port serves /metrics"
  say "  ok: the public port does not serve /metrics"
fi

say "== drill 4: network policy"
say "  $(k get networkpolicy --no-headers | wc -l) policies are installed; enforcement by the cluster network was NOT tested here"

if [ -n "${COVE_CLUSTER_PREVIOUS:-}" ]; then
  say "== drill 5: upgrade $COVE_CLUSTER_PREVIOUS -> this version (migration hook, rolling), then roll the image back"
  migrations() { k exec test-postgres-0 -- psql -X -U postgres -d cove -Atc 'SELECT count(*) FROM "__EFMigrationsHistory"'; }
  m0="$(migrations)"
  ( while true; do curl -s -o /dev/null -m 3 -w '%{http_code}\n' "$COVE_URL/health/ready" 2>/dev/null || echo 000; sleep 1; done ) > "$OUT/upgrade-probe.txt" & PROBE=$!
  install "$TAG"
  m1="$(migrations)"
  kill "$PROBE" 2>/dev/null || true
  say "  applied migrations: $m0 -> $m1"
  [ "$m1" -gt "$m0" ] || die "the upgrade applied no migration, so the drill proves nothing"
  mapfile -t A < <(apis); forward "pod/${A[0]}"
  cove_login demo:ana.west
  [ "$(totals)" = "$AFTER" ] || die "totals changed across the upgrade"
  say "  ok: totals unchanged after the upgrade"
  helm --kube-context "$CTX" upgrade "$REL" deploy/helm/cove -n "$NS" -f "$VALUES" --set image.tag="$COVE_CLUSTER_PREVIOUS" "${PREV_ARGS[@]}" --no-hooks --wait --timeout 10m >/dev/null || die "rolling the image back failed"
  mapfile -t A < <(apis); forward "pod/${A[0]}"
  cove_login demo:ana.west
  [ "$(totals)" = "$AFTER" ] || die "totals changed after the image rollback"
  cove_login demo:ops
  cove_import_file west west-cipherazzi fixtures/payroll/west/cipherazzi-replay.jsonl >/dev/null || die "the previous image could not import against the newer schema"
  say "  ok: previous image $COVE_CLUSTER_PREVIOUS serves the same totals and imports against the newer schema (the port-forward follows one pod, so request continuity during the roll was not measured)"
fi

k get pods -o wide --no-headers > "$OUT/pods.txt"; pulls="$(k get events 2>/dev/null | grep -ci 'pulling image' || true)"; say "image pulls inside the cluster: $pulls"
[ "$pulls" = 0 ] || die "the cluster pulled an image; the install was not self-contained"
say "cluster-test: ok (single-machine kind cluster, single-instance test services, synthetic data)"
