#!/usr/bin/env bash
# Backs up the synthetic demo, restores it into isolated resources and proves the copy is the same system at the cutoff.
# What each step shows and what it does not: docs/operations/backup-restore.md
# Leaves the demo stopped with its volumes kept. Exits non-zero on any mismatch.
set -euo pipefail
cd "$(dirname "$0")/.."
BK_NAME=restore-test
# shellcheck source=tools/lib/backup.sh
source tools/lib/backup.sh
[ -f .local/demo.env ] || bk_die "run 'make setup' first."
for t in docker jq openssl tar sha256sum curl; do command -v "$t" >/dev/null || bk_die "$t is required."; done
port="$(sed -n 's/^COVE_HTTP_PORT=//p' .local/demo.env)"
SOURCE_URL="http://127.0.0.1:${port:-8080}"
export COVE_URL="$SOURCE_URL"
# shellcheck source=tools/lib/api.sh
source tools/lib/api.sh

W="$(mktemp -d)"; chmod 700 "$W"
mkdir -p "$W/keys" "$W/secrets" "$W/source" "$W/restored"
BACKUP="$W/backup"
# With COMPOSE_PROJECT_NAME in the environment the demo has another project name, and the copy a name next to it.
COPY="${COMPOSE_PROJECT_NAME:-cove}-restore"
restore_stack() { COVE_RESTORE_SECRETS="$W/secrets" COVE_RESTORE_IMAGE="${IMAGE:-none}" docker compose -p "$COPY" --env-file .local/demo.env -f deploy/compose/restore.yaml "$@"; }
WORKER="" BACKUP_PID=""
cleanup() {
  local rc=$?
  set +e
  touch "$W/continue"; [ -z "$BACKUP_PID" ] || wait "$BACKUP_PID" 2>/dev/null
  [ -z "$WORKER" ] || docker unpause "$WORKER" >/dev/null 2>&1
  restore_stack --profile tools down -v --remove-orphans >/dev/null 2>&1
  tools/compose.sh stop >/dev/null 2>&1
  docker image rm cove/app:restore-test >/dev/null 2>&1
  rm -rf "$W" "$COVE_TMP"
  [ $rc -eq 0 ] || echo "restore-test: FAILED" >&2
}
trap cleanup EXIT
trap 'exit 130' INT TERM

FAILURES=0
pass() { echo "  ok    $*"; }
fail() { echo "  FAIL  $*"; FAILURES=$((FAILURES + 1)); }
same() { # label file-a file-b
  if [ -s "$2" ] && cmp -s "$2" "$3"; then pass "$1"; else fail "$1"; diff "$2" "$3" 2>/dev/null | head -8 | cut -c1-300 | sed 's/^/          /' || true; fi
}
equal() { # label expected actual
  if [ -n "$2" ] && [ "$2" = "$3" ]; then pass "$1: $3"; else fail "$1: expected '$2', found '$3'"; fi
}
wait_report() { # site id
  local s
  for _ in $(seq 1 120); do
    s="$(cove_get "$1" "/api/v1/reports/$2" | jq -r .status)"
    case "$s" in succeeded) return 0 ;; failed) return 1 ;; esac
    sleep 0.5
  done
  return 1
}
# Signs in as one synthetic user on one side; each keeps its own cookies.
as() { JAR="$COVE_TMP/$1-$2"; [ -s "$JAR" ] || cove_login "demo:$2"; }

