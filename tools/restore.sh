#!/usr/bin/env bash
# Puts a backup of 'cove backup' into this installation, in place of everything the installation holds now.
# Procedure and limits: docs/operations/backup-restore.md
#
# Order, and why:
#   1. Check the signature and every file of the backup with the operator's own public key.
#   2. Load the database next to the present one and unpack the files next to the present ones. COVE keeps running.
#   3. Compare what was loaded with the signed manifest: rows, sites, digests, row-level security and rights.
#   4. Only then stop COVE, switch both, and start it again. A failure before this step changes nothing.
set -euo pipefail
cd "$(dirname "$0")/.."
BK_NAME=restore
# shellcheck source=tools/lib/backup.sh
source tools/lib/backup.sh
umask 077

usage() { echo "usage: ./cove restore --in BACKUP-DIR --public-key KEY.pub [--without-worker] [--yes]" >&2; exit 64; }
IN="" KEY="" WORKER=1 YES=0
while [ $# -gt 0 ]; do
  case "$1" in
    --in) IN="${2:-}"; [ -n "$IN" ] || usage; shift 2 ;;
    --public-key) KEY="${2:-}"; [ -n "$KEY" ] || usage; shift 2 ;;
    --without-worker) WORKER=0; shift ;;
    --yes) YES=1; shift ;;
    *) usage ;;
  esac
done
[ -n "$IN" ] && [ -n "$KEY" ] || usage
for t in docker jq openssl tar sha256sum; do command -v "$t" >/dev/null || bk_die "$t is required."; done
[ -d "$IN" ] || bk_die "$IN is not a folder."
[ -r "$KEY" ] || bk_die "the public key cannot be read."
mode="$(sed -n 's/^COVE_MODE=//p' .env 2>/dev/null | head -1 || true)"
[ -n "$mode" ] || bk_die "this folder holds no installation made by install.sh."

W="$(mktemp -d)"; DBC="" VOLUME="" KEYS="" APP_IMAGE="" SWITCHED=0
in_volume() { # volume folder script. Mounted where the image has its own folder; elsewhere Docker gives an empty volume to root.
  docker run --rm -i --network none --read-only --cap-drop ALL --security-opt no-new-privileges -v "$1:$2" -w "$2" --entrypoint sh "$APP_IMAGE" -c "$3"
}
on_files() { in_volume "$VOLUME" /var/lib/cove/evidence "$1"; }
on_keys() { in_volume "$KEYS" /var/lib/cove/keys "$1"; }
cleanup() {
  local rc=$?
  if [ $rc -ne 0 ]; then
    if [ "$SWITCHED" = 0 ]; then
      [ -z "$DBC" ] || echo 'DROP DATABASE IF EXISTS cove_restoring;' | bk_sql "$DBC" postgres >/dev/null 2>&1 || true
      [ -z "$VOLUME" ] || on_files 'rm -rf .restoring' >/dev/null 2>&1 || true
      [ -z "$KEYS" ] || on_keys 'rm -rf .restoring' >/dev/null 2>&1 || true
      echo "restore: FAILED; the installation still holds what it held before." >&2
    else
      [ -z "$DBC" ] || echo 'ALTER DATABASE cove ALLOW_CONNECTIONS true;' | bk_sql "$DBC" postgres >/dev/null 2>&1 || true
      echo "restore: FAILED after the switch. COVE may be stopped. Run the same command again." >&2
    fi
  fi
  rm -rf "$W"
}
trap cleanup EXIT
trap 'exit 130' INT TERM

echo "== checking the backup"
bk_verify "$IN" "$KEY" || bk_die "the backup was refused. Nothing was changed."
M="$W/manifest.json"; cp "$IN/$BK_MANIFEST" "$M"
from="$(jq -r '.application.mode // "none"' "$M")"
case "$from/$mode" in
  sample/sample|install/install|empty/install|production/install) ;;   # empty and production: made by COVE 0.2.0
  *) bk_die "this backup is from a '$from' installation and this one is '$mode'. Made-up data and real records must never mix." ;;
esac

