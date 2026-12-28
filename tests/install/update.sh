#!/usr/bin/env bash
# Updates an installation of an earlier COVE in place, on a machine without a network, and checks that nothing is lost.
#
#   tests/install/update.sh <old-package.tar> <new-package.tar> [--mode install|empty|sample] [--several] [--local] [--docker 29|...] [--keep]
#
# Without --mode: 'empty' from 0.2.0, 'install' from any later version, which has no built-in account any more.
# --several (with 'install') makes the installation the first of several machines in the same run as the update.
# It installs the old package, puts data in through its API, takes a backup with it, runs the new package's
# install.sh, and compares: every table's rows, passwords, settings, uploaded files. An 'empty' installation then has to
# offer the first launch, with its site and records kept, and has to go on taking deliveries from a diver that was
# enrolled in 0.2.0 before anyone has set it up. At the end the backup of the old version is restored into the new one.
# 'empty' answers other computers in 0.2.0 (http), so the update has to move it to HTTPS; --local tests one that does not.
# An installation of 0.2.0 with an identity provider: tests/install/production.sh --update-from.
set -euo pipefail
usage="usage: tests/install/update.sh <old-package.tar> <new-package.tar> [--mode install|empty|sample] [--several] [--local] [--docker VERSION] [--keep]"
[ -f "${1:-}" ] && [ -f "${2:-}" ] || { echo "$usage" >&2; exit 64; }
old="$(readlink -f "$1")"; new="$(readlink -f "$2")"; shift 2; mode=""; several=0; open=1; docker_version=29; keep=0
while [ $# -gt 0 ]; do
  case "$1" in --mode) mode="$2"; shift 2 ;; --several) several=1; shift ;; --local) open=0; shift ;; --docker) docker_version="$2"; shift 2 ;; --keep) keep=1; shift ;; *) echo "$usage" >&2; exit 64 ;; esac