WINDOW='from=2026-12-01T00:00:00Z&to=2026-12-02T00:00:00Z'
# A row's 'version' is the number of the transaction that last wrote it. A restore writes every row anew, so it must differ.
canonical() { jq -S 'walk(if type == "object" and (.version | type) == "string" and (.version | test("^[0-9a-f]{8}$")) then del(.version) else . end)'; }
# Everything a reader sees for the same dated question. Only that number is left out; any other difference is a failure.
capture() { # side directory
  local side="$1" d="$2" site user q id e
  for site in west east; do
    [ $site = west ] && user=ana.west || user=eli.east
    as "$side" "$user"
    q="$WINDOW&asOf=$AS_OF"
    for e in readiness coverage capability services; do cove_get $site "/api/v1/$e?$q" | canonical > "$d/$site-$e.json"; done
    for e in findings snapshots policies; do cove_get $site "/api/v1/$e" | canonical > "$d/$site-$e.json"; done
  done
  as "$side" ana.west
  id="$(jq -r '.items[] | select(.name == "Payroll") | .id' "$d/west-services.json")"
  cove_get west "/api/v1/services/$id?$q" | jq -S . > "$d/path-service.json"
  cove_get west "/api/v1/services/$id/dependencies?$q" | jq -S . > "$d/path-dependencies.json"
  cove_get west "/api/v1/observations?serviceId=$id&$q&limit=100" | jq -S . > "$d/path-observations.json"
  : > "$d/path-drawer.jsonl"; : > "$d/path-evidence.jsonl"
  for e in $(jq -r '.items[].id' "$d/path-observations.json"); do cove_get west "/api/v1/observations/$e?$q" | jq -cS . >> "$d/path-drawer.jsonl"; done
  # What the evidence drawer opens: every source record behind every observation of the path.
  for e in $(jq -r '.revisions[].evidenceId' "$d/path-drawer.jsonl" | sort -u); do cove_get west "/api/v1/evidence/$e" | jq -cS . >> "$d/path-evidence.jsonl"; done
}
download() { # site report-id file
  curl -fsS -b "$JAR" -H "X-Cove-Site: $1" -o "$3" "$COVE_URL/api/v1/reports/$2/download"
}

echo "== 1. source: start the synthetic demo"
restore_stack --profile tools down -v --remove-orphans >/dev/null 2>&1 || true
tools/demo.sh > "$W/demo.log" 2>&1 || { tail -20 "$W/demo.log" >&2; bk_die "the demo did not start."; }
DBC="$(tools/compose.sh ps -q db)"; API="$(tools/compose.sh ps -q api)"; WORKER="$(tools/compose.sh ps -q worker)"
IMAGE=cove/app:restore-test
docker tag "$(docker inspect -f '{{.Image}}' "$API")" "$IMAGE" || bk_die "the demo's image was replaced by another build while it started; run this again."

echo "== 2. source: capture what readers see, then leave work in progress"
as source ana.west
if [ "$(cove_get west /api/v1/snapshots | jq '[.items[] | select(.name == "Restore test baseline")] | length')" = 0 ]; then
  cove_post west /api/v1/snapshots '{"name":"Restore test baseline","from":"2026-12-01T00:00:00Z","to":"2026-12-02T00:00:00Z"}' >/dev/null
fi
AS_OF="$(date -u +%Y-%m-%dT%H:%M:%S.%3NZ)"
capture source "$W/source"
as source ana.west
# A report file from before the cutoff, to be served byte for byte by the restored system.
before="$(cove_post west /api/v1/reports "{\"kind\":\"evidenceRegister\",\"format\":\"xlsx\",\"from\":\"2026-12-01T00:00:00Z\",\"to\":\"2026-12-02T00:00:00Z\",\"asOf\":\"$AS_OF\"}" | jq -r .id)"
wait_report west "$before" || bk_die "the source did not generate $before."
download west "$before" "$W/source/before.xlsx"
# With the worker frozen, three dated reports stay in the queue and one upload stays staged across the cutoff.
docker pause "$WORKER" >/dev/null
request() { cove_post "$1" /api/v1/reports "{\"kind\":\"$2\",\"format\":\"json\",\"from\":\"2026-12-01T00:00:00Z\",\"to\":\"2026-12-02T00:00:00Z\",\"asOf\":\"$AS_OF\"}" | jq -r .id; }
r1="$(request west executiveReadiness)"; r2="$(request west evidenceRegister)"
as source eli.east; r3="$(request east executiveReadiness)"
QUEUED=("west $r1 executiveReadiness" "west $r2 evidenceRegister" "east $r3 executiveReadiness")
as source ops
curl -fsS -b "$JAR" -H 'X-Cove-Site: west' -H "X-CSRF-Token: $(cove_csrf)" --form-string 'manifest={"sourceCode":"west-cmdb","completeSnapshot":false}' \
  -F "file=@fixtures/payroll/west/cmdb-snapshot.json" -o /dev/null "$COVE_URL/api/v1/imports/preview"