DBC="$(tools/compose.sh ps -q --status running db)"
[ -n "$DBC" ] || bk_die "the database container is not running. Start COVE first: ./cove start"
APP="$(tools/compose.sh ps -aq api | head -1)"
[ -n "$APP" ] || bk_die "the API container does not exist. Start COVE first: ./cove start"
# Where the files and the key ring are in the backup, and where this installation keeps its own. What is in the database comes with the database. What the
# backup has as files goes into the folders, and from there into the database when this installation keeps it there.
IN_STORE="$(jq -r '.evidence.store // "directory"' "$M")"
IN_KEYS="$(jq -r 'if any(.files[]; .role == "keyRing") then "directory" elif .schema == "cove.backup/2" then "none" else "database" end' "$M")"
OUR_STORE=directory; [ "$(bk_setting "$APP" Cove__EvidenceStore__Kind)" != Database ] || OUR_STORE=database
OUR_KEYS=directory; [ "$(bk_setting "$APP" Cove__Identity__SessionKeyRing)" != Database ] || OUR_KEYS=database
if [ "$IN_STORE/$OUR_STORE" = database/directory ] || [ "$IN_KEYS/$OUR_KEYS" = database/directory ]; then
  bk_die "this backup keeps files or keys in the database, as an installation with several machines does, and this installation keeps them in folders. Make it the first of several machines, then restore: run './install.sh --reconfigure' from the package. Nothing was changed."
fi
MOVE=0
[ "$IN_STORE/$OUR_STORE" != directory/database ] && [ "$IN_KEYS/$OUR_KEYS" != directory/database ] || MOVE=1
[ "$IN_STORE" = database ] || VOLUME="$(docker inspect -f '{{range .Mounts}}{{if eq .Destination "/var/lib/cove/evidence"}}{{.Name}}{{end}}{{end}}' "$APP")"
[ -n "$VOLUME" ] || [ "$IN_STORE" = database ] || bk_die "the evidence volume was not found."
APP_IMAGE="$(docker inspect -f '{{.Config.Image}}' "$APP")"
if [ "$IN_KEYS" = directory ]; then
  KEYS="$(docker inspect -f '{{range .Mounts}}{{if eq .Destination "/var/lib/cove/keys"}}{{.Name}}{{end}}{{end}}' "$APP")"
  [ -n "$KEYS" ] || bk_die "the volume for the key ring was not found."
fi
have="$(bk_sql "$DBC" cove <<<'SELECT max("MigrationId") FROM "__EFMigrationsHistory";')"
want="$(jq -r .application.migration "$M")"
[[ ! "$want" > "$have" ]] || bk_die "this backup was made by a newer version of COVE ($want; this one has $have). Install that version first."

if [ "$YES" = 0 ]; then
  echo
  echo "The backup is from $(jq -r .cutoff "$M")."
  echo "Everything this installation holds now is deleted and replaced by it. Take a backup first if you may need it."
  printf 'Type restore to go on: '
  IFS= read -r reply || reply=""
  [ "$reply" = restore ] || { echo "Nothing was changed."; exit 0; }
fi

echo "== loading the database next to the present one"
bk_sql "$DBC" postgres <<'E2'
SET client_min_messages = warning;
DROP DATABASE IF EXISTS cove_restoring;
CREATE DATABASE cove_restoring OWNER cove_migrator ENCODING 'UTF8' TEMPLATE template0;
REVOKE ALL ON DATABASE cove_restoring FROM PUBLIC;
GRANT CONNECT ON DATABASE cove_restoring TO cove_app, cove_reporting;
E2
bk_load_database "$DBC" cove_restoring < "$IN/database.dump"
if [ -n "$VOLUME" ]; then
  echo "== unpacking the files"
  on_files 'rm -rf .restoring; mkdir .restoring'
  for a in evidence-staged.tar evidence-reports.tar; do on_files 'tar -xf - --no-same-owner -C .restoring' < "$IN/$a"; done
fi
[ -z "$KEYS" ] || on_keys 'rm -rf .restoring; mkdir .restoring && tar -xf - --no-same-owner -C .restoring' < "$IN/key-ring.tar"

