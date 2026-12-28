#!/usr/bin/env bash
# Installs a COVE offline package on several machines and checks that they work as one.
#
#   tests/install/cluster.sh <package.tar> [--docker 29|25|...] [--only several|convert] [--keep]
#
# Each "machine" is a Docker-in-Docker container with a Docker daemon of its own. They share one Docker network that has
# no way out, each with its own address there. This simulates several machines on one host: it proves the installer, the
# join, the access rules and what the machines share. It proves nothing about real networks, firewalls or balancers.
#   several   A is installed as the first of several; B is invited and joins; C tries to join without an invitation;
#             each does the other's work; A's API stops; a backup is restored; B is removed and uninstalled
#   convert   an installation of one machine, with a report and a certificate chosen in the console, becomes the first of several
# At most three machines run at once. Needs what offline.sh needs, about 9 GB of disk and 3 GB of memory.
# COVE_TEST_PREFIX changes the beginning of the names of what it creates in Docker (default cove-install-test).
set -euo pipefail
usage="usage: tests/install/cluster.sh <package.tar> [--docker VERSION] [--only several|convert] [--keep]"
package="${1:-}"; [ -f "$package" ] || { echo "$usage" >&2; exit 64; }
shift; docker_version=29; keep=0; only=""
while [ $# -gt 0 ]; do
  case "$1" in --docker) docker_version="$2"; shift 2 ;; --only) only="$2"; shift 2 ;; --keep) keep=1; shift ;; *) echo "$usage" >&2; exit 64 ;; esac
done
case "$only" in ""|several|convert) ;; *) echo "$usage" >&2; exit 64 ;; esac
here="$(cd "$(dirname "$0")" && pwd)"
# shellcheck source=tests/install/lib.sh
source "$here/lib.sh"
package="$(readlink -f "$package")"; prefix="${COVE_TEST_PREFIX:-cove-install-test}-cluster"
A=10.213.77.11 B=10.213.77.12 C=10.213.77.13
name_of() { case "$1" in "$A") echo "$prefix-a" ;; "$B") echo "$prefix-b" ;; *) echo "$prefix-c" ;; esac; }
at() { local m; m="$(name_of "$1")"; shift; docker exec -i "$m" "$@"; }   # address command...
where() { at "$A" "$@"; }   # lib.sh runs its requests on machine A, against whichever machine 'ask' chose
cleanup() {
  [ "$keep" = 1 ] && { echo "kept: docker exec -it $prefix-a bash   (also -b, -c; remove with: docker rm -fv NAME, docker network rm $prefix)"; return; }
  docker rm -fv "$prefix-a" "$prefix-b" "$prefix-c" >/dev/null 2>&1 || true
  docker network rm "$prefix" >/dev/null 2>&1 || true
}
trap cleanup EXIT
docker rm -fv "$prefix-a" "$prefix-b" "$prefix-c" >/dev/null 2>&1 || true; docker network rm "$prefix" >/dev/null 2>&1 || true
docker network create --internal --subnet 10.213.77.0/24 "$prefix" >/dev/null

