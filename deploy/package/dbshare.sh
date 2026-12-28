#!/bin/bash
# Runs inside the package's PostgreSQL when it serves several machines (compose.several.yaml).
#
#   dbshare.sh start postgres ...     writes who may connect, then starts PostgreSQL with TLS
#   dbshare.sh access                 writes it again and applies it at once; machines that lost their place are cut off
# and, when a second machine holds a copy (compose.pair.yaml; the other one of the two is COVE_DB_PEER):
#   dbshare.sh copy | copy replace    takes a copy of the main database, for a container that runs nothing else
#   dbshare.sh role | peer | report   what this database is, what the other one is, and how far a copy is behind
#   dbshare.sh closes                 for a running main database: why it would stay closed after a restart, or nothing
#   dbshare.sh watched | healthy      whether the watcher runs, and with it whether the database answers
#   dbshare.sh noticed                when and how this one noticed that the other one took over
#   dbshare.sh promote | open | forget | drop-kept      for ./cove
#
# Who may connect (pg_hba.conf), and nothing else:
#   - the administrator 'postgres', from inside this container
#   - COVE's own containers, over Docker's internal network of this installation, with a password: COVE's logins to its
#     database, and those that dbsetup.sh needs to the database 'postgres'
#   - each machine in the table cove_machines: one /32 line, TLS only, password only, one login and one database
#   - the other machine with a database: one more /32 line, for the login that may replicate
# The table is in the database, so the copy has it too, and lets the same machines in when it takes over.
#
# Two databases that both accept writes would be the worst outcome. Each take-over gives the new main database a higher
# timeline number (PostgreSQL's own). So the one with the lower number is the old one, and it closes:
#   - before it starts, a main database asks the other machine. If that one took over, it stays closed. If there is no
#     answer although the other one held a copy, nobody can know, so it also stays closed until there is one, or until a
#     person says so (./cove db open), for this one start.
#   - while it runs, it asks every 5 seconds, and shuts down when the other one took over.
#   - the other one took over also when it let this one in before and now has no line for it: only a main database can take
#     a machine out (./cove node remove).
#   - what it noticed once stays on the disk, whatever the other machine answers later, until there is a new copy here.
# The files in $keep that remember this:
#   followed    the other machine held a copy, so it could take over
#   answered    this database could ask it, and it answered as the copy
#   taken-over  it took over: time | how that was noticed
set -euo pipefail
nodes=/run/cove/nodes; out=/var/run/postgresql/cove   # $out is in memory and belongs to this container's user
keep=/var/lib/postgresql/cove                         # next to the database's own folder, which is $PGDATA
slot=cove_standby
peer="${COVE_DB_PEER:-}"
conninfo="host=$peer port=${COVE_DB_LISTEN_PORT:-5432} user=cove_replica sslmode=verify-full sslrootcert=$nodes/ca.crt passfile=$out/passfile connect_timeout=5"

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

rules() {
  local own address
  own="$(own_networks)"; [ -n "$own" ] || { echo "dbshare: no internal network found" >&2; return 1; }
  echo "local all postgres peer"
  echo "host all all 127.0.0.1/32 scram-sha-256"
  while read -r address; do
    echo "host cove cove_service,cove_migrator $address scram-sha-256"
    echo "host postgres postgres,cove_replica $address scram-sha-256"
  done <<< "$own"
  # The list as it was last read from the table. At the start of the container there is no server to ask yet.
  while read -r address; do echo "hostssl cove cove_service $address/32 scram-sha-256"; done < <(cat "$keep/machines" 2>/dev/null)
  [ -z "$peer" ] || echo "hostssl replication cove_replica $peer/32 scram-sha-256"
}
write_rules() { rules > "$out/hba.new" && mv "$out/hba.new" "$out/hba"; }
sql() { psql -X -q -A -t -v ON_ERROR_STOP=1 -U postgres -d postgres "$@"; }
list() { sql -c 'SELECT host(address) FROM cove_machines ORDER BY address'; }