echo "== comparing with the signed manifest"
bk_state "$DBC" cove_restoring > "$W/state"
bk_state_json < "$W/state" > "$W/state.json"
bk_compare_state "$W/state.json" "$M" || bk_die "the loaded database is not the one the manifest describes."
if [ -n "$VOLUME" ]; then
on_files 'tar -cf - -C .restoring .' > "$W/files.tar"
bk_list_objects "$W/files.tar" | sed 's#\t\./#\t#' | LC_ALL=C sort -t "$(printf '\t')" -k3,3 > "$W/files.tsv"; rm -f "$W/files.tar"
cmp -s "$W/files.tsv" "$IN/evidence-objects.tsv" || bk_die "the unpacked files are not the ones the manifest lists."
echo "  same: $(jq .evidence.objectCount "$M") files"
else
  bk_stored < "$W/state" > "$W/have"; bk_references < "$W/state" > "$W/references"
  cmp -s "$W/references" "$IN/evidence-references.tsv" && [ "$(bk_unresolved "$W/have" "$W/references")" = "$(jq .evidence.unresolvedReferenceCount "$M")" ] || bk_die "the files in the loaded database are not the ones the backup lists."
  echo "  same: $(wc -l < "$W/references") files in the database"
fi

echo "== switching"
tools/compose.sh stop api worker >/dev/null 2>&1 || bk_die "COVE could not be stopped."
SWITCHED=1
bk_sql "$DBC" postgres <<'E2'
SET client_min_messages = warning;
-- Another machine of this installation would connect again at once, and the names could not change.
ALTER DATABASE cove ALLOW_CONNECTIONS false;
SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname IN ('cove', 'cove_restoring') AND pid <> pg_backend_pid() \g /dev/null
DROP DATABASE IF EXISTS cove_replaced;
BEGIN;
ALTER DATABASE cove RENAME TO cove_replaced;
ALTER DATABASE cove_restoring RENAME TO cove;
COMMIT;
E2
[ -z "$VOLUME" ] || on_files 'rm -rf transient reports; for d in transient reports; do [ ! -d .restoring/$d ] || mv .restoring/$d .; done; rm -rf .restoring'
[ -z "$KEYS" ] || on_keys 'rm -f ./*.xml; for f in .restoring/*.xml; do [ ! -f "$f" ] || mv "$f" .; done; rm -rf .restoring'
bk_sql "$DBC" postgres <<<'DROP DATABASE IF EXISTS cove_replaced;'
if [ "$MOVE" = 1 ]; then
  echo "== moving the files and keys of the backup into the database"
  tools/compose.sh run --rm -T migrate >"$W/migrate.log" 2>&1 || { tail -5 "$W/migrate.log" >&2; bk_die "the database update failed."; }
  accept=(); [ "$(jq .evidence.unresolvedReferenceCount "$M")" = 0 ] || accept=(--accept-missing)   # missing in the backup already
  # Only what the backup had as files. A folder left from earlier is not read.
  tools/compose.sh run --rm -T --no-deps -e "Cove__EvidenceStore__DirectoryPath=${VOLUME:+/var/lib/cove/evidence}" -e "Cove__Identity__SessionKeyRingPath=${KEYS:+/var/lib/cove/keys}" \
    api files-to-database "${accept[@]}" || bk_die "the files could not be moved into the database."
fi
echo "== starting COVE"
# The database update runs first, for a backup of an older version. With a standby on another machine it does not start by itself.
if [ -n "$(sed -n 's/^COVE_DB_PEER=//p' .env)" ]; then tools/compose.sh run --rm -T migrate >"$W/migrate.log" 2>&1 || { tail -5 "$W/migrate.log" >&2; bk_die "the database update failed."; }; fi
if [ "$WORKER" = 1 ]; then tools/compose.sh up -d --remove-orphans >/dev/null 2>&1; else tools/compose.sh up -d api >/dev/null 2>&1; fi || bk_die "COVE did not start. See './cove status' and './cove logs migrate'."
for i in $(seq 1 120); do
  ./cove answers && break
  [ "$i" -lt 120 ] || bk_die "COVE does not answer after the restore. See './cove logs api'."
  sleep 1
done
[ "$IN_KEYS" != none ] || [ "$mode" = sample ] || echo "This backup is from COVE 0.2.0 and holds no key ring. On another machine than before, a COVE AI key that was pasted in the console has to be pasted again."
[ "$from" = "$mode" ] || echo "COVE has no root administrator yet. For the code to create one: ./cove setup-code"
echo "restore: ok: this installation now holds the backup of $(jq -r .cutoff "$M")"
[ "$WORKER" = 1 ] || echo "The worker is stopped: imports, reports, pulls and alerts wait. Start it with: ./cove start"
