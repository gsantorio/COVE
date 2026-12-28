#!/usr/bin/env bash
# Coordinated backup of the Compose stack's database and evidence store with one cutoff and a signed manifest.
# Procedure, guarantees and limits: docs/operations/backup-restore.md
#
# Order, and why:
#   1. Pause the API and the worker. They are the only writers, so nothing is committed and no staged file is purged.
#   2. Open a database snapshot (this is the cutoff) and copy staged uploads and the key ring.
#   3. Resume the writers.
#   4. Record row counts and file references and dump the database, both from that snapshot: what was written since is
#      not in them, so the pause does not grow with the size of the database.
#   5. Copy report files. They are written once under a new random name and never changed, and no code deletes one the database
#      refers to, so a copy made after the cutoff still holds every file the backed-up database refers to.
# With Cove:EvidenceStore:Kind=Database there are no files beside the database. The snapshot of step 2 then holds everything, so nothing is paused, and
# steps 2 and 5 have nothing to copy: a reference and its file are in the same snapshot. The archives are there, empty.
# A file written after the cutoff can be copied in step 5. It is harmless: files are only ever reached through a database row,
# and the backed-up database has no row that names it.
set -euo pipefail
cd "$(dirname "$0")/.."
BK_NAME=backup
# shellcheck source=tools/lib/backup.sh
source tools/lib/backup.sh
umask 077

usage() { echo "usage: tools/backup.sh --out DIR --key P384-PRIVATE-KEY.pem [--database NAME] [--after-database-hook COMMAND]" >&2; exit 64; }
OUT="" KEY="" DB=cove HOOK=""
while [ $# -gt 0 ]; do
  [ $# -ge 2 ] || usage
  case "$1" in
    --out) OUT="$2" ;;
    --key) KEY="$2" ;;
    --database) DB="$2" ;;
    # Runs between the database dump and the copy of the report files. The restore test uses it to write after the cutoff.
    --after-database-hook) HOOK="$2" ;;
    *) usage ;;
  esac
  shift 2
done
[ -n "$OUT" ] && [ -n "$KEY" ] || usage
[[ "$DB" =~ ^[A-Za-z0-9_]+$ ]] || bk_die "the database name may hold letters, digits and underscores only."
for t in docker jq openssl tar sha256sum; do command -v "$t" >/dev/null || bk_die "$t is required."; done
[ ! -e "$OUT" ] || bk_die "$OUT already exists; a backup never overwrites another."
[ -r "$KEY" ] || bk_die "the signing key cannot be read."

WORK="$OUT.partial"
[ ! -e "$WORK" ] || bk_die "$WORK is left over from an interrupted backup; remove it first."
mkdir -p "$(dirname "$OUT")"; mkdir "$WORK"
PAUSED=() DBC="" HELPER="" SNAPSHOT_PID="" snapshot_in=""
resume() {
  local c failed=0
  for c in "${PAUSED[@]}"; do
    if [ "$(docker inspect -f '{{.State.Paused}}' "$c")" = true ]; then docker unpause "$c" >/dev/null || failed=1; fi
  done
  PAUSED=()
  return $failed
}
close_snapshot() {
  [ -n "$SNAPSHOT_PID" ] || return 0
  exec {snapshot_in}>&-
  wait "$SNAPSHOT_PID" 2>/dev/null || true
  SNAPSHOT_PID=""
}
cleanup() {
  local rc=$?
  resume || echo "backup: COULD NOT RESUME the API or worker; run 'docker unpause' on them now." >&2
  close_snapshot
  rm -f "$WORK.pub" "$WORK.pipe"
  [ -z "$HELPER" ] || docker image rm "$HELPER" >/dev/null 2>&1 || true
  [ $rc -eq 0 ] || { rm -rf "$WORK"; echo "backup: FAILED; no backup was kept." >&2; }
}
trap cleanup EXIT
trap 'exit 130' INT TERM

# The key is checked before anything is paused.
openssl pkey -in "$KEY" -pubout -out "$WORK.pub" 2>/dev/null || bk_die "the signing key is not a usable private key."
openssl pkey -pubin -in "$WORK.pub" -noout -text | grep -q secp384r1 || bk_die "the signing key must be an ECDSA P-384 key."