DIR=/opt/cove; BASE=https://cove.example.test
start_machine() { # address : with the package unpacked
  machine "$(name_of "$1")" "$docker_version" --network "$prefix" --ip "$1" --hostname "$(name_of "$1" | sed 's/.*-/box-/')" -v "$package:/media/package.tar:ro"
  at "$1" sh -c 'mkdir -p /srv && tar -xf /media/package.tar -C /srv && mv /srv/cove-* /srv/cove'
}
install_at() { # address, options... : answers on standard input. Its output goes to OUT, its exit code to RC
  local to="$1"; shift
  RC=0; OUT="$(at "$to" sh -c 'umask 077; cat > /root/answers.env; exec /srv/cove/install.sh --config /root/answers.env "$@"' install "$@" 2>&1)" || RC=$?
}
shown() { sed 's/^\( *Setup code \).*/\1(not shown)/; s/^/     /' <<<"$OUT"; }
ask() { # address of the machine that answers for cove.example.test from now on
  CURL=(--cacert /root/certificates.pem --resolve "cove.example.test:443:$1")
  printf 'cacert=/root/certificates.pem\nresolve="cove.example.test:443:%s"\n' "$1" | where sh -c 'mkdir -p /root/curl && cat > /root/curl/.curlrc'
}
trust() { at "$1" cat "$DIR/secrets/tls_certificate" | where sh -c 'cat >> /root/certificates.pem'; }
ready_at() { where curl -sk -m 10 -o /dev/null -w '%{http_code}' "https://$1/health/ready" || true; }
becomes() { # what, seconds, wanted, command...
  local what="$1" limit="$2" wanted="$3" found="" start=$SECONDS; shift 3
  while [ $((SECONDS - start)) -le "$limit" ]; do found="$("$@")"; [ "$found" != "$wanted" ] || { ok "$what (after $((SECONDS - start)) s)"; return; }; sleep 2; done
  bad "$what: expected '$wanted', found '$found' after $limit s"
}
sql() { where sh -c "cd $DIR && docker compose exec -T db psql -X -A -t -U postgres -d cove -c \"\$(cat)\"" <<<"$1"; }
script() { # with the functions of tools/lib/api.sh, as the person signed in, against the machine 'ask' chose
  { echo 'set -euo pipefail; cd /opt/cove; PATH="$PWD/bin:$PATH"; export CURL_HOME=/root/curl COVE_URL=https://cove.example.test; source tools/lib/api.sh; JAR=/tmp/cove-test-cookies'; cat; } | where bash -s -- "$@"
}
report_made() { # -> its number, once the worker finished it
  script "$SITE" <<'S'
id="$(cove_post "$1" /api/v1/reports '{"kind":"evidenceRegister","format":"json","from":"2026-12-01T00:00:00Z","to":"2026-12-02T00:00:00Z"}' | jq -r .id)"
for _ in $(seq 120); do s="$(cove_get "$1" "/api/v1/reports/$id" | jq -r .status)"; [ "$s" != succeeded ] || { echo "$id"; exit 0; }; [ "$s" != failed ] || break; sleep 1; done
echo "report $id: $s" >&2; exit 1
S
}
report_digest() { script "$SITE" "$1" <<<'cove_get "$1" "/api/v1/reports/$2/download" | sha256sum | cut -d" " -f1'; }
import_made() { # name of a new source -> what became of an import into it
  script "$SITE" "$1" <<'S'
cove_post "$1" /api/v1/connectors "{\"code\":\"$2\",\"name\":\"$2\",\"adapterKind\":\"cmdb.snapshot\",\"authoritative\":true,\"permittedEvidenceStates\":[\"installed\"]}" >/dev/null
cove_import_file "$1" "$2" fixtures/payroll/west/cmdb-snapshot.json true
S
}
imports_seen() { call GET /api/v1/imports "" -H "X-Cove-Site: $SITE"; field '[.items[] | select(.status == "succeeded" or .status == "partial")] | length'; }
site_code() { call GET /api/v1/instance/sites; SITE="$(field '.items[0].code')"; if [ -n "$SITE" ] && [ "$SITE" != null ]; then ok "the first site exists ($SITE)"; else bad "no site: $STATUS"; fi; }