apply() { # file with the list of machines : takes it and lets exactly these in, now. If that fails, the list and the rules are as before.
  local allowed own
  cp "$out/hba" "$out/hba.old"; cp "$keep/machines" "$keep/machines.old" 2>/dev/null || : > "$keep/machines.old"
  cat "$1" > "$keep/machines"
  if ! write_rules || [ "$(sql -c "SELECT count(*) FROM pg_hba_file_rules WHERE error IS NOT NULL")" != 0 ]; then
    mv "$out/hba.old" "$out/hba"; mv "$keep/machines.old" "$keep/machines"
    echo "dbshare: PostgreSQL does not accept the new rules. The present ones stay." >&2; return 1
  fi
  sql -c 'SELECT pg_reload_conf()' >/dev/null
  sleep 1   # the server reads the rules a moment later; a machine that is cut off before that would come right back
  allowed="$({ cat "$keep/machines"; [ -z "$peer" ] || echo "$peer"; } | paste -sd, -)"
  own="$(own_networks | paste -sd, -)"
  sql -v "allowed={$allowed}" -v "own={$own}" >/dev/null <<'SQL'
SELECT pg_terminate_backend(pid) FROM pg_stat_activity
  WHERE client_addr IS NOT NULL AND client_addr <> '127.0.0.1' AND client_addr <> ALL (:'allowed'::inet[]) AND NOT client_addr <<= ANY (:'own'::inet[]);
SQL
}

prepare() {
  umask 077; mkdir -p "$out" "$keep"
  # PostgreSQL takes a key, and psql a password file, only when nobody else can read it.
  cat /run/secrets/database_tls_key > "$out/key"; cat "$nodes/database.crt" > "$out/crt"
  printf '*:*:*:cove_replica:%s\n' "$(cat /run/secrets/cove_replica_password)" > "$out/passfile"
}

control() { pg_controldata "$PGDATA" 2>/dev/null | sed -n "s/^$1: *//p"; }
ask_peer() { # -> main TIMELINE, standby TIMELINE, busy (starting or stopping), shut-out (no line for this address), refused, other (not a copy of this one), or silent
  local said id mine timeline
  if said="$(timeout 8 psql -X -A -t -w -d "$conninfo replication=true" -c IDENTIFY_SYSTEM -c 'SHOW in_hot_standby' 2>&1)"; then
    IFS='|' read -r id timeline _ <<< "$said"
    mine="$(control 'Database system identifier')" || mine=""   # no database here yet
    if [ -n "$mine" ] && [ "$mine" != "$id" ]; then echo other
    elif [ "$(tail -1 <<< "$said")" = on ]; then echo "standby $timeline"; else echo "main $timeline"; fi
  else
    case "$said" in
      *"starting up"*|*"shutting down"*|*"not yet accepting"*|*"not accepting connections"*) echo busy ;;
      # It showed this installation's certificate before it said this.
      *"no pg_hba.conf entry"*) echo shut-out ;;
      *FATAL*|*"certificate verify failed"*|*"does not match host name"*) echo refused ;;
      *) echo silent ;;
    esac
  fi
}
own_timeline() { local file; file="$(sql -c 'SELECT pg_walfile_name(pg_current_wal_lsn())')" && [ -n "$file" ] && echo $((16#${file:0:8})); }

mark() { # how : remembers that the other machine took over
  [ ! -f "$keep/taken-over" ] || return 0
  echo "$(date -u '+%Y-%m-%d %H:%M:%S')|$1" > "$keep/taken-over.new"; mv "$keep/taken-over.new" "$keep/taken-over"; sync
}
unmark() { rm -f "$keep/followed" "$keep/answered" "$keep/taken-over"; }
watched() { local at; at="$(stat -c %Y "$out/beat" 2>/dev/null)" && [ $(($(date +%s) - at)) -le 30 ]; }

stays_closed() { # -> why the database must not start, or nothing
  local other own
  [ -n "$peer" ] || return 0
  if [ ! -s "$PGDATA/PG_VERSION" ]; then echo empty; return; fi
  if [ -f "$PGDATA/standby.signal" ]; then unmark; return; fi   # a copy accepts no writes, whatever the other one is
  if [ -f "$keep/taken-over" ]; then echo taken-over; return; fi
  other="$(ask_peer)"
  case "$other" in
    main\ *)
      own="$(control "Latest checkpoint's TimeLineID")"
      if [ "${other#main }" -gt "$own" ]; then mark "timeline ${other#main }"; echo taken-over; fi ;;
    standby\ *) : > "$keep/answered" ;;
    # Without an earlier answer, the reason can be that this machine goes out by another address than the one it was given.
    shut-out) if [ -f "$keep/followed" ] && [ -f "$keep/answered" ]; then mark shut-out; echo taken-over; elif [ -f "$keep/followed" ]; then echo unsure; fi ;;
    *) if [ -f "$keep/followed" ]; then echo unsure; fi ;;
  esac
}
streams() { [ "$(sql -c "SELECT count(*) FROM pg_stat_replication WHERE application_name = '$slot' AND state = 'streaming'" 2>/dev/null)" = 1 ]; }
close_now() { # why
  echo "dbshare: $peer took over ($1). This database shuts down now."
  kill -INT 1; sleep 300   # Docker starts the container again, and it then stays closed
}
guard() { # next to the running server
  local other mine opened
  echo "$BASHPID" > "$out/guard.pid"
  while :; do
    : > "$out/beat"; sleep 5
    # A copy gets changes of the list with everything else, and has to let the same machines in.
    if list > "$out/list" 2>/dev/null && ! cmp -s "$out/list" "$keep/machines"; then apply "$out/list" || true; fi
    [ "$(sql -c 'SELECT pg_is_in_recovery()' 2>/dev/null)" = f ] || continue
    # From here on, the other machine could take over without this one knowing.
    if [ ! -f "$keep/followed" ] && streams; then : > "$keep/followed"; fi
    other="$(ask_peer)"; mine="$(own_timeline 2>/dev/null)" || continue
    sql -c "UPDATE cove_machines SET asked = '${other%% *}' WHERE address = '$peer' AND asked IS DISTINCT FROM '${other%% *}'" >/dev/null 2>&1 || true
    opened="$(cat "$out/opened" 2>/dev/null)" || opened=""
    case "$other" in
      main\ *) if [ "${other#main }" -gt "$mine" ]; then mark "timeline ${other#main }"; close_now "timeline ${other#main }, this one has $mine"; fi ;;
      standby\ *)
        : > "$keep/answered"
        # A person opened this one against the mark, and was right: the other one is a copy, and not from after a take-over.
        if [ "$opened" = over ] && [ "${other#standby }" -le "$mine" ]; then rm -f "$keep/taken-over"; fi ;;
      # Not when a person opened it knowing that, and not while the other one still receives every change from here.
      shut-out) if [ "$opened" != over ] && [ -f "$keep/followed" ] && [ -f "$keep/answered" ] && ! streams; then mark shut-out; close_now "it took this machine out"; fi ;;
    esac
  done
}