echo "  queued across the cutoff: $r1, $r2 (west), $r3 (east) and one staged upload"

echo "== 3. source: back up, and keep writing between the database backup and the copy of the report files"
openssl ecparam -name secp384r1 -genkey -noout -out "$W/keys/backup.pem"
openssl pkey -in "$W/keys/backup.pem" -pubout -out "$W/keys/backup.pub"
openssl ecparam -name secp384r1 -genkey -noout 2>/dev/null | openssl pkey -pubout -out "$W/keys/other.pub"
tools/backup.sh --out "$BACKUP" --key "$W/keys/backup.pem" --after-database-hook "touch '$W/database-done'; while [ ! -e '$W/continue' ]; do sleep 0.1; done" > "$W/backup.log" 2>&1 &
BACKUP_PID=$!
while [ ! -e "$W/database-done" ]; do kill -0 $BACKUP_PID 2>/dev/null || { cat "$W/backup.log" >&2; bk_die "the backup failed."; }; sleep 0.1; done
docker unpause "$WORKER" >/dev/null; WORKER=""
# The source finishes its own copies of the queued reports, and creates one report that the backup must not know about.
for q in "${QUEUED[@]}"; do
  read -r site id kind <<<"$q"
  [ "$site" = west ] && as source ana.west || as source eli.east
  wait_report "$site" "$id" || bk_die "the source did not generate $id."
  download "$site" "$id" "$W/source/$site-$kind.report.json"
done
as source ana.west
LATE="$(cove_post west /api/v1/reports "{\"kind\":\"evidenceRegister\",\"format\":\"csv\",\"from\":\"2026-12-01T00:00:00Z\",\"to\":\"2026-12-02T00:00:00Z\"}" | jq -r .id)"
wait_report west "$LATE" || bk_die "the source did not generate $LATE."
LATE_SHA="$(cove_get west "/api/v1/reports/$LATE" | jq -r .sha256)"
touch "$W/continue"
if ! wait $BACKUP_PID; then BACKUP_PID=""; cat "$W/backup.log" >&2; bk_die "the backup failed."; fi
BACKUP_PID=""
sed 's/^/  /' "$W/backup.log"
M="$BACKUP/$BK_MANIFEST"
CUTOFF="$(jq -r .cutoff "$M")"

echo "== 4. simulated loss: one last write, then the whole source stack is stopped"
cove_get west "/api/v1/evidence/$(jq -r ".revisions[0].evidenceId" "$W/source/path-drawer.jsonl" | head -1)" >/dev/null
loss_sql() { printf '%s\n' "${1//CUTOFF/"'$CUTOFF'::timestamptz"}" | bk_sql "$DBC" cove; }
LAST_WRITE="$(loss_sql 'SELECT to_char(max("At") AT TIME ZONE '"'UTC', 'YYYY-MM-DD\"T\"HH24:MI:SS.US\"Z\"'"') FROM "AuditEvents";')"
LOSS_MS="$(loss_sql 'SELECT round(extract(epoch FROM max("At") - CUTOFF) * 1000)::bigint FROM "AuditEvents";')"
LOST_EVENTS="$(loss_sql 'SELECT count(*) FROM "AuditEvents" WHERE "At" > CUTOFF;')"
tools/compose.sh stop >/dev/null 2>&1
[ -z "$(tools/compose.sh ps -q --status running)" ] || bk_die "the source stack is still running."
pass "no source container is running from here on"

echo "== 5. tampering is refused before anything is restored"
refuses() { # label directory key
  local out
  if out="$(bk_verify "$2" "$3")"; then fail "$1 was accepted"; else pass "$1 -> $out"; fi
}
flip() { # file: inverts one byte in the middle, keeping the size
  local at=$(( $(stat -c %s "$1") / 2 )) v
  v=$(od -An -tu1 -j "$at" -N 1 "$1" | tr -d ' ')
  # shellcheck disable=SC2059 # the format is the octal escape of the new byte
  printf "\\$(printf '%03o' $((v ^ 255)))" | dd of="$1" bs=1 seek="$at" conv=notrunc status=none
}
for f in database.dump evidence-reports.tar; do
  cp -r "$BACKUP" "$W/tampered"; flip "$W/tampered/$f"
  refuses "one changed byte in $f" "$W/tampered" "$W/keys/backup.pub"; rm -rf "$W/tampered"