done
if [ -z "$mode" ]; then case "$(tar -tf "$old" | head -1)" in cove-0.2.0/*) mode=empty ;; *) mode=install ;; esac; fi
[ "$mode" != sample ] || open=0
[ "$several" = 0 ] || [ "$mode$open" = install1 ] || { echo "$usage" >&2; exit 64; }
# shellcheck source=tests/install/lib.sh
source "$(dirname "$0")/lib.sh"
name="${COVE_TEST_PREFIX:-cove-install-test}-update-$mode"; DIR=/opt/cove
where() { docker exec -i "$name" "$@"; }
cleanup() {
  [ "$keep" = 1 ] && { echo "kept: docker exec -it $name bash   (remove with: docker rm -fv $name)"; return; }
  docker rm -fv "$name" >/dev/null 2>&1 || true
  [ "$several" = 0 ] || docker network rm "$name" >/dev/null 2>&1 || true
}
trap cleanup EXIT

echo "== a machine with Docker $docker_version and no network"
net=(); if [ "$several" = 1 ]; then docker network rm "$name" >/dev/null 2>&1 || true; docker network create --internal "$name" >/dev/null; net=(--network "$name"); fi   # it needs an address of its own
machine "$name" "$docker_version" "${net[@]}" --hostname covebox -v "$old:/media/old.tar:ro" -v "$new:/media/new.tar:ro"
where sh -c 'mkdir -p /srv/old /srv/new && tar -xf /media/old.tar -C /srv/old && tar -xf /media/new.tar -C /srv/new'
old_pkg="$(where sh -c 'ls -d /srv/old/cove-*')"; new_pkg="$(where sh -c 'ls -d /srv/new/cove-*')"

echo "== install $(basename "$old_pkg") ($mode)"
{ echo "MODE=$mode"; echo "PORT=8080"; [ "$mode" != empty ] || echo "SITE_NAME=Plant one"; [ "$open" = 0 ] || case "$mode" in empty) echo "LISTEN=0.0.0.0" ;; install) echo "HOST_NAME=covebox" ;; esac; } | where sh -c 'cat > /root/answers.env'
out="$(where "$old_pkg/install.sh" --config /root/answers.env 2>&1)" && ok "installed" || { bad "the old installation failed"; exit 1; }
where sh -c 'echo COVE_DB_MEMORY=900m >> /opt/cove/.env; cd /opt/cove && docker compose up -d >/dev/null 2>&1'
report_digest() { where bash -s -- "$SITE" "$REPORT" <<<"$api"' cove_get "$1" "/api/v1/reports/$2/download" | sha256sum | cut -d" " -f1'; }
if [ "$mode" = install ]; then
  echo "== put data in"
  if [ "$open" = 1 ]; then BASE=https://covebox:8080; CURL=(--cacert /opt/cove/secrets/tls_certificate --resolve covebox:8080:127.0.0.1); else BASE=http://127.0.0.1:8080; fi
  for _ in $(seq 60); do where /opt/cove/cove answers && break; sleep 1; done
  first_launch "$(setup_code "$out")" required true; password_works "before the update"
  call GET /api/v1/instance/sites; SITE="$(field '.items[0].code')"
  where sh -c 'mkdir -p /root/curl && printf "cacert=/opt/cove/secrets/tls_certificate\nresolve=covebox:8080:127.0.0.1\n" > /root/curl/.curlrc'
  api="set -euo pipefail; cd /opt/cove; PATH=\"\$PWD/bin:\$PATH\"; export COVE_URL=$BASE; [ $open = 0 ] || export CURL_HOME=/root/curl; source tools/lib/api.sh; JAR=$JAR;"
  REPORT="$({ echo "$api"; cat <<'DATA'
cove_post "$1" /api/v1/connectors '{"code":"plant-cmdb","name":"Plant CMDB","adapterKind":"cmdb.snapshot","authoritative":true,"permittedEvidenceStates":["installed"]}' >/dev/null
cove_import_file "$1" plant-cmdb fixtures/payroll/west/cmdb-snapshot.json true >/dev/null
curl -fsS -o /dev/null -b "$JAR" -X PUT -H "X-Cove-Site: $1" -H "X-CSRF-Token: $(cove_csrf)" -H 'Content-Type: application/json' \
  -d '{"provider":"openai-compatible","address":"https://ai.example.test/v1","model":"made-up-model","key":"made-up-key-for-the-update-test","shareNames":false}' "$COVE_URL/api/v1/assistant"
id="$(cove_post "$1" /api/v1/reports '{"kind":"evidenceRegister","format":"json","from":"2026-12-01T00:00:00Z","to":"2026-12-02T00:00:00Z"}' | jq -r .id)"
for _ in $(seq 120); do [ "$(cove_get "$1" "/api/v1/reports/$id" | jq -r .status)" != succeeded ] || { echo "$id"; exit 0; }; sleep 1; done; exit 1
DATA
  } | where bash -s -- "$SITE")" && ok "an import, a COVE AI key and a report are in" || bad "the data could not be put in"
  digest="$(report_digest)"
fi
if [ "$mode" = empty ]; then
  echo "== put data in"
  # As a person would: a connection, an import through the worker, and a COVE AI key, which COVE encrypts with its key ring.
  where bash -s <<'DATA' && ok "a connection, an import, a COVE AI key and an enrolled diver are in" || bad "the data could not be put in"
set -euo pipefail
cd /opt/cove; PATH="$PWD/bin:$PATH"; export COVE_URL=http://127.0.0.1:8080
for _ in $(seq 60); do ./cove answers && break; sleep 1; done
source tools/lib/api.sh
cove_login demo:all
cove_post lab /api/v1/connectors '{"code":"plant-cmdb","name":"Plant CMDB","adapterKind":"cmdb.snapshot","authoritative":true,"permittedEvidenceStates":["installed"]}' >/dev/null
cove_import_file lab plant-cmdb fixtures/payroll/west/cmdb-snapshot.json true >/dev/null
curl -fsS -o /dev/null -b "$JAR" -X PUT -H 'X-Cove-Site: lab' -H "X-CSRF-Token: $(cove_csrf)" -H 'Content-Type: application/json' \
  -d '{"provider":"openai-compatible","address":"https://ai.example.test/v1","model":"made-up-model","key":"made-up-key-for-the-update-test","shareNames":false}' "$COVE_URL/api/v1/assistant"
# A scan diver, enrolled as its host would. Its key has to go on working after the update, before anyone has set COVE up.
token="$(cove_post lab /api/v1/divers '{"kind":"tls-scan","name":"Plant scan","target":"10.20.0.0/24"}' | jq -r .install.token)"
curl -fsS -H 'Content-Type: application/json' -d "{\"token\":\"$token\",\"hostname\":\"scan-host\",\"version\":\"tls-scan 4\"}" "$COVE_URL/divers/enrol" | jq -r .key > /root/diver-key
[ "$(wc -c < /root/diver-key)" -gt 20 ]
DATA
fi
where sh -c 'openssl ecparam -name secp384r1 -genkey -noout -out /root/backup-key.pem 2>/dev/null && openssl pkey -in /root/backup-key.pem -pubout -out /root/backup-key.pub'
where /opt/cove/cove backup --out /root/backup-old --key /root/backup-key.pem >/dev/null 2>&1 && ok "backup taken with the old version" || bad "the old version's backup failed"

rows() { where sh -c 'cd /opt/cove && docker compose exec -T db psql -X -A -t -U postgres -d cove -f -' < "$(dirname "$0")/../../tools/lib/backup-state.sql" | grep -E '^(total|count|reference|snapshot)\|' | grep -vE '\|(__EFMigrationsHistory|AuditEvents|Outbox|Inbox|ProtectionKeys)\|' | LC_ALL=C sort; }
files() { where sh -c 'cd /opt/cove && md5sum secrets/postgres_password secrets/cove_db_password secrets/cove_migrator_password && docker compose exec -T api sh -c "cat /var/lib/cove/keys/*.xml; find /var/lib/cove/evidence -type f | sort | xargs -r cat" | md5sum'; }
rows_before="$(rows)"; files_before="$(files)"

echo "== update with $(basename "$new_pkg")"
start=$(date +%s)
how=(); if [ "$several" = 1 ]; then printf 'MACHINES=several\n' | where sh -c 'cat > /root/several.env'; how=(--config /root/several.env); fi
if out="$(where "$new_pkg/install.sh" "${how[@]}" </dev/null 2>&1)"; then ok "install.sh finished in $(( $(date +%s) - start )) s"; else bad "install.sh failed"; tail -30 <<<"$out"; exit 1; fi
sed 's/^\( *Setup code \).*/\1(not shown)/; s/^/     /' <<<"$out"
setting() { where sed -n "s/^$1=//p" /opt/cove/.env | tr -d "'"; }
same "the version" "$(where cat "$new_pkg/VERSION")" "$(setting COVE_VERSION)"
if missing="$(LC_ALL=C comm -23 <(printf '%s\n' "$rows_before") <(rows))" && [ -n "$rows_before" ] && [ -z "$missing" ]; then ok "every table of the old version holds the same rows ($(wc -l <<<"$rows_before") counts compared)"; else bad "rows changed: $(head -5 <<<"$missing" | tr '\n' ' ')"; fi
same "passwords, the key ring and uploaded files are the same" "$files_before" "$(files)"
same "a setting added by hand is kept" 900m "$(setting COVE_DB_MEMORY)"
where /opt/cove/cove status >/dev/null 2>&1 && ok "cove status" || bad "cove status"
if [ "$mode" = sample ]; then
  same "it stays a sample" sample "$(setting COVE_MODE)"
  same "the sample accounts still open COVE" 200 "$(where curl -s -o /dev/null -w '%{http_code}' http://127.0.0.1:8080/auth/demo/users)"
