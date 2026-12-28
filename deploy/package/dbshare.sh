#!/bin/bash
# Runs inside the package's PostgreSQL when it serves several machines (compose.several.yaml).
#
#   dbshare.sh start postgres ...     writes who may connect, then starts PostgreSQL with TLS
#   dbshare.sh access [--only-own]    writes it again and applies it at once; machines that lost their place are cut off.
#                                     --only-own lets in nobody but this machine's own containers, until the next 'access'
#
# Who may connect (pg_hba.conf), and nothing else:
#   - the administrator 'postgres', from inside this container
#   - COVE's own containers, over Docker's internal network of this installation, with a password
#   - each machine in nodes/machines: one /32 line, TLS only, password only, one login and one database
set -euo pipefail
nodes=/run/cove/nodes; out=/var/run/postgresql/cove   # $out is in memory and belongs to this container's user

own_networks() { # the networks of this container, except the one with the way out, where the other machines come in
  local iface destination gateway mask door=""
  while read -r iface destination gateway _ _ _ _ mask _; do
    [ "$destination$mask" != 0000000000000000 ] || door="$iface"
  done < <(tail -n +2 /proc/net/route)
  # Without it, the two could not be told apart, and a machine that was not invited might count as a container of COVE.
  [ -n "$door" ] || { echo "dbshare: cannot tell the internal network from the one other machines use" >&2; return 1; }
  while read -r iface destination gateway _ _ _ _ mask _; do
    if [ "$iface" = "$door" ] || [ "$gateway" != 00000000 ]; then continue; fi
    echo "$(dotted "$destination")/$(length "$mask")"
  done < <(tail -n +2 /proc/net/route)
}
dotted() { printf '%d.%d.%d.%d' "0x${1:6:2}" "0x${1:4:2}" "0x${1:2:2}" "0x${1:0:2}"; }   # the kernel writes the last byte first
length() { local n=$((16#$1)) ones=0; while [ "$n" -gt 0 ]; do ones=$((ones + (n & 1))); n=$((n >> 1)); done; echo "$ones"; }
machines() { sed -n 's/^\([0-9][0-9.]*\) .*/\1/p' "$nodes/machines"; }

rules() {
  local own address
  own="$(own_networks)"; [ -n "$own" ] || { echo "dbshare: no internal network found" >&2; return 1; }
  echo "local all postgres peer"
  echo "host all all 127.0.0.1/32 scram-sha-256"
  while read -r address; do echo "host all all $address scram-sha-256"; done <<< "$own"
  [ "${1:-}" != --only-own ] || return 0
  for address in $(machines); do echo "hostssl cove cove_service $address/32 scram-sha-256"; done
}
write_rules() { rules "${1:-}" > "$out/hba.new"; mv "$out/hba.new" "$out/hba"; }
sql() { psql -X -q -A -t -v ON_ERROR_STOP=1 -U postgres -d postgres "$@"; }

case "${1:-}" in
  start)
    shift; umask 077; mkdir -p "$out"
    # PostgreSQL takes a key only from a file that nobody else can read.
    cat /run/secrets/database_tls_key > "$out/key"; cat "$nodes/database.crt" > "$out/crt"
    write_rules
    exec docker-entrypoint.sh "$@" -c "hba_file=$out/hba" -c ssl=on -c "ssl_cert_file=$out/crt" -c "ssl_key_file=$out/key" \
      -c ssl_min_protocol_version=TLSv1.3 -c "max_connections=${COVE_DB_MAX_CONNECTIONS:-400}" ;;
  access)
    umask 077; write_rules "${2:-}"
    [ "$(sql -c "SELECT count(*) FROM pg_hba_file_rules WHERE error IS NOT NULL")" = 0 ] || { echo "dbshare: PostgreSQL does not accept the new rules" >&2; exit 1; }
    sql -c 'SELECT pg_reload_conf()' >/dev/null
    sleep 1   # the server reads the rules a moment later; a machine that is cut off before that would come right back
    allowed=""; [ "${2:-}" = --only-own ] || allowed="$(machines | paste -sd, -)"
    own="$(own_networks | paste -sd, -)"
    sql -v "allowed={$allowed}" -v "own={$own}" >/dev/null <<'SQL'
SELECT pg_terminate_backend(pid) FROM pg_stat_activity
  WHERE client_addr IS NOT NULL AND client_addr <> '127.0.0.1' AND client_addr <> ALL (:'allowed'::inet[]) AND NOT client_addr <<= ANY (:'own'::inet[]);
SQL
    ;;
  *) echo "dbshare: start or access" >&2; exit 64 ;;
esac