done
cp -r "$BACKUP" "$W/tampered"; sed -i "s/\"cutoff\": \"20/\"cutoff\": \"19/" "$W/tampered/$BK_MANIFEST"
refuses "an edited manifest" "$W/tampered" "$W/keys/backup.pub"; rm -rf "$W/tampered"
refuses "a manifest signed by someone else's key" "$BACKUP" "$W/keys/other.pub"

echo "== 6. restore into an isolated PostgreSQL, network and volume"
t0=$(bk_ms)
bk_verify "$BACKUP" "$W/keys/backup.pub" | sed 's/^/  /'; [ "${PIPESTATUS[0]}" -eq 0 ] || bk_die "the backup was refused."
t_verified=$(bk_ms)
# New secrets: the restored copy shares no credential with the source.
for s in postgres_password cove_db_password cove_migrator_password demo_token_key; do
  { head -c 64 /dev/urandom | base64 | tr -dc 'A-Za-z0-9' | cut -c1-32 | head -1 | tr -d '\n'; printf 'Aa1'; } > "$W/secrets/$s"; chmod 644 "$W/secrets/$s"
done
restore_stack up -d --wait db >/dev/null 2>&1 || { restore_stack logs --tail 20 db >&2; bk_die "the isolated PostgreSQL did not start."; }
RDB="$(restore_stack ps -q db)"
t_sql=$(bk_ms)
# The roles live in the server, not in the backup, and the rights in the backup name them: they come first, with new passwords.
restore_stack run --rm -T dbsetup > "$W/dbsetup.log" 2>&1 || { tail -5 "$W/dbsetup.log" >&2; bk_die "the roles could not be made."; }
bk_load_database "$RDB" cove < "$BACKUP/database.dump"
t_db=$(bk_ms)
restore_stack create api > "$W/create.log" 2>&1 || { tail -5 "$W/create.log" >&2; bk_die "the isolated API could not be created."; }
RVOLUME="$(docker inspect -f '{{range .Mounts}}{{if eq .Destination "/var/lib/cove/evidence"}}{{.Name}}{{end}}{{end}}' "$(restore_stack ps -aq api)")"
on_evidence() { docker run --rm -i --network none --read-only --cap-drop ALL --security-opt no-new-privileges -v "$RVOLUME:/var/lib/cove/evidence" -w /var/lib/cove/evidence --entrypoint sh "$IMAGE" -c "$1"; }
for a in evidence-staged.tar evidence-reports.tar; do on_evidence 'tar -xf - --no-same-owner' < "$BACKUP/$a"; done
RKEYS="$(docker inspect -f '{{range .Mounts}}{{if eq .Destination "/var/lib/cove/keys"}}{{.Name}}{{end}}{{end}}' "$(restore_stack ps -aq api)")"
docker run --rm -i --network none --read-only --cap-drop ALL --security-opt no-new-privileges -v "$RKEYS:/var/lib/cove/keys" -w /var/lib/cove/keys --entrypoint sh "$IMAGE" -c 'tar -xf - --no-same-owner' < "$BACKUP/key-ring.tar"
t_evidence=$(bk_ms)