elif [ "$mode" = install ]; then
  call GET /auth/session; same "the session from before the update goes on" 200 "$STATUS"
  grep -q "Sign in    with your account" <<<"$out" && ok "no new setup code is given" || bad "the installer does not say to sign in with the account"
  password_works "after the update"
  call GET /api/v1/imports "" -H "X-Cove-Site: $SITE"; same "the import is there" 1 "$(field '[.items[] | select(.status == "succeeded" or .status == "partial")] | length')"
  same "the report from before downloads, byte for byte" "$digest" "$(report_digest)"
  same "it runs on one machine or on several, as asked" "$([ "$several" = 1 ] && echo first || echo one)" "$(node="$(setting COVE_NODE)"; echo "${node:-one}")"
else
  same "the mode is now install" install "$(setting COVE_MODE)"
  health="http://127.0.0.1:$(setting COVE_HEALTH_PORT)"; [ "$open" = 1 ] || health=http://127.0.0.1:8080
  if [ "$open" = 1 ]; then
    BASE=https://covebox:8080; CURL=(--cacert /opt/cove/secrets/tls_certificate --resolve covebox:8080:127.0.0.1)
    same "it keeps its port and now answers over HTTPS" 200 "$(where curl -s -o /dev/null -w '%{http_code}' "${CURL[@]}" $BASE/health/ready)"
  else BASE=http://127.0.0.1:8080; fi
  code="$(setup_code "$out")"; code_stays_on_the_screen "$code"
  # Nobody has made the root administrator yet. The diver of 0.2.0 goes on delivering all the same; nothing else answers.
  tls=""; [ "$open" = 0 ] || tls="--cacert /opt/cove/secrets/tls_certificate --resolve covebox:8080:127.0.0.1"
  as_diver() { where sh -c "curl -s -o /dev/null -w '%{http_code}' $tls -H \"Authorization: Diver \$(cat /root/diver-key)\" $*"; }
  same "before setup, the console's API is closed" 403 "$(where sh -c "curl -s -o /dev/null -w '%{http_code}' $tls $BASE/api/v1/me")"
  same "before setup, the diver from 0.2.0 still says it is alive" 204 "$(as_diver -X POST "$BASE/divers/hello")"
  same "and its delivery is accepted" 202 "$(as_diver -X POST -H "'Content-Type: application/json'" -d "'{\"schema\":\"cove.tls-scan/1\",\"scanId\":\"before-setup\",\"scanner\":\"COVE scan diver 4\",\"tls\":\"OpenSSL 3.5.0\",\"range\":\"10.20.0.0/24\",\"startedAt\":\"2026-12-01T03:00:00Z\",\"hosts\":[]}'" "$BASE/divers/deliveries")"
  same "a wrong key opens nothing" 401 "$(where sh -c "curl -s -o /dev/null -w '%{http_code}' $tls -X POST -H 'Authorization: Diver lab.00000000000000000000000000000000.wrong' $BASE/divers/hello")"
  first_launch "$code" required false
  same "the built-in account is gone" 404 "$(where curl -s -o /dev/null -w '%{http_code}' "$health/auth/demo/users")"
  password_works "after the update"
  call GET /api/v1/instance/sites; same "the trial's site is there" "lab Plant one" "$(field '.items[0] | .code + " " + .name')"
  call GET /api/v1/imports "" -H 'X-Cove-Site: lab'; same "root sees the import from before, and the scan the diver delivered before setup" 2 "$(field '[.items[] | select(.status == "succeeded" or .status == "partial")] | length')"