watch_ps() { at "$1" sh -c 'rm -f /root/ps.log; touch /root/ps.on; (while [ -e /root/ps.on ]; do cat /proc/[0-9]*/cmdline; sleep 0.05; done > /root/ps.log 2>/dev/null) >/dev/null 2>&1 &'; }   # address: writes down every command line from now on
unwatch_ps() { at "$1" rm -f /root/ps.on; sleep 1; }
hidden() { # address, what, secret : on no command line, in no container's settings and in no log of that machine
  local place=""
  at "$1" grep -aq 'cove' /root/ps.log || place="nowhere, because no command line was written down"
  if [ -n "$place" ]; then :
  elif printf '%s' "$3" | at "$1" sh -c 'grep -aqF "$(cat)" /root/ps.log'; then place="a command line"
  elif printf '%s' "$3" | at "$1" sh -c 'docker inspect $(docker ps -aq) | grep -qF "$(cat)"'; then place="docker inspect"
  elif printf '%s' "$3" | at "$1" sh -c 'cat /opt/cove/.env /opt/cove/*.yaml /opt/cove/install.log | grep -qF "$(cat)"'; then place="a settings file or install.log"
  elif at "$1" sh -c 'cd /opt/cove && docker compose logs --no-color 2>&1' | grep -F "$3" >/dev/null; then place="a log"; fi
  if [ -z "$3" ] || [ -n "$place" ]; then bad "$2: found in ${place:-nothing, because it is empty}"; else ok "$2 is on no command line, in no 'docker inspect', settings file or log"; fi
}
code_of() { sed -n 's/^The code that opens it: *//p' <<<"$1"; }