# Compared before anyone signs in: signing in and reading evidence write audit rows of their own.
echo "== 7. restored data against the signed manifest"
bk_state "$RDB" cove > "$W/restored.state"
bk_state_json < "$W/restored.state" > "$W/restored.state.json"
for part in migration totals sites open snapshots security; do
  jq -S "if \"$part\" == \"migration\" then .application.migration else .$part end" "$M" > "$W/a.json"; jq -S ".$part" "$W/restored.state.json" > "$W/b.json"
  case $part in
    totals) label="row totals of all $(jq '.totals | length' "$M") tables" ;;
    sites) label="row counts per site ($(jq -r '[.sites[] | "\(.code): \([.rowCounts[]] | add) rows in \(.rowCounts | length) tables"] | join("; ")' "$M"))" ;;
    open) label="unfinished work per site, the queue included" ;;
    snapshots) label="stored digests of $(jq '.snapshots | length' "$M") dated snapshot(s)" ;;
    security) label="row-level security on $(jq .security.tablesWithRowSecurity "$M") tables, $(jq .security.policies "$M") policies, $(jq .security.grants "$M") grants, triggers and functions" ;;
    *) label="schema version $(jq -r .application.migration "$M")" ;;
  esac
  same "$label" "$W/a.json" "$W/b.json"
done
equal "snapshots whose digest, recomputed from the restored rows, matches the stored one" "$(jq '.snapshots | length' "$M")" "$(jq '[.snapshots[] | select(.contentDigest == .recomputedDigest)] | length' "$W/restored.state.json")"
[ "$(jq .security.policies "$M")" -gt 0 ] || fail "the backup holds no row-level security policy, so this run proves nothing about it"
# As the login COVE runs with: without a site in the session, no row of a site may be seen.
as_service() { # sql
  docker exec -i "$RDB" bash -c 'PGPASSWORD="$(cat)" exec psql -X -q -A -t -h db -U cove_service -d cove -c "$0"' "$1" < "$W/secrets/cove_db_password" 2>&1
}
equal "imports cove_service sees without a site" 0 "$(as_service 'SELECT count(*) FROM "ImportRuns"')"
equal "roles of cove_service, superuser, may pass row security" "cove_app|f|f" "$(bk_sql "$RDB" cove <<<"SELECT string_agg(g.rolname, ','), u.rolsuper, u.rolbypassrls FROM pg_roles u JOIN pg_auth_members m ON m.member = u.oid JOIN pg_roles g ON g.oid = m.roleid WHERE u.rolname = 'cove_service' GROUP BY 2, 3;")"
case "$(as_service 'DELETE FROM "AuditEvents"')" in *"permission denied"*) pass "cove_service may not delete audit events" ;; *) fail "cove_service may delete audit events" ;; esac
# Every index checked against its table, and every stored page read back with its checksum.
if docker exec "$RDB" pg_amcheck -U postgres -d cove --install-missing --heapallindexed >/dev/null 2>"$W/amcheck.log"; then pass "pg_amcheck reports no corruption"; else fail "pg_amcheck: $(head -3 "$W/amcheck.log")"; fi
on_evidence 'tar -cf - transient reports' > "$W/restored.tar"
bk_list_objects "$W/restored.tar" > "$W/restored-objects.tsv"; rm -f "$W/restored.tar"
same "all $(jq .evidence.objectCount "$M") evidence objects have the listed SHA-256, size and path" "$BACKUP/evidence-objects.tsv" "$W/restored-objects.tsv"
bk_references < "$W/restored.state" > "$W/restored-references.tsv"
same "the database refers to the same files as at the cutoff" "$BACKUP/evidence-references.tsv" "$W/restored-references.tsv"
equal "referenced files present with the digest the database recorded" "$(jq .evidence.referenceCount "$M")" \
  "$(awk -F'\t' 'FILENAME == ARGV[1] { have[$3] = $1; next } have[$3] == $1' "$W/restored-objects.tsv" "$W/restored-references.tsv" | wc -l)"
staged_sha="$(sha256sum fixtures/payroll/west/cmdb-snapshot.json | cut -d' ' -f1)"
equal "the upload staged at the cutoff is the original fixture" "$staged_sha" "$(awk -F'\t' -v s="$staged_sha" '$2 == "staged" && $1 == s { print $1; exit }' "$W/restored-references.tsv")"

echo "== 8. evidence written after the cutoff"
late_path="$(awk -F'\t' -v s="$LATE_SHA" '$1 == s { print $3 }' "$W/restored-objects.tsv")"
if [ -n "$late_path" ]; then pass "the file of $LATE, written after the cutoff, is in the archive"; else fail "the file of $LATE is not in the archive, so this run proves nothing about late files"; fi
equal "references to it in the restored database" 0 "$(grep -c "$LATE_SHA" "$W/restored-references.tsv" || true)"