case "${1:-}" in
  start)
    shift; prepare; write_rules
    rm -f "$out/opened" "$out/beat"
    trap 'exit 0' INT TERM; told=""
    while why="$(stays_closed)"; [ -n "$why" ]; do
      if [ -f "$out/opened" ] && [ "$why" != empty ]; then echo "dbshare: a person opened this database for this start, although it would stay closed ($why)."; break; fi
      echo "$why" > "$out/closed"
      if [ "$why" != "$told" ]; then
        case "$why" in
          taken-over) echo "dbshare: $peer took over. This database stays closed. Make it the standby: ./cove db rejoin" ;;
          unsure) echo "dbshare: $peer held a copy and does not answer, so it may have taken over. This database stays closed until it answers. See ./cove db status" ;;
          empty) echo "dbshare: there is no database here yet. Copy it from $peer: ./cove db rejoin" ;;
        esac
        told="$why"
      fi
      sleep 5 & wait $! || true
    done
    trap - INT TERM; rm -f "$out/closed"
    options=(-c "hba_file=$out/hba" -c ssl=on -c "ssl_cert_file=$out/crt" -c "ssl_key_file=$out/key" -c ssl_min_protocol_version=TLSv1.3
      -c "max_connections=${COVE_DB_MAX_CONNECTIONS:-400}"
      # A connection takes a place before the rules are asked. One that never signs in gives it back after this time, not after 60 s.
      -c authentication_timeout=10s)
    if [ -n "$peer" ]; then
      # Both machines get the same settings. PostgreSQL uses the 'primary_' ones only while this is a copy.
      options+=(-c "primary_conninfo=$conninfo application_name=$slot" -c "primary_slot_name=$slot" -c "max_slot_wal_keep_size=${COVE_DB_STANDBY_KEEP:-8GB}")
      # Whatever ends the watcher, it starts again. If this loop ends too, 'healthy' and ./cove db status say so.
      while :; do (guard) || true; echo "dbshare: the watcher ended and starts again"; sleep 1; done &
    fi
    exec docker-entrypoint.sh "$@" "${options[@]}" ;;
  access)
    umask 077; list > "$out/list.new"; apply "$out/list.new" ;;
  copy)
    prepare
    if [ "${2:-}" != replace ] && [ -s "$PGDATA/PG_VERSION" ]; then
      [ -f "$PGDATA/standby.signal" ] || { echo "dbshare: a database of its own is here already" >&2; exit 1; }
      echo "the copy is here already"; exit 0
    fi
    other="$(ask_peer)"; [[ "$other" == main\ * ]] || { echo "dbshare: there is no main database at $peer to copy ($other)" >&2; exit 1; }
    slot_away() { timeout 70 psql -X -q -w -d "$conninfo replication=true" -c "DROP_REPLICATION_SLOT $slot WAIT" >/dev/null 2>&1 || true; }
    rm -rf "$PGDATA.new"; mkdir -p "$(dirname "$PGDATA")"; slot_away
    # The slot makes the main database keep what this copy has not received yet, from the first moment on.
    if ! pg_basebackup -w -d "$conninfo" -D "$PGDATA.new" -X stream -C -S "$slot" -c fast; then rm -rf "$PGDATA.new"; slot_away; exit 1; fi
    # Without this file it would open as a second main database. So it is on the disk before the copy gets its place.
    : > "$PGDATA.new/standby.signal"; sync
    if [ -e "$PGDATA" ]; then kept="$PGDATA.kept-$(date -u +%Y%m%dT%H%M%SZ)"; mv "$PGDATA" "$kept"; fi
    mv "$PGDATA.new" "$PGDATA"; unmark
    sync; echo "copied $(du -sh "$PGDATA" | cut -f1) from $peer" ;;
  role)   # main, standby, starting, or closed and why
    if [ -f "$out/closed" ]; then echo "closed $(cat "$out/closed")"
    else case "$(sql -c 'SELECT pg_is_in_recovery()' 2>/dev/null || true)" in t) echo standby ;; f) echo main ;; *) echo starting ;; esac; fi ;;
  peer) prepare; ask_peer ;;
  report) # for a main database and for a copy: connected (yes or no) | bytes behind | seconds behind | time of the last change here | what is left of the slot
    sql -F '|' <<SQL