DBC="$(tools/compose.sh ps -q --status running db)"
[ -n "$DBC" ] || bk_die "the database container is not running."
APP="$(tools/compose.sh ps -aq api | head -1)"
[ -n "$APP" ] || bk_die "the API container does not exist; its evidence volume cannot be found."
IMAGE="$(docker inspect -f '{{.Image}}' "$APP")"
HELPER="cove/app:backup"
bk_pin_image "$APP" "$HELPER" || bk_die "the application image is gone; build it again before backing up."
STORE=directory
[ "$(bk_setting "$APP" Cove__EvidenceStore__Kind)" != Database ] || STORE=database
if [ "$(bk_setting "$APP" Cove__EvidenceStore__Kind)" = S3 ]; then
  bk_die "the evidence store is an S3 bucket; this script copies a directory store only (see docs/operations/backup-restore.md)."
fi
# Empty in a source checkout, where the demo is not an installation with a mode.
MODE="$(sed -n 's/^COVE_MODE=//p' .env 2>/dev/null | head -1 || true)"
# A folder that was left when the files moved into the database is not part of the installation any more.
VOLUME=""
[ "$STORE" = database ] || VOLUME="$(docker inspect -f '{{range .Mounts}}{{if eq .Destination "/var/lib/cove/evidence"}}{{.Name}}{{end}}{{end}}' "$APP")"
[ -n "$VOLUME" ] || [ "$STORE" = database ] || bk_die "the evidence volume was not found."
# The key ring: without it nobody can read what COVE encrypted in the database (two-step secrets, the client secrets of
# sign-in providers, a COVE AI key). Kept in the database instead, it is in the dump and there is no volume to copy.
KEYS=""
[ "$(bk_setting "$APP" Cove__Identity__SessionKeyRing)" = Database ] || KEYS="$(docker inspect -f '{{range .Mounts}}{{if eq .Destination "/var/lib/cove/keys"}}{{.Name}}{{end}}{{end}}' "$APP")"
in_volume() { # volume folder ro|rw script [args]  -> runs in a container with that volume and no network
  # Mounted where the image has its own folder: at any other place Docker gives a still empty volume to root, and COVE could
  # not write to its store any more.
  local volume="$1" at="$2" mode="$3"; shift 3
  docker run --rm -i --network none --read-only --cap-drop ALL --security-opt no-new-privileges -v "$volume:$at:$mode" -w "$at" --entrypoint sh "$HELPER" -c "$@"
}
evidence() { in_volume "$VOLUME" /var/lib/cove/evidence "$@"; } # ro|rw script [args]
copy_tree() { # directory archive
  if [ "$STORE" = database ]; then tar -cf "$2" --files-from /dev/null; return; fi
  # Exit 1 from tar means a file changed or went away while it was read. Only files the database does not refer to can do that;
  # the reference check below decides whether the copy is complete.
  # shellcheck disable=SC2016 # expanded in the container
  evidence ro 'if [ -d "$0" ]; then tar -cf - "$0"; else tar -cf - --files-from /dev/null; fi || [ $? -eq 1 ]' "$1" > "$2"
}
unknown=""
[ "$STORE" = database ] || unknown="$(evidence ro 'ls -A' | grep -vxE "transient|reports|lost\+found|$(sed 's/\./\\./g' <<<"$BK_MARKER")" || true)"
[ -z "$unknown" ] || bk_die "the evidence store holds entries this script does not know how to back up: $(tr '\n' ' ' <<<"$unknown")"

