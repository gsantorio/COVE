# Shared by cluster.sh and standby.sh: three simulated machines on one network without a way out, and COVE driven on any
# of them. Source this file after lib.sh. The caller sets package, prefix, subnet, docker_version and keep, and newer (a later package) or nothing.
# Each "machine" is a Docker-in-Docker container with a Docker daemon of its own and its own address on that network.
# shellcheck shell=bash
# shellcheck disable=SC2154 # set by the caller
A=$subnet.11 B=$subnet.12 C=$subnet.13
name_of() { case "$1" in "$A") echo "$prefix-a" ;; "$B") echo "$prefix-b" ;; *) echo "$prefix-c" ;; esac; }
at() { local m; m="$(name_of "$1")"; shift; docker exec -i "$m" "$@"; }   # address command...
where() { at "$A" "$@"; }   # lib.sh runs its requests on machine A, against whichever machine 'ask' chose
cleanup() {
  rm -rf "${work_dir:-}"
  [ "$keep" = 1 ] && { echo "kept: docker exec -it $prefix-a bash   (also -b, -c; remove with: docker rm -fv NAME, docker network rm $prefix)"; return; }
  docker rm -fv "$prefix-a" "$prefix-b" "$prefix-c" >/dev/null 2>&1 || true
  docker network rm "$prefix" >/dev/null 2>&1 || true
}
trap cleanup EXIT
docker rm -fv "$prefix-a" "$prefix-b" "$prefix-c" >/dev/null 2>&1 || true; docker network rm "$prefix" >/dev/null 2>&1 || true
docker network create --internal --subnet "$subnet.0/24" "$prefix" >/dev/null

SITE="" OUT="" RC=0
DIR=/opt/cove; BASE=https://cove.example.test
start_machine() { # address : with the package unpacked
  machine "$(name_of "$1")" "$docker_version" --network "$prefix" --ip "$1" --hostname "$(name_of "$1" | sed 's/.*-/box-/')" -v "$package:/media/package.tar:ro" ${newer:+-v "$newer:/media/newer.tar:ro"}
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
sql_at() { at "$1" sh -c "cd $DIR && docker compose exec -T db psql -X -A -t -U postgres -d cove -c \"\$(cat)\"" <<<"$2"; }
sql() { sql_at "$A" "$1"; }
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
served() { where sh -c "openssl s_client -connect $1:443 -servername cove.example.test </dev/null 2>/dev/null | openssl x509 -noout -fingerprint -sha256"; }   # address -> the certificate it answers with
psql_from() { # address, address of the database, TLS mode, user, database -> what the server says
  at "$1" sh -c 'cat > /dev/null; docker run --rm -i --entrypoint psql -e PGPASSWORD=none "$(sed -n s/^COVE_DB_IMAGE=//p /srv/cove/images.env)" -X -d "host='"$2"' port=5432 user='"$4"' dbname='"$5"' sslmode='"$3"' connect_timeout=5" -c "SELECT 1" 2>&1' </dev/null || true
}
code_of() { sed -n 's/^The code that opens it: *//p' <<<"$1"; }