SELECT CASE WHEN pg_is_in_recovery() THEN
  (SELECT concat_ws('|', CASE WHEN r.status = 'streaming' THEN 'yes' ELSE 'no' END,
    greatest(0, pg_wal_lsn_diff(r.latest_end_lsn, pg_last_wal_replay_lsn()))::bigint,
    CASE WHEN pg_last_wal_receive_lsn() <= pg_last_wal_replay_lsn() THEN 0 ELSE coalesce(extract(epoch FROM now() - pg_last_xact_replay_timestamp()), 0) END::bigint,
    coalesce(to_char(pg_last_xact_replay_timestamp() AT TIME ZONE 'UTC', 'YYYY-MM-DD HH24:MI:SS'), 'unknown'), '-')
    FROM (SELECT 1) one LEFT JOIN pg_stat_wal_receiver r ON true)
ELSE
  (SELECT concat_ws('|', CASE WHEN r.pid IS NULL THEN 'no' ELSE 'yes' END,
    coalesce(greatest(0, pg_wal_lsn_diff(pg_current_wal_lsn(), coalesce(r.replay_lsn, s.restart_lsn))), 0)::bigint,
    coalesce(CASE WHEN r.pid IS NULL THEN extract(epoch FROM now() - s.inactive_since) ELSE extract(epoch FROM r.replay_lag) END, 0)::bigint, '-', coalesce(s.wal_status, 'none'))
    FROM (SELECT 1) one LEFT JOIN pg_stat_replication r ON r.application_name = '$slot' LEFT JOIN pg_replication_slots s ON s.slot_name = '$slot' LIMIT 1)
END
SQL
    ;;
  closes) stays_closed ;;
  watched) watched ;;
  healthy) pg_isready -q -h 127.0.0.1 -U postgres -d postgres && watched ;;
  noticed) cat "$keep/taken-over" ;;
  promote)
    unmark   # nobody holds a copy of this one yet
    [ "$(sql -c 'SELECT pg_promote(true, 60)')" = t ] || { echo "dbshare: PostgreSQL did not finish the take-over within 60 seconds" >&2; exit 1; } ;;
  open) # for this start only: the next one asks again
    if [ -f "$keep/taken-over" ]; then echo over; else echo once; fi > "$out/opened" ;;
  forget) # the other machine leaves
    unmark
    sql -c "SELECT pg_drop_replication_slot(slot_name) FROM pg_replication_slots WHERE slot_name = '$slot'" >/dev/null ;;
  kept) for f in "$PGDATA".kept-*; do [ ! -e "$f" ] || du -sh "$f"; done ;;
  drop-kept) rm -rf "$PGDATA".kept-* "$PGDATA.new" ;;
  *) echo "dbshare: unknown command '${1:-}'" >&2; exit 64 ;;
esac