echo "== 9. start the API with nowhere to go"
# One notice that is due for delivery, planted in the restored copy only: starting must not send it.
bk_sql "$RDB" cove >/dev/null <<'E2'
INSERT INTO "Notices" ("Id", "SiteId", "Kind", "Recipient", "SubjectKind", "SubjectKey", "Summary", "Status", "DedupeKey", "Attempts", "CreatedAt")
SELECT gen_random_uuid(), "Id", 'dueDate', 'demo:owner.west', 'milestone', 'restore-probe', 'Synthetic probe (restore test).', 'pending', 'restore-probe', 0, now() FROM "Sites" WHERE "Code" = 'west';
E2
t_probe=$(bk_ms)
restore_stack start api >/dev/null 2>&1
RAPI="$(restore_stack ps -q api)"
RESTORED_URL="http://$(docker inspect -f '{{range .NetworkSettings.Networks}}{{.IPAddress}}{{end}}' "$RAPI"):8080"
for i in $(seq 1 240); do
  curl -fsS -m 2 "$RESTORED_URL/health/ready" >/dev/null 2>&1 && break
  [ "$i" = 240 ] && { restore_stack logs --tail 20 api >&2; bk_die "the restored API did not become ready."; }
  sleep 0.25
done
t_ready=$(bk_ms)
equal "network is internal" true "$(docker network inspect "${COPY}_isolated" -f '{{.Internal}}')"
equal "containers in the restored project" "api db" "$(restore_stack ps --services --status running | sort | xargs)"
for c in "$RAPI" "$RDB"; do
  equal "default routes in $(docker inspect -f '{{index .Config.Labels "com.docker.compose.service"}}' "$c")" 0 "$(docker exec "$c" awk 'NR > 1 && $2 == "00000000" && $8 == "00000000"' /proc/net/route | wc -l)"
done
# 192.0.2.1 is reserved for documentation. "Network is unreachable" comes from the container's own kernel: no packet was sent.
probe="$(docker exec "$RAPI" timeout 5 bash -c 'exec 3<>/dev/tcp/192.0.2.1/443' 2>&1 || true)"
if [[ "$probe" == *"Network is unreachable"* ]]; then pass "an outbound connection fails at once: Network is unreachable"; else fail "an outbound connection was not refused by routing: $probe"; fi

# The cookie of a session made on the source. Only the source's key ring can read it.
session="$(awk '$6 ~ /^cove\.session/ { printf "%s=%s; ", $6, $7 }' "$COVE_TMP/source-ana.west")"
[ -n "$session" ] || fail "the source's session cookie was not found, so this run proves nothing about the key ring"
equal "a session from before the backup goes on: the key ring came along" 200 "$(curl -s -o /dev/null -w '%{http_code}' -H "Cookie: $session" "$RESTORED_URL/api/v1/me")"