several() {
  echo "== A: the first of several"
  start_machine "$A"
  # The installer's own HMAC against openssl's, with a key that is worth nothing.
  same "the HMAC of the join file is HMAC-SHA-256" "$(where sh -c 'openssl dgst -sha256 -mac HMAC -macopt hexkey:$(printf "%064d" 7) -r /srv/cove/INSTALL.md' | cut -d' ' -f1)" \
    "$(where bash -c 'source /srv/cove/tools/lib/node.sh; { printf "%064d\n" 7; cat /srv/cove/INSTALL.md; } | sh -c "$JOIN_SCRIPT" join hmac')"
  watch_ps "$A"
  install_at "$A" <<<$'MODE=install\nMACHINES=several\nHOST_NAME=cove.example.test'
  unwatch_ps "$A"; shown; same "the first machine is installed" 0 "$RC"; [ "$RC" = 0 ] || return 0
  grep -q "Health check: GET https://$A:443/health/ready" <<<"$OUT" && ok "it took its own address, and says what the balancer needs" || bad "the balancer's part is missing"
  local code; code="$(setup_code "$OUT")"; code_stays_on_the_screen "$code"
  trust "$A"; ask "$A"; same "A answers its health check" 200 "$(ready_at "$A")"
  first_launch "$code" required true
  password_works "on A"; site_code
  same "the database listens on A's own address only" "$A:5432" "$(where sh -c 'cd /opt/cove && docker compose port db 5432')"
  same "the key ring is in the database" t "$(sql 'SELECT count(*) > 0 FROM "ProtectionKeys"')"
  same "the access rules hold no trust, no md5 and no open network" 0 "$(where sh -c 'cd /opt/cove && docker compose exec -T db cat /var/run/postgresql/cove/hba' | grep -cE 'trust|md5|0\.0\.0\.0|::|samenet')"
  local password; password="$(where cat $DIR/secrets/cove_db_password)"
  hidden "$A" "the database password on A" "$password"

  echo "== the join file"
  watch_ps "$A"
  local out join code_b plain; out="$(where $DIR/cove node invite --address "$B" --out /root/b.join 2>&1)" || bad "node invite: $out"
  unwatch_ps "$A"
  code_b="$(code_of "$out")"; same "the code has 25 characters" 29 "${#code_b}"
  hidden "$A" "the code" "$code_b"
  if printf '%s' "$code_b" | where sh -c "grep -rqF \"\$(cat)\" $DIR /root/b.join"; then bad "the code is in a file"; else ok "the code is in no file of the installation"; fi
  same "the join file is closed to others" 600 "$(where stat -c %a /root/b.join)"
  rc=0; where $DIR/cove node invite --address "$B" --out /root/b.join >/dev/null 2>&1 || rc=$?; same "an existing file is not overwritten" 1 "$rc"
  open_b() { printf '%s' "$1" | where bash -c 'source /srv/cove/tools/lib/node.sh; join_open "$(join_code_clean "$(cat)")" /root/b.join'; }
  plain="$(open_b "${code_b,,}")" && ok "the file opens with its code, in small letters too" || bad "the file does not open"
  same "it carries these and nothing else" "nodes/ca.crt secrets/cove_db_password" "$(sed -n 's/^FILE \([^ ]*\) \([^ ]*\) .*/\1\/\2/p' <<<"$plain" | LC_ALL=C sort | paste -sd' ' -)"
  for s in postgres_password cove_migrator_password ca_key; do
    if grep -qF "$(where base64 -w0 "$DIR/secrets/$s")" <<<"$plain"; then bad "the join file holds $s"; else ok "the join file does not hold $s"; fi
  done
  where cat /root/b.join | grep -qF "$(printf '%s' "$password" | base64 -w0 | cut -c1-20)" && bad "the password can be read in the join file" || ok "nothing in the file can be read without the code"

  echo "== B: refusals first, then the join"
  start_machine "$B"
  where cat /root/b.join | at "$B" sh -c 'umask 077; cat > /root/b.join'
  # sha256 at the end is put right again, as someone who changes the file on purpose would.
  at "$B" bash -c 'cd /root; reseal() { sed "/^sha256 /,\$d" > "$1"; echo "sha256 $(sha256sum < "$1" | cut -d" " -f1)" >> "$1"; }
    awk "NR == 5 { c = substr(\$0, 1, 1); \$0 = (c == \"A\" ? \"B\" : \"A\") substr(\$0, 2) } 1" b.join > damaged.join; reseal changed.join < damaged.join; sed "2s/.*/version 0.0.1/" b.join | reseal old.join'
  sed "s/^EXPIRES=.*/EXPIRES=$(($(date +%s) - 60))/" <<<"$plain" | { printf '%s\n' "$code_b"; cat; } | at "$B" bash -c 'umask 077; source /srv/cove/tools/lib/node.sh; read -r code; join_seal "$(join_code_clean "$code")" "$(cat /srv/cove/VERSION)" > /root/expired.join'
  printf '%s\n' "$code_b" | at "$B" sh -c 'umask 077; cat > /root/code'
  printf '%s\n' "$(tr 'A-Y0-8' 'B-Z1-9' <<<"$code_b")" | at "$B" sh -c 'cat > /root/wrong'
  refused() { # address, what, file, code file, words in the message
    install_at "$1" --skip-verify <<<"MODE=join
JOIN_FILE=$3
JOIN_CODE_FILE=$4"
    if [ "$RC" != 0 ] && grep -q "$5" <<<"$OUT" && ! at "$1" test -e $DIR; then ok "$2: refused with the reason, and nothing was written"; else bad "$2: exit $RC, $(tail -2 <<<"$OUT")"; fi
  }
  refused "$B" "a wrong code" /root/b.join /root/wrong "does not open the join file"
  refused "$B" "a damaged file" /root/damaged.join /root/code "damaged or was changed"
  refused "$B" "a file changed on purpose" /root/changed.join /root/code "changed after it was made"
  refused "$B" "an expired file" /root/expired.join /root/code "has expired"
  refused "$B" "a file from another version" /root/old.join /root/code "from COVE 0.0.1"
  where sh -c "cd $DIR && docker compose stop db" >/dev/null 2>&1
  refused "$B" "no database there" /root/b.join /root/code "no answer from the database"
  where $DIR/cove start >/dev/null 2>&1; becomes "A is back" 60 200 ready_at "$A"
  watch_ps "$B"
  install_at "$B" --join /root/b.join <<<'JOIN_CODE_FILE=/root/code'
  unwatch_ps "$B"; shown; same "B joins" 0 "$RC"; [ "$RC" = 0 ] || return 0
  hidden "$B" "the code on B" "$code_b"; hidden "$B" "the database password on B" "$password"
  same "B runs the API and the worker, no database and no update" "api worker" "$(at "$B" sh -c 'cd /opt/cove && docker compose ps -a --format "{{.Service}}"' | sort | paste -sd' ' -)"
  same "B holds the service password and its certificate, no other secret" "cove_db_password tls_certificate tls_key" "$(at "$B" ls $DIR/secrets | paste -sd' ' -)"
  same "secrets folder and settings are closed to other accounts" "700 600" "$(at "$B" stat -c %a $DIR/secrets $DIR/.env | paste -sd' ' -)"
  same "B answers its health check" 200 "$(ready_at "$B")"
  at "$B" $DIR/cove status >/dev/null 2>&1 && ok "cove status on B" || bad "cove status on B"
  for c in backup restore setup-code "node list"; do rc=0; out="$(at "$B" $DIR/cove $c 2>&1)" || rc=$?; [ "$rc" = 1 ] && grep -q "first machine" <<<"$out" && ok "cove $c on B points to the first machine" || bad "cove $c on B: $rc $out"; done
  where $DIR/cove node list | sed 's/^/     /'
  where $DIR/cove node list | grep -qE "^$B .* connected \(" && ok "node list shows B connected" || bad "node list does not show B connected"

  echo "== the database's door"
  psql_from() { # address, TLS mode, user, database -> what the server says
    at "$1" sh -c 'cat > /dev/null; docker run --rm -i --entrypoint psql -e PGPASSWORD=none "$(sed -n s/^COVE_DB_IMAGE=//p /srv/cove/images.env)" -X -d "host='"$A"' port=5432 user='"$3"' dbname='"$4"' sslmode='"$2"' connect_timeout=5" -c "SELECT 1" 2>&1' </dev/null || true
  }
  psql_from "$B" disable cove_service cove | grep -q "no pg_hba.conf entry.*no encryption" && ok "B gets no connection without TLS" || bad "without TLS: $(psql_from "$B" disable cove_service cove)"
  for who in "postgres postgres" "cove_migrator cove" "cove_service postgres"; do
    # shellcheck disable=SC2086 # two words
    psql_from "$B" require $who | grep -q "no pg_hba.conf entry" && ok "B may not even try ${who% *} on database ${who#* }" || bad "B as $who: $(psql_from "$B" require $who)"
  done

  echo "== one COVE on two machines"
  trust "$B"
  ask "$B"; call GET /auth/session; same "the session opened on A is valid on B" 200 "$STATUS"
  password_works "on B"
  ask "$A"; call GET /auth/session; same "the sign-in made on B is valid on A" 200 "$STATUS"
  at "$B" sh -c "cd $DIR && docker compose stop worker" >/dev/null 2>&1
  ask "$B"; out="$(import_made plant-one 2>&1)" && ok "an upload to B is read by A's worker" || bad "import through B: $out"
  same "its result shows on B" 1 "$(imports_seen)"; ask "$A"; same "and on A" 1 "$(imports_seen)"
  local report digest; report="$(report_made)" || bad "no report on A"
  digest="$(report_digest "$report")"; ask "$B"; same "a report made on A downloads from B, byte for byte" "$digest" "$(report_digest "$report")"
  at "$B" $DIR/cove start >/dev/null 2>&1; where sh -c "cd $DIR && docker compose stop worker" >/dev/null 2>&1
  ask "$A"; out="$(import_made plant-two 2>&1)" && ok "an upload to A is read by B's worker" || bad "import through A: $out"
  where sh -c "cd $DIR && docker compose stop api" >/dev/null 2>&1
  same "with A's API stopped, B is ready" 200 "$(ready_at "$B")"
  ask "$B"; call GET /auth/session; same "and goes on with the session" 200 "$STATUS"
  where $DIR/cove start >/dev/null 2>&1; becomes "A is back" 90 200 ready_at "$A"

  echo "== C was not invited"
  start_machine "$C"
  where cat /root/b.join | at "$C" sh -c 'umask 077; cat > /root/b.join'; printf '%s\n' "$code_b" | at "$C" sh -c 'umask 077; cat > /root/code'
  refused "$C" "C with B's file and code" /root/b.join /root/code "$C was not invited"
  docker rm -fv "$(name_of "$C")" >/dev/null

  echo "== a package that does not fit the database"
  update_b() { RC=0; OUT="$(at "$B" /srv/cove/install.sh --skip-verify </dev/null 2>&1)" || RC=$?; }
  at "$B" sh -c 'cp /srv/cove/migrations/cove-idempotent.sql /root/m.sql; last=$(grep -oE "[0-9]{14}_[A-Za-z0-9_]+" /root/m.sql | sort | tail -1); grep -v "$last" /root/m.sql > /srv/cove/migrations/cove-idempotent.sql'
  update_b; [ "$RC" != 0 ] && grep -q "newer than this package" <<<"$OUT" && ok "an older package on B stops and says so" || bad "older package: $RC $(tail -2 <<<"$OUT")"
  at "$B" sh -c "{ cat /root/m.sql; echo \"'29991231235959_Later'\"; } > /srv/cove/migrations/cove-idempotent.sql"
  update_b; [ "$RC" != 0 ] && grep -q "Update the first machine" <<<"$OUT" && ok "a newer package on B stops and says so" || bad "newer package: $RC $(tail -2 <<<"$OUT")"
  same "and B still answers" 200 "$(ready_at "$B")"
  at "$B" cp /root/m.sql /srv/cove/migrations/cove-idempotent.sql
  update_b; same "the same package runs again on B" 0 "$RC"; same "and keeps its settings" "0 changes" "$(at "$B" sh -c "diff $DIR/.env $DIR/.env.previous" | grep '^[<>]' | grep -vc '#' || true) changes"
  RC=0; OUT="$(where /srv/cove/install.sh --skip-verify </dev/null 2>&1)" || RC=$?; same "and on A" 0 "$RC"; same "which keeps its settings too" "0 changes" "$(where sh -c "diff $DIR/.env $DIR/.env.previous" | grep '^[<>]' | grep -vc '#' || true) changes"
  becomes "B is ready after that" 60 200 ready_at "$B"

  echo "== backup and restore on the first machine"
  where sh -c 'openssl ecparam -name secp384r1 -genkey -noout -out /root/backup-key.pem 2>/dev/null && openssl pkey -in /root/backup-key.pem -pubout -out /root/backup-key.pub'
  out="$(where $DIR/cove backup --out /root/backup-1 --key /root/backup-key.pem 2>&1)" && grep -q '^backup: ok' <<<"$out" && ok "cove backup" || bad "cove backup: $(tail -4 <<<"$out")"
  ask "$A"; import_made plant-three >/dev/null 2>&1 || bad "the import after the backup"
  at "$B" $DIR/cove stop >/dev/null 2>&1
  out="$(where $DIR/cove restore --in /root/backup-1 --public-key /root/backup-key.pub --yes 2>&1)" && grep -q '^restore: ok' <<<"$out" && ok "cove restore" || bad "cove restore: $(tail -4 <<<"$out")"
  at "$B" $DIR/cove start >/dev/null 2>&1; becomes "B is ready on the restored database" 90 200 ready_at "$B"
  ask "$B"; call GET /auth/session; same "the session goes on, on B" 200 "$STATUS"; same "B shows what the backup held" 2 "$(imports_seen)"
  same "the report from before downloads from B" "$digest" "$(report_digest "$report")"

  echo "== a new password for the database"
  where rm $DIR/secrets/cove_db_password
  RC=0; OUT="$(where /srv/cove/install.sh --skip-verify </dev/null 2>&1)" || RC=$?; same "A makes one" 0 "$RC"
  [ "$(where cat $DIR/secrets/cove_db_password)" != "$password" ] && ok "and it is another one" || bad "the password is the old one"
  update_b; [ "$RC" != 0 ] && grep -q "does not accept the password" <<<"$OUT" && ok "B's installer says that its password is not good any more" || bad "B with the old password: $RC $(tail -2 <<<"$OUT")"
  out="$(where $DIR/cove node invite --address "$B" --out /root/b2.join 2>&1)"; where cat /root/b2.join | at "$B" sh -c 'cat > /root/b2.join'; code_of "$out" | at "$B" sh -c 'cat > /root/code'
  install_at "$B" --skip-verify --join /root/b2.join <<<'JOIN_CODE_FILE=/root/code'; same "B joins again with a new file, over what it had" 0 "$RC"
  becomes "B is ready with it" 60 200 ready_at "$B"

  echo "== B leaves"
  out="$(where $DIR/cove node remove --address "$B" 2>&1)" && ok "node remove" || bad "node remove: $out"
  becomes "B is not ready any more" 60 503 ready_at "$B"
  where $DIR/cove node list | grep -q "^$B " && bad "B is still on the list" || ok "B is off the list"
  update_b; [ "$RC" != 0 ] && grep -q "was not invited, or was removed" <<<"$OUT" && ok "B's installer says why" || bad "B's installer: $(tail -2 <<<"$OUT")"
  same "A is not touched by that" 200 "$(ready_at "$A")"
  rc=0; at "$B" $DIR/cove uninstall --delete-data >/dev/null 2>&1 </dev/null || rc=$?; same "uninstall on B does not offer to delete data" 1 "$rc"
  at "$B" $DIR/cove uninstall >/dev/null 2>&1 && ok "cove uninstall on B" || bad "cove uninstall on B"
  [ -z "$(at "$B" sh -c 'docker ps -aq; docker volume ls -q')" ] && ! at "$B" test -e $DIR && ok "nothing of COVE runs or is stored on B" || bad "something is left on B"
  ask "$A"; same "all records are still on A" 2 "$(imports_seen)"; same "and the report" "$digest" "$(report_digest "$report")"
  docker rm -fv "$(name_of "$A")" "$(name_of "$B")" >/dev/null
}