started=$(bk_ms)
running=()
[ "$STORE" = database ] || mapfile -t running < <(tools/compose.sh ps -q --status running api worker)
[ "$STORE" = database ] && echo "== the files are in the database: nothing has to be paused" || echo "== pausing ${#running[@]} writer(s)"
paused_at=$(bk_ms)
for c in "${running[@]}"; do PAUSED+=("$c"); docker pause "$c" >/dev/null; done
# This session stays open until the dump is done: the snapshot lives as long as its transaction.
mkfifo -m 600 "$WORK.pipe"
bk_sql "$DBC" "$DB" < "$WORK.pipe" > "$WORK/snapshot" & SNAPSHOT_PID=$!
exec {snapshot_in}> "$WORK.pipe"
cat >&"$snapshot_in" <<'E2'
SET idle_in_transaction_session_timeout = 0;
BEGIN ISOLATION LEVEL REPEATABLE READ READ ONLY;
SELECT to_char(now() AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS.US"Z"') || ' ' || pg_export_snapshot();
E2
for _ in $(seq 1 100); do [ -s "$WORK/snapshot" ] && break; kill -0 "$SNAPSHOT_PID" 2>/dev/null || break; sleep 0.1; done
read -r CUTOFF SNAPSHOT < "$WORK/snapshot" || bk_die "the database did not open a snapshot."
[[ "$CUTOFF" =~ ^20[0-9-]+T[0-9:.]+Z$ ]] && [[ "$SNAPSHOT" =~ ^[0-9A-Fa-f-]+$ ]] || bk_die "the database did not return a cutoff time and a snapshot."
copy_tree transient "$WORK/evidence-staged.tar"
if [ -n "$KEYS" ]; then in_volume "$KEYS" /var/lib/cove/keys ro 'find . -maxdepth 1 -type f -name "*.xml" -print0 | tar -cf - --null --files-from -' > "$WORK/key-ring.tar"; fi
resume
paused_ms=$(( $(bk_ms) - paused_at ))
[ "$STORE" = database ] && paused_ms=0 || echo "== writers resumed after $(bk_seconds "$paused_ms") s"

echo "== backing up the database at cutoff $CUTOFF"
bk_state "$DBC" "$DB" "$SNAPSHOT" > "$WORK/state"
docker exec "$DBC" pg_dump -U postgres -d "$DB" --format=custom --snapshot="$SNAPSHOT" --lock-wait-timeout=60000 > "$WORK/database.dump"
# Reads the whole file back once, so a dump that was cut short is not kept.
docker exec -i "$DBC" pg_restore -f /dev/null < "$WORK/database.dump"
close_snapshot
rm -f "$WORK/snapshot"
if [ -n "$HOOK" ]; then bash -c "$HOOK"; fi
[ "$STORE" = database ] || echo "== copying report files"
copy_tree reports "$WORK/evidence-reports.tar"

bk_list_objects "$WORK/evidence-staged.tar" "$WORK/evidence-reports.tar" > "$WORK/evidence-objects.tsv"
bad="$(cut -f3 "$WORK/evidence-objects.tsv" | grep -vE '^(transient|reports)/[0-9a-f]{32}/[0-9a-f]{32}$' || true)"
[ -z "$bad" ] || bk_die "the evidence store holds a file with an unexpected name."
bk_references < "$WORK/state" > "$WORK/evidence-references.tsv"
# Every reference the backed-up database holds must resolve to a file in this backup with the digest recorded for it.
if [ "$STORE" = database ]; then bk_stored < "$WORK/state" > "$WORK/have"; else cp "$WORK/evidence-objects.tsv" "$WORK/have"; fi
unresolved_count=$(bk_unresolved "$WORK/have" "$WORK/evidence-references.tsv"); rm -f "$WORK/have"
[ "$unresolved_count" -eq 0 ] || echo "backup: WARNING: $unresolved_count file(s) the database refers to are missing or damaged in the store itself; the manifest records the number." >&2

lines() { wc -l < "$1"; }
unreferenced=$(comm -23 <(cut -f3 "$WORK/evidence-objects.tsv" | LC_ALL=C sort) <(cut -f3 "$WORK/evidence-references.tsv" | LC_ALL=C sort) | wc -l)
COMPLETED="$(date -u +%Y-%m-%dT%H:%M:%S.%3NZ)"
{
  bk_file_entry "$WORK/database.dump" database
  bk_file_entry "$WORK/evidence-staged.tar" evidenceStaged
  bk_file_entry "$WORK/evidence-reports.tar" evidenceReports
  bk_file_entry "$WORK/evidence-objects.tsv" objectList
  bk_file_entry "$WORK/evidence-references.tsv" referenceList
  [ -z "$KEYS" ] || bk_file_entry "$WORK/key-ring.tar" keyRing
} | jq -s . > "$WORK/files.json"
bk_state_json < "$WORK/state" > "$WORK/state.json"
server="$(bk_sql "$DBC" "$DB" <<<"SHOW server_version;")"
jq -n --arg id "$(cat /proc/sys/kernel/random/uuid)" --arg cutoff "$CUTOFF" --arg completed "$COMPLETED" --arg db "$DB" --arg server "$server" --arg image "$IMAGE" --arg mode "$MODE" --arg store "$STORE" \
  --arg key "$(bk_public_fingerprint "$WORK.pub")" --argjson paused "$paused_ms" --argjson objects "$(lines "$WORK/evidence-objects.tsv")" \
  --argjson bytes "$(awk -F'\t' '{ s += $2 } END { print s + 0 }' "$WORK/evidence-objects.tsv")" --argjson refs "$(lines "$WORK/evidence-references.tsv")" \
  --argjson unresolved "$unresolved_count" --argjson unreferenced "$unreferenced" --slurpfile files "$WORK/files.json" --slurpfile state "$WORK/state.json" '
  ($files[0]) as $f | ($state[0]) as $s
  | { schema: "cove.backup/3", backupId: $id, cutoff: $cutoff, completedAt: $completed, writersPausedMilliseconds: $paused,
      tool: { name: "tools/backup.sh", version: "3" },
      application: { imageId: $image, migration: $s.migration, mode: (if $mode == "" then null else $mode end) },
      database: { engine: "PostgreSQL", name: $db, serverVersion: $server, format: "pg_dump custom", sha256: ($f[] | select(.role == "database") | .sha256), encrypted: false },
      evidence: { store: $store, objectCount: $objects, objectBytes: $bytes, objectListSha256: ($f[] | select(.role == "objectList") | .sha256), referenceCount: $refs, unresolvedReferenceCount: $unresolved, unreferencedObjectCount: $unreferenced },
      totals: $s.totals, sites: $s.sites, open: $s.open, snapshots: $s.snapshots, security: $s.security, files: $f,
      signing: { algorithm: "ecdsa-p384-sha384", keyId: $key } }' > "$WORK/$BK_MANIFEST"
rm -f "$WORK/files.json" "$WORK/state.json" "$WORK/state"
openssl dgst -sha384 -sign "$KEY" -out "$WORK/$BK_SIGNATURE" "$WORK/$BK_MANIFEST"
bk_verify "$WORK" "$WORK.pub"
mv "$WORK" "$OUT"

if [ "$STORE" = database ]; then
  # For the backup-age metric of every machine. Written after the dump, so a restored database names the backup before this one.
  bk_sql "$DBC" "$DB" <<<"UPDATE \"InstanceState\" SET \"LastBackupAt\" = '$COMPLETED';" || echo "backup: WARNING: the backup is complete, but its time could not be written into the database." >&2
else
# The marker holds two times and nothing else. The stores use only 'transient' and 'reports', so it cannot collide with a file of theirs.
# shellcheck disable=SC2016 # expanded in the container
jq -nc --arg c "$CUTOFF" --arg d "$COMPLETED" '{ cutoff: $c, completedAt: $d }' | evidence rw 'umask 022; cat > "$0.tmp" && mv -f "$0.tmp" "$0"' "$BK_MARKER" \
  || echo "backup: WARNING: the backup is complete, but the last-backup marker could not be written." >&2
fi
echo "backup: ok: $OUT (cutoff $CUTOFF, $([ "$STORE" = database ] && echo "$(lines "$OUT/evidence-references.tsv") files in the database" || echo "$(jq .evidence.objectCount "$OUT/$BK_MANIFEST") evidence objects of which $unreferenced unreferenced"), $(du -sh "$OUT" | cut -f1), $(bk_seconds $(( $(bk_ms) - started ))) s in total)"