echo "== 10. the same questions, asked of the restored system"
COVE_URL="$RESTORED_URL"
capture restored "$W/restored"
for f in "$W"/source/*.json "$W"/source/*.jsonl; do
  n="$(basename "$f")"
  case "$n" in *.report.json|path-*) continue ;; esac
  same "API ${n%.json}" "$f" "$W/restored/$n"
done
same "Payroll service path: service view ($(jq '.segments | length' "$W/source/path-service.json") segments)" "$W/source/path-service.json" "$W/restored/path-service.json"
same "Payroll service path: dependencies" "$W/source/path-dependencies.json" "$W/restored/path-dependencies.json"
same "Payroll service path: $(jq .total "$W/source/path-observations.json") observations" "$W/source/path-observations.json" "$W/restored/path-observations.json"
same "evidence drawer: detail and revisions of every observation" "$W/source/path-drawer.jsonl" "$W/restored/path-drawer.jsonl"
same "evidence drawer: $(wc -l < "$W/source/path-evidence.jsonl") source records with extract and content digest" "$W/source/path-evidence.jsonl" "$W/restored/path-evidence.jsonl"
equal "SHA-256 over those source records" "$(sha256sum < "$W/source/path-evidence.jsonl" | cut -d' ' -f1)" "$(sha256sum < "$W/restored/path-evidence.jsonl" | cut -d' ' -f1)"
as restored ana.west
download west "$before" "$W/restored/before.xlsx" || true
same "report $before (xlsx, generated before the cutoff) is served byte for byte" "$W/source/before.xlsx" "$W/restored/before.xlsx"
equal "report $LATE, requested after the cutoff" 404 "$(curl -s -o /dev/null -w '%{http_code}' -b "$JAR" -H 'X-Cove-Site: west' "$COVE_URL/api/v1/reports/$LATE")"

echo "== 11. nothing was replayed while the API ran"
bk_state "$RDB" cove > "$W/running.state"
waiting() { awk -F'|' '$1 == "open" && $3 == "jobsWaiting" { n += $4 } END { print n + 0 }' "$1"; }
equal "jobs waiting in the queue, still waiting" "$(waiting "$W/restored.state")" "$(waiting "$W/running.state")"
[ "$(waiting "$W/restored.state")" -ge 4 ] || fail "fewer than four jobs were waiting at the cutoff, so this run proves little about replay"
equal "the planted notice (status, attempts)" "pending 0" "$(bk_sql "$RDB" cove <<<"SELECT \"Status\" || ' ' || \"Attempts\" FROM \"Notices\" WHERE \"DedupeKey\" = 'restore-probe';")"

echo "== 12. the same dated reports, generated on both sides"
for q in "${QUEUED[@]}"; do
  read -r site id kind <<<"$q"
  [ "$site" = west ] && as restored ana.west || as restored eli.east
  restore_stack run --rm -T run-report --site "$site" --report "$id" > "$W/run.log" 2>&1 || { fail "generate $id"; tail -5 "$W/run.log"; continue; }
  download "$site" "$id" "$W/restored/$site-$kind.report.json" || true
  # The time of generation is the one field that must differ. Everything else, the request time and report number included, must not.
  for side in source restored; do jq -S 'del(.metadata.generatedAt)' "$W/$side/$site-$kind.report.json" > "$W/$side.cmp" || true; done
  same "$site $kind $id as of $AS_OF: sha256 $(sha256sum < "$W/restored.cmp" | cut -c1-16)... on both sides" "$W/source.cmp" "$W/restored.cmp"
  if [ "$(jq -r .metadata.generatedAt "$W/source/$site-$kind.report.json")" = "$(jq -r .metadata.generatedAt "$W/restored/$site-$kind.report.json")" ]; then fail "$id was copied, not generated again"; fi
done

echo
echo "Measured on this machine with synthetic data; not a forecast for another system. No objectives are set: the owner selects them."
restore_ms=$(( t_evidence - t0 + t_ready - t_probe ))
echo "  restore duration          $(bk_seconds $restore_ms) s   (verify $(bk_seconds $((t_verified - t0))), start PostgreSQL $(bk_seconds $((t_sql - t_verified))), restore database $(bk_seconds $((t_db - t_sql))), restore evidence $(bk_seconds $((t_evidence - t_db))), start API until ready $(bk_seconds $((t_ready - t_probe))); comparisons excluded)"
echo "  data-loss window          $(bk_seconds "$LOSS_MS") s   (cutoff $CUTOFF, last write before the loss $LAST_WRITE, $LOST_EVENTS audit events after the cutoff are gone)"
echo "  writers paused for backup $(bk_seconds "$(jq .writersPausedMilliseconds "$M")") s"
echo "  backup size               $(du -sb "$BACKUP" | cut -f1) bytes, database $(jq '.files[] | select(.role == "database") | .bytes' "$M"), evidence $(jq .evidence.objectBytes "$M") in $(jq .evidence.objectCount "$M") objects"
echo
[ "$FAILURES" -eq 0 ] || { echo "restore-test: $FAILURES check(s) failed" >&2; exit 1; }
echo "restore-test: ok"