convert() {
  echo "== one machine becomes the first of several"
  start_machine "$A"
  install_at "$A" <<<$'MODE=install\nHOST_NAME=cove.example.test'; same "an installation of one machine" 0 "$RC"; [ "$RC" = 0 ] || { shown; return 0; }
  same "it is what it always was" "Directory Path" "$(where sh -c 'cd /opt/cove && docker compose exec -T api printenv Cove__EvidenceStore__Kind Cove__Identity__SessionKeyRing' | paste -sd' ' -)"
  where sh -c 'cd /opt/cove && docker compose port db 5432 2>/dev/null' | grep -qv ':0$' && bad "its database is published" || ok "its database is on no port"
  trust "$A"; ask "$A"; first_launch "$(setup_code "$OUT")" required true; password_works "before"; site_code
  import_made plant-one >/dev/null 2>&1 && ok "an import" || bad "the import"
  local report digest; report="$(report_made)" || bad "no report"; digest="$(report_digest "$report")"
  local tls=/api/v1/instance/server-certificate
  call POST $tls/requests '{"names":["cove.example.test"],"keyType":"ecdsa-p256","organization":"Example Ltd"}'
  field .requestPem | where sh -c 'cd /root && cat > r.csr && printf "extendedKeyUsage=serverAuth\nsubjectAltName=DNS:cove.example.test\n" > r.ext &&
    openssl req -x509 -newkey ec -pkeyopt ec_paramgen_curve:P-256 -nodes -days 90 -subj "/CN=Test authority" -addext keyUsage=critical,keyCertSign -keyout ca.key -out ca.crt 2>/dev/null &&
    openssl x509 -req -in r.csr -CA ca.crt -CAkey ca.key -CAcreateserial -days 60 -extfile r.ext -out r.crt 2>/dev/null && cat r.crt ca.crt > r.pem && cat ca.crt >> certificates.pem'
  call POST $tls/certificates "$(where cat /root/r.pem | jq -Rsc '{ certificatePem: . }')"
  call PUT $tls/assignment "$(jq -nc --arg id "$(field .stored.id)" '{ certificateId: $id }')"; same "a certificate is chosen in the console" 200 "$STATUS"
  local chosen; chosen="$(where openssl x509 -in /root/r.crt -noout -fingerprint -sha256)"
  served() { where sh -c "openssl s_client -connect $1:443 -servername cove.example.test </dev/null 2>/dev/null | openssl x509 -noout -fingerprint -sha256"; }
  becomes "COVE answers with it" 30 "$chosen" served "$A"
  # A report's file is gone: the installer must not switch, and COVE must go on as it was.
  where sh -c 'cd /opt/cove && docker compose exec -T api mv /var/lib/cove/evidence/reports /var/lib/cove/evidence/away'
  install_at "$A" --skip-verify --reconfigure <<<$'MODE=install\nMACHINES=several'
  [ "$RC" != 0 ] && grep -q "COVE runs on this machine alone, as before" <<<"$OUT" && ok "with a missing file it stops, and says what is missing" || { bad "a missing file: $RC"; shown; }
  becomes "COVE answers as one machine" 90 200 ready_at "$A"
  same "with its files where they were" Directory "$(where sh -c 'cd /opt/cove && docker compose exec -T api printenv Cove__EvidenceStore__Kind')"
  where sh -c 'cd /opt/cove && docker compose exec -T api mv /var/lib/cove/evidence/away /var/lib/cove/evidence/reports'
  # This time with a certificate of the site's own, which the other machines then get in the join file, like the two files after it.
  where sh -c 'cd /root && openssl req -x509 -newkey ec -pkeyopt ec_paramgen_curve:P-256 -nodes -days 90 -subj "/CN=cove.example.test" -addext subjectAltName=DNS:cove.example.test -keyout site.key -out site.crt 2>/dev/null'
  where sh -c 'cp /root/ca.crt /opt/cove/trusted-ca/site.crt && echo made-up-key > /opt/cove/connection-keys/plant.token && chmod 644 /opt/cove/trusted-ca/* /opt/cove/connection-keys/*'
  install_at "$A" --skip-verify --reconfigure <<<$'MODE=install\nMACHINES=several\nTLS_CERTIFICATE=/root/site.crt\nTLS_KEY=/root/site.key'
  shown; same "install.sh --reconfigure with MACHINES=several" 0 "$RC"
  same "its files and key ring are now in the database" "Database Database" "$(where sh -c 'cd /opt/cove && docker compose exec -T api printenv Cove__EvidenceStore__Kind Cove__Identity__SessionKeyRing' | paste -sd' ' -)"
  same "the report is still there" "$digest" "$(report_digest "$report")"
  same "so is the certificate chosen in the console: its key could be opened" "$chosen" "$(served "$A")"
  call GET /auth/session; same "the open session goes on" 200 "$STATUS"
  same "the import is there" 1 "$(imports_seen)"
  local out; out="$(where $DIR/cove node invite --address "$B" --out /root/b.join 2>&1)" && ok "it can invite" || bad "node invite: $out"
  start_machine "$B"
  where cat /root/b.join | at "$B" sh -c 'cat > /root/b.join'; code_of "$out" | at "$B" sh -c 'umask 077; cat > /root/code'
  install_at "$B" --join /root/b.join <<<'JOIN_CODE_FILE=/root/code'; same "B joins" 0 "$RC"; [ "$RC" = 0 ] || shown
  carried() { at "$1" sh -c "cd $DIR && md5sum secrets/tls_certificate secrets/tls_key trusted-ca/* connection-keys/* nodes/ca.crt"; }
  same "the site's certificate and key, authorities and connection keys came along" "$(carried "$A")" "$(carried "$B")"
  becomes "B answers with the certificate chosen in the console" 30 "$chosen" served "$B"
  ask "$B"; same "the report from before downloads from B" "$digest" "$(report_digest "$report")"
  rc=0; install_at "$A" --skip-verify --reconfigure <<<$'MODE=install\nMACHINES=one'; [ "$RC" != 0 ] && grep -q "cannot go back" <<<"$OUT" && ok "it does not go back to one machine, and says so" || bad "MACHINES=one: $RC"
}

SITE="" OUT="" RC=0
[ "$only" = convert ] || several
[ "$only" = several ] || convert

echo
if [ "$fails" = 0 ]; then echo "cluster install: ok (${only:-several and convert}, Docker $docker_version)"; else echo "cluster install: $fails failure(s)"; exit 1; fi