fi

echo "== restore the old version's backup into the updated installation"
if out="$(where /opt/cove/cove restore --in /root/backup-old --public-key /root/backup-key.pub --yes 2>&1)" && grep -q '^restore: ok' <<<"$out"; then ok "cove restore"; else bad "cove restore: $(tail -4 <<<"$out")"; fi
if missing="$(LC_ALL=C comm -23 <(printf '%s\n' "$rows_before") <(rows))" && [ -z "$missing" ]; then ok "the restored tables hold the old rows"; else bad "rows differ after the restore: $(head -5 <<<"$missing" | tr '\n' ' ')"; fi
if [ "$mode" = empty ]; then
  grep -q 'setup-code' <<<"$out" && ok "the restore says how to create the administrator" || bad "the restore does not mention the setup code"
  code="$(where /opt/cove/cove setup-code 2>/dev/null || true)"; [ -n "$code" ] && ok "and a new setup code is given" || bad "no setup code after the restore"
elif [ "$mode" = install ]; then
  password_works "after the restore"; same "and the report downloads" "$digest" "$(report_digest)"
fi

echo
if [ "$fails" = 0 ]; then echo "update: ok ($mode$([ "$open" = 0 ] || echo ', open to others'))"; else echo "update: $fails failure(s)"; exit 1; fi
