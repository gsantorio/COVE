#!/usr/bin/env bash
# Installs a COVE offline package on machines of which two hold a database, and lets each take over from the other.
#
#   tests/install/standby.sh <package.tar> [--newer <package.tar>] [--docker 29|25|...] [--only pair|holder|faults] [--keep]
#
# The machines are simulated on one host: see machines.sh and the head of cluster.sh, also for what that does not prove.
#   pair     A is the first of several, C joins, B joins with the standby and runs COVE too. A is lost, B takes over; A
#            comes back and stays closed, then follows; the planned switch back; two main databases that could not see
#            each other; a main machine that freezes; both machines restart; backup, restore and invitation on whichever holds the main database; an update
#   holder   B holds the standby and does not run COVE; it is away for too long and needs a new copy; it takes over, and
#            the commands work there
#   faults   two machines, and what can go wrong between them: a port open one way only, a watcher that dies, an update and
#            an uninstall while the other one is off, an old main database that was taken out or whose successor is off
# --newer: the package for the update, made by newer-package.sh. It has a later version and one more change of the database.
# Without it, the same programs are installed under the next version's names, and nothing shows how versions that differ behave.
# At most three machines run at once. Needs what cluster.sh needs. COVE_TEST_PREFIX as there.
set -euo pipefail
usage="usage: tests/install/standby.sh <package.tar> [--newer <package.tar>] [--docker VERSION] [--only pair|holder|faults] [--keep]"
package="${1:-}"; [ -f "$package" ] || { echo "$usage" >&2; exit 64; }
shift; docker_version=29; keep=0; only=""; newer=""
while [ $# -gt 0 ]; do
  case "$1" in --newer) newer="$(readlink -f "$2")"; shift 2 ;; --docker) docker_version="$2"; shift 2 ;; --only) only="$2"; shift 2 ;; --keep) keep=1; shift ;; *) echo "$usage" >&2; exit 64 ;; esac
done
case "$only" in ""|pair|holder|faults) ;; *) echo "$usage" >&2; exit 64 ;; esac
here="$(cd "$(dirname "$0")" && pwd)"
# shellcheck source=tests/install/lib.sh
source "$here/lib.sh"
package="$(readlink -f "$package")"; prefix="${COVE_TEST_PREFIX:-cove-install-test}-standby"
# shellcheck disable=SC2034 # read by machines.sh
subnet=10.213.78
# shellcheck source=tests/install/machines.sh
source "$here/machines.sh"

cove() { local to="$1"; shift; at "$to" $DIR/cove "$@" 2>&1; }   # address command... : answers on standard input
role() { cove "$1" db role </dev/null; }
closed_as_loser() { [[ "$(role "$1")" == "closed taken-over" ]] && echo closed || role "$1"; }
follows() { cove "$1" db status </dev/null | grep 'follows' >/dev/null; [ "${PIPESTATUS[1]}" = 0 ] && echo yes || echo no; }
does() { # what, words its output must hold, address, command... : succeeds and says that
  local what="$1" words="$2" out rc=0; shift 2; out="$(cove "$@" </dev/null)" || rc=$?
  if [ "$rc" = 0 ] && grep -q "$words" <<<"$out"; then ok "$what"; else bad "$what: exit $rc, $(tail -3 <<<"$out")"; fi
}
refuses() { # the same, for a command that must not work
  local what="$1" words="$2" out rc=0; shift 2; out="$(cove "$@" </dev/null)" || rc=$?
  if [ "$rc" != 0 ] && grep -q "$words" <<<"$out"; then ok "$what"; else bad "$what: exit $rc, $(tail -3 <<<"$out")"; fi
}
take_over() { # address, options...
  local to="$1" out; shift
  out="$(echo promote | cove "$to" db promote "$@")" && grep -q 'now holds the main database' <<<"$out" && ok "cove db promote on $(name_of "$to" | tail -c 2 | tr '[:lower:]' '[:upper:]')" || bad "promote: $(tail -4 <<<"$out")"
}
lose() { docker kill "$(name_of "$1")" >/dev/null; }   # as if someone pulled the plug
back() { # address : its Docker starts what ran before, as after a restart of the machine
  docker start "$(name_of "$1")" >/dev/null
  # The image that plays the machine sometimes stops while it starts again ("sed: write error"), which no real machine does.
  for _ in $(seq 60); do
    ! at "$1" docker info >/dev/null 2>&1 || return 0
    [ "$(docker inspect -f '{{.State.Running}}' "$(name_of "$1")")" = true ] || docker start "$(name_of "$1")" >/dev/null
    sleep 1
  done; bad "the machine $1 did not come back"
}
source_made() { # name : a small record written through COVE
  script "$SITE" "$1" <<<'cove_post "$1" /api/v1/connectors "{\"code\":\"$2\",\"name\":\"$2\",\"adapterKind\":\"cmdb.snapshot\",\"authoritative\":true,\"permittedEvidenceStates\":[\"installed\"]}" >/dev/null'
}
sources_at() { sql_at "$1" "SELECT count(*) FROM \"SourceInstances\" WHERE \"Code\" = '$2'" 2>/dev/null || true; }
mains() { local n=0 m; for m in "$A" "$B"; do [ "$(role "$m")" != main ] || n=$((n + 1)); done; echo "$n"; }
hand_over() { # what 'cove node invite' printed, its file on that machine, from, to : both arrive as /root/new.join and /root/code
  at "$3" cat "$2" | at "$4" sh -c 'umask 077; cat > /root/new.join'; code_of "$1" | at "$4" sh -c 'umask 077; cat > /root/code'
}
invite() { # from, to, options... -> OUT ; leaves the file and its code on the new machine
  local from="$1" to="$2"; shift 2
  at "$from" rm -f /root/out.join
  OUT="$(cove "$from" node invite --address "$to" --out /root/out.join "$@" </dev/null)" || { bad "node invite for $to: $(tail -3 <<<"$OUT")"; return 0; }
  hand_over "$OUT" /root/out.join "$from" "$to"
}
join_now() { install_at "$1" --skip-verify --join /root/new.join <<<"JOIN_CODE_FILE=/root/code${2:+$'\n'$2}"; }
first_machine() {
  start_machine "$A"; install_at "$A" <<<$'MODE=install\nMACHINES=several\nHOST_NAME=cove.example.test'
  same "A is installed as the first of several" 0 "$RC"; [ "$RC" = 0 ] || { shown; exit 1; }
  trust "$A"; ask "$A"; first_launch "$(setup_code "$OUT")" required true; password_works "on A"; site_code
}

pair() {
  echo "== A is the first machine, C joins and runs COVE, B joins with the standby"
  first_machine
  local report digest; report="$(report_made)" || bad "no report"; digest="$(report_digest "$report")"
  start_machine "$C"; invite "$A" "$C"; join_now "$C"; same "C joins" 0 "$RC"; [ "$RC" = 0 ] || shown
  refuses "without a standby, there is nothing to promote" "no standby database" "$A" db promote
  does "and db status says so" "There is no standby" "$A" db status
  start_machine "$B"
  watch_ps "$A"; invite "$A" "$B" --standby; unwatch_ps "$A"
  local code secret; code="$(code_of "$OUT")"
  sed "s/$code/(not shown)/; s/^/     /" <<<"$OUT"
  grep -q "$C" <<<"$OUT" && grep -q "cove db hosts $A,$B" <<<"$OUT" && ok "it names the machine that has to learn about the standby" || bad "C is not named"
  does "cove db hosts on C" "" "$C" db hosts "$A,$B"
  becomes "C is ready with both addresses" 60 200 ready_at "$C"
  becomes "so is A, after its database restarted" 60 200 ready_at "$A"
  same "a standby that never joined does not keep A's database closed" main "$(at "$A" sh -c "cd $DIR && docker compose restart db" >/dev/null 2>&1; cove "$A" db role 60 </dev/null)"
  watch_ps "$B"; watch_ps "$A"; join_now "$B"; unwatch_ps "$B"; unwatch_ps "$A"
  shown; same "B joins" 0 "$RC"; [ "$RC" = 0 ] || return 0
  hidden "$A" "the code on A" "$code"; hidden "$B" "the code on B" "$code"
  for secret in postgres_password cove_migrator_password cove_db_password cove_replica_password; do
    for m in "$A" "$B"; do hidden "$m" "$secret on $(name_of "$m" | tail -c 2)" "$(at "$A" cat $DIR/secrets/$secret)"; done
  done
  same "no password is in the database's own settings" 0 "$(at "$B" sh -c "cd $DIR && docker compose exec -T db sh -c 'cat \$PGDATA/postgresql.auto.conf \$PGDATA/postgresql.conf'" | grep -c "$(at "$A" cat $DIR/secrets/cove_replica_password)" || true)"
  same "the authority's key is closed to others on B" 600 "$(at "$B" stat -c %a $DIR/secrets/ca_key)"
  same "B runs the API, the database and the worker, and no update" "api db worker" "$(at "$B" sh -c 'cd /opt/cove && docker compose ps -a --format "{{.Service}}"' | sort | paste -sd' ' -)"
  same "all three are ready" "200 200 200" "$(ready_at "$A") $(ready_at "$B") $(ready_at "$C")"
  same "all three answer with one certificate" 1 "$(for m in "$A" "$B" "$C"; do served "$m"; done | sort -u | grep -c Fingerprint)"
  same "A holds the main database, B the standby" "main standby" "$(role "$A") $(role "$B")"
  becomes "B follows, says A" 30 yes follows "$A"; becomes "B follows, says B" 30 yes follows "$B"
  cove "$A" db status </dev/null | sed 's/^/     A: /'; cove "$B" db status </dev/null | sed 's/^/     B: /'; cove "$A" node list </dev/null | sed 's/^/     /'
  same "both name the same main database" 2 "$({ cove "$A" db status; cove "$B" db status; } </dev/null | grep -c "^Main database  *$A.*It accepts changes" || true)"
  ask "$C"; call GET /auth/session; same "the session is valid on C" 200 "$STATUS"
  versions() { cove "$A" node list </dev/null | awk '$1 ~ /^[0-9]/ { print $3, $4 }' | sort -u; }
  becomes "node list shows the version of each, and that its API and worker run" 90 "$(at "$A" cat /srv/cove/VERSION) api,worker" versions
  source_made through-c || bad "a record through C"; becomes "a record written through C is on the standby" 10 1 sources_at "$B" through-c

  echo "== what the standby's login and line allow"
  for who in "cove_replica cove" "cove_replica postgres" "postgres postgres" "cove_migrator cove"; do
    # shellcheck disable=SC2086 # two words
    psql_from "$B" "$A" require $who | grep -q "no pg_hba.conf entry" && ok "B may not even try ${who% *} on database ${who#* }" || bad "B as $who: $(psql_from "$B" "$A" require $who)"
  done
  copy_from() { at "$1" sh -c 'docker run --rm --entrypoint psql -e PGPASSWORD=none "$(sed -n s/^COVE_DB_IMAGE=//p /srv/cove/images.env)" -X -d "host='"$A"' user=cove_replica sslmode='"$2"' replication=true connect_timeout=5" -c IDENTIFY_SYSTEM 2>&1' </dev/null || true; }
  copy_from "$C" require | grep -q 'no pg_hba.conf entry for replication' && ok "C may not copy the database" || bad "C: $(copy_from "$C" require)"
  copy_from "$B" disable | grep -q 'no pg_hba.conf entry for replication' && ok "nor may B without TLS" || bad "B without TLS: $(copy_from "$B" disable)"
  same "that login is no superuser and can read no table" "f f f" "$(sql "SELECT rolsuper, has_database_privilege('cove_replica', 'cove', 'CONNECT'), has_table_privilege('cove_replica', '\"SourceInstances\"', 'SELECT') FROM pg_roles WHERE rolname = 'cove_replica'" | tr '|' ' ')"
  refuses "promote is refused while A answers" "still answers" "$B" db promote
  for c in "backup --out /root/x --key /root/x" "node list" "node invite --address $C" setup-code "restore --in /root/x --public-key /root/x"; do
    # shellcheck disable=SC2086 # several words
    refuses "cove ${c%% -*} on B says where to run it" "Run it on $A" "$B" $c
  done

  echo "== A is lost"
  # Requests are made from B from now on, with the same cookies.
  at "$A" tar -C / -cf - root/certificates.pem "${JAR#/}" | at "$B" tar -C / -xf -
  lose "$A"
  where() { at "$B" "$@"; }
  ask "$C"
  becomes "C is not ready" 60 503 ready_at "$C"; becomes "B is not ready" 60 503 ready_at "$B"
  cove "$B" db status </dev/null | sed 's/^/     B: /' || true
  same "nothing took over by itself" standby "$(role "$B")"
  out="$(echo yes | cove "$B" db promote)" && bad "another word than promote went on" || { grep -q "nothing was changed" <<<"$out" && ok "another word than promote changes nothing" || bad "promote with another word: $out"; }
  same "still the standby" standby "$(role "$B")"
  local start=$SECONDS; take_over "$B"
  becomes "B is ready" 60 200 ready_at "$B"; becomes "C is ready" 60 200 ready_at "$C"; echo "     $((SECONDS - start)) s from the command to both ready"
  same "the main database is on B" main "$(role "$B")"
  call GET /auth/session; same "the session from before goes on, on C" 200 "$STATUS"
  same "the report from before downloads from C" "$digest" "$(report_digest "$report")"
  same "the record from before is there" 1 "$(sources_at "$B" through-c)"
  out="$(import_made after-loss 2>&1)" && ok "an upload to C is read and processed" || bad "import after the take-over: $out"
  refuses "db status on B says that there is no standby yet" "does not follow this one yet" "$B" db status
  at "$B" sh -c "cd $DIR && docker compose restart db" >/dev/null 2>&1; same "B's database opens after a restart, although A does not answer" main "$(cove "$B" db role 60 </dev/null)"

  echo "== A comes back as it was"
  back "$A"
  becomes "A's database stays closed" 90 closed closed_as_loser "$A"
  at "$A" sh -c "cd $DIR && docker compose logs db 2>&1" | grep "$B took over. This database stays closed" >/dev/null && ok "its log says why" || bad "the log does not say why"
  does "cove start on A says so, and what to do" "db rejoin" "$A" start
  same "one main database" 1 "$(mains)"
  becomes "COVE on A answers, with B's database" 60 200 ready_at "$A"
  ask "$A"; source_made through-a || bad "a record through A"; same "what is written through A is on B" 1 "$(sources_at "$B" through-a)"
  refuses "db status on A" "closed" "$A" db status
  does "cove db rejoin on A" "now the standby of $B" "$A" db rejoin
  becomes "A follows, says B" 30 yes follows "$B"; becomes "A follows, says A" 30 yes follows "$A"
  does "again it changes nothing" "follows $B already" "$A" db rejoin
  ask "$C"; source_made after-rejoin || bad "a record through C"; becomes "a record written through C reaches A" 10 1 sources_at "$A" after-rejoin
  same "the old database is kept aside" 1 "$(at "$A" sh -c "cd $DIR && docker compose exec -T db sh -c 'ls -d /var/lib/postgresql/18/docker.kept-*'" | wc -l)"
  out="$(echo yes | cove "$A" db delete-old)" && bad "delete-old with another word went on" || { grep -q "nothing was changed" <<<"$out" && ok "db delete-old asks, and another word changes nothing" || bad "delete-old: $out"; }
  same "it is still there" 1 "$(at "$A" sh -c "cd $DIR && docker compose exec -T db sh -c 'ls -d /var/lib/postgresql/18/docker.kept-*'" | wc -l)"
  out="$(echo delete | cove "$A" db delete-old)" && grep -q "is deleted" <<<"$out" && ok "its word deletes it" || bad "delete-old: $out"
  same "then it is gone" 0 "$(at "$A" sh -c "cd $DIR && docker compose exec -T db sh -c 'ls -d /var/lib/postgresql/18/docker.kept-* 2>/dev/null'" | wc -l)"
  refuses "rejoin on the main machine is refused" "holds the main database" "$B" db rejoin

  echo "== with the main database on B: invite, backup, restore"
  does "node remove on B shuts C out" "no longer accepts" "$B" node remove --address "$C"
  becomes "C is not ready" 60 503 ready_at "$C"
  becomes "and A's copy of the list does not hold it either" 15 0 list_on_a "$C"
  invite "$B" "$C"; join_now "$C"; same "C joins again with a file made on B" 0 "$RC"; [ "$RC" = 0 ] || shown
  becomes "C is ready" 60 200 ready_at "$C"; same "and knows both databases" "$(at "$B" sed -n 's/^COVE_DB_HOSTS=//p' $DIR/.env)" "$(at "$C" sed -n 's/^COVE_DB_HOSTS=//p' $DIR/.env)"
  becomes "A lets it in too, for later" 15 1 list_on_a "$C"
  at "$B" sh -c 'openssl ecparam -name secp384r1 -genkey -noout -out /root/backup-key.pem 2>/dev/null && openssl pkey -in /root/backup-key.pem -pubout -out /root/backup-key.pub'
  does "cove backup on B" "^backup: ok" "$B" backup --out /root/backup-1 --key /root/backup-key.pem
  source_made after-backup || bad "a record after the backup"
  cove "$A" compose stop api worker >/dev/null </dev/null; cove "$C" stop >/dev/null </dev/null
  does "cove restore on B, with A following" "^restore: ok" "$B" restore --in /root/backup-1 --public-key /root/backup-key.pub --yes
  cove "$A" start >/dev/null </dev/null; cove "$C" start >/dev/null </dev/null
  becomes "A still follows" 60 yes follows "$B"
  becomes "A has the restored records" 30 "0 1" both_at "$A" after-backup after-rejoin
  becomes "C is ready on the restored database" 60 200 ready_at "$C"; same "the report is there" "$digest" "$(report_digest "$report")"

  echo "== the planned switch back to A, as in the guide"
  becomes "step 1: the standby follows" 30 yes follows "$B"
  source_made last-moment || bad "a record right before"
  cove "$B" stop >/dev/null </dev/null && ok "step 2: cove stop on B" || bad "cove stop on B"
  take_over "$A"
  at "$B" tar -C / -cf - "${JAR#/}" | at "$A" tar -C / -xf -   # A's own /tmp was in memory
  where() { at "$A" "$@"; }; ask "$C"
  becomes "C is ready" 60 200 ready_at "$C"; same "nothing is lost: the last record is there" 1 "$(sources_at "$A" last-moment)"
  same "COVE does not start B's old database as the main one" "closed taken-over" "$(cove "$B" start >/dev/null </dev/null; cove "$B" db role 60 </dev/null)"
  does "step 4: cove db rejoin on B" "now the standby of $A" "$B" db rejoin
  becomes "all three are ready" 60 "200 200 200" ready_all
  becomes "B follows" 30 yes follows "$A"
  call GET /auth/session; same "the session goes on" 200 "$STATUS"

  echo "== the two are cut off from each other, and someone promotes B while A runs"
  docker network disconnect "$prefix" "$(name_of "$B")"
  take_over "$B"
  same "now both accept changes, which nothing on them can prevent" 2 "$(mains)"
  docker network connect --ip "$B" "$prefix" "$(name_of "$B")"
  becomes "once they see each other, A closes" 40 closed closed_as_loser "$A"
  same "one main database, on B" "1 main" "$(mains) $(role "$B")"
  does "A follows after rejoin" "now the standby of $B" "$A" db rejoin

  echo "== the main machine freezes: connections to it hang instead of failing"
  becomes "A follows" 30 yes follows "$B"; source_made before-freeze || bad "a record before"; sleep 2
  docker pause "$(name_of "$B")" >/dev/null
  start=$SECONDS; take_over "$A"
  becomes "C is ready with A's database" 60 200 ready_at "$C"; becomes "so is A" 60 200 ready_at "$A"; echo "     $((SECONDS - start)) s from the command to both ready"
  source_made during-freeze && ok "people can work" || bad "a record during the freeze"
  docker unpause "$(name_of "$B")" >/dev/null
  becomes "B wakes up and closes" 30 closed closed_as_loser "$B"
  same "one main database, with both records" "1 1 1" "$(mains) $(both_at "$A" before-freeze during-freeze)"
  does "B follows after rejoin" "now the standby of $A" "$B" db rejoin
  cove "$A" stop >/dev/null </dev/null; take_over "$B"; does "and the two change places again" "now the standby of $B" "$A" db rejoin

  echo "== both machines lose their power, and the one with the main database comes back first"
  becomes "A follows" 30 yes follows "$B"; sleep 6
  lose "$A"; lose "$B"; back "$B"
  becomes "B's database waits, because A could have taken over" 60 "closed unsure" role "$B"
  back "$A"
  becomes "it opens by itself when A answers as the standby" 60 main role "$B"
  becomes "and A follows" 60 yes follows "$B"
  lose "$A"; at "$B" sh -c "cd $DIR && docker compose restart db" >/dev/null 2>&1
  becomes "without A it waits again after a restart" 60 "closed unsure" role "$B"
  out="$(echo open | cove "$B" db open)" && grep -q 'is open again' <<<"$out" && ok "cove db open, when a person knows better" || bad "db open: $(tail -3 <<<"$out")"
  back "$A"; becomes "A follows again by itself" 90 yes follows "$B"
  becomes "all three are ready" 90 "200 200 200" ready_all

  echo "== C was broken into: a new database password, with a standby"
  for f in ca_key cove_replica_password; do
    at "$B" mv $DIR/secrets/$f /root/kept; RC=0; OUT="$(at "$B" /srv/cove/install.sh --skip-verify </dev/null 2>&1)" || RC=$?
    [ "$RC" != 0 ] && grep -q "Take the standby out first" <<<"$OUT" && ok "without secrets/$f the installer stops, because the standby needs the same one" || bad "without $f: $RC $(tail -2 <<<"$OUT")"
    at "$B" mv /root/kept $DIR/secrets/$f
  done
  does "node remove for C" "no longer accepts" "$B" node remove --address "$C"
  at "$B" rm $DIR/secrets/cove_db_password; RC=0; OUT="$(at "$B" /srv/cove/install.sh --skip-verify </dev/null 2>&1)" || RC=$?
  same "B makes a new password" 0 "$RC"; [ "$RC" = 0 ] || shown
  same "and still holds the main database" main "$(role "$B")"; becomes "A follows it, as before" 60 yes follows "$B"
  invite "$B" "$A" --standby; join_now "$A"; same "A takes the new password from a new join file" 0 "$RC"; [ "$RC" = 0 ] || shown
  invite "$B" "$C"; join_now "$C"; same "and C, set up again" 0 "$RC"; [ "$RC" = 0 ] || shown
  becomes "all three are ready again" 90 "200 200 200" ready_all; becomes "and A follows still" 60 yes follows "$B"

  echo "== a newer package"
  newer() { # address : the same programs under the next version's names, so every container is made again
    if [ -n "$newer" ]; then at "$1" sh -c 'mkdir /srv/n && tar -xf /media/newer.tar -C /srv/n && mv /srv/n/cove-* /srv/newer'; return; fi
    at "$1" sh -c 'cp -r /srv/cove /srv/newer && cd /srv/newer && echo 0.9.99 > VERSION && . ./images.env && docker tag "$COVE_APP_IMAGE" cove/app:0.9.99 && docker tag "$COVE_DB_IMAGE" cove/postgres:next &&
      docker save cove/app:0.9.99 | gzip -1 > images/cove-app.tar.gz && docker save cove/postgres:next | gzip -1 > images/postgres.tar.gz && printf "COVE_APP_IMAGE=cove/app:0.9.99\nCOVE_DB_IMAGE=cove/postgres:next\n" > images.env'
  }
  update() { RC=0; OUT="$(at "$1" /srv/newer/install.sh --skip-verify </dev/null 2>&1)" || RC=$?; }
  for m in "$A" "$B" "$C"; do newer "$m"; done
  [ -n "$newer" ] || at "$A" sh -c "cp /srv/newer/migrations/cove-idempotent.sql /root/m.sql; echo \"'29991231235959_Later'\" >> /srv/newer/migrations/cove-idempotent.sql"
  update "$A"; [ "$RC" != 0 ] && grep -q "Update the machine with the main database ($B)" <<<"$OUT" && ok "the standby first: the installer says where to start" || bad "update of the standby first: $RC $(tail -2 <<<"$OUT")"
  [ -n "$newer" ] || at "$A" cp /root/m.sql /srv/newer/migrations/cove-idempotent.sql
  ask "$B"; password_works "on B, before the update"   # the session from before went when the machine lost its power
  update "$B"; same "the update where the main database is" 0 "$RC"; [ "$RC" = 0 ] || shown
  if [ -n "$newer" ]; then
    becomes "the updated machine is ready, and the others are not, so a balancer leaves them out" 30 "503 200 503" ready_all
    reason="$(where curl -sk "https://$C/health/ready" | jq -r .reason)" || reason=""
    grep -q "older than the database" <<<"$reason" && ok "C says why" || bad "C's reason: '$reason'"
    same "the standby goes on following" yes "$(follows "$B")"
    ask "$B"; call GET /auth/session; same "people go on with their session on B" 200 "$STATUS"; ask "$C"
  fi
  for m in "$A" "$C"; do update "$m"; same "the update on $m" 0 "$RC"; [ "$RC" = 0 ] || shown; done
  same "every machine has the new version" "0.9.99 0.9.99 0.9.99" "$(for m in "$A" "$B" "$C"; do at "$m" sed -n 's/^COVE_VERSION=//p' $DIR/.env; done | paste -sd' ' -)"
  same "the databases run from the package's image" "$(at "$A" sed -n 's/^COVE_DB_IMAGE=//p' /srv/newer/images.env | sed 'p' | paste -sd' ' -)" "$(for m in "$A" "$B"; do at "$m" sh -c "cd $DIR && docker inspect -f '{{.Config.Image}}' \$(docker compose ps -q db)"; done | paste -sd' ' -)"
  same "the settings are what they were" "0 0 0" "$(for m in "$A" "$B" "$C"; do at "$m" sh -c "diff $DIR/.env $DIR/.env.previous" | grep '^[<>]' | grep -vcE '#|COVE_VERSION|_IMAGE' || true; done | paste -sd' ' -)"
  becomes "all three are ready" 90 "200 200 200" ready_all; becomes "the standby follows" 60 yes follows "$B"

  echo "== the standby leaves"
  does "node remove on B for A says what C has to know" "cove db hosts $B$" "$B" node remove --address "$A"
  becomes "A is not ready any more" 60 503 ready_at "$A"; does "B is alone" "There is no standby" "$B" db status
  at "$B" sh -c "cd $DIR && docker compose restart db" >/dev/null 2>&1; same "its database opens after a restart" main "$(cove "$B" db role 60 </dev/null)"
  same "and keeps nothing for a standby" 0 "$(sql_at "$B" 'SELECT count(*) FROM pg_replication_slots')"
  out="$(echo remove | cove "$A" uninstall)" && ! at "$A" test -e $DIR && ok "uninstall on A" || bad "uninstall on A: $out"
  where() { at "$C" "$@"; }; becomes "C goes on with B" 60 200 ready_at "$C"
  docker rm -fv "$(name_of "$A")" "$(name_of "$B")" "$(name_of "$C")" >/dev/null
}
list_on_a() { at "$A" sh -c "cd $DIR && docker compose exec -T db cat /var/run/postgresql/cove/hba" 2>/dev/null | grep -c "cove_service $1/32" || true; }
both_at() { echo "$(sources_at "$1" "$2") $(sources_at "$1" "$3")"; }
ready_all() { echo "$(ready_at "$A") $(ready_at "$B") $(ready_at "$C")"; }

holder() {
  echo "== B holds the standby and does not run COVE"
  where() { at "$A" "$@"; }
  first_machine; start_machine "$B"
  RC=0; at "$A" sh -c "cd $DIR && mv secrets/ca_key /root/ && ./cove node invite --address $B --standby --out /root/no.join; s=\$?; mv /root/ca_key secrets/; exit \$s" >/dev/null 2>&1 </dev/null || RC=$?
  same "an invitation for a standby that fails leaves no standby in the settings" "1 0" "$RC $(at "$A" grep -c '^COVE_DB_PEER=..*' $DIR/.env || true)"
  becomes "and COVE answers" 60 200 ready_at "$A"
  invite "$A" "$B"; install_at "$B" --skip-verify --join /root/new.join <<<$'JOIN_CODE_FILE=/root/code\nTHIS_MACHINE=standby'
  [ "$RC" != 0 ] && grep -q -- "--standby" <<<"$OUT" && ok "an ordinary join file does not give a machine the database" || bad "standby with an ordinary file: $RC"
  join_now "$B"; same "B joins and runs COVE only" "0 api worker" "$RC $(at "$B" sh -c 'cd /opt/cove && docker compose ps -a --format "{{.Service}}"' | sort | paste -sd' ' -)"
  invite "$A" "$B" --standby; join_now "$B" THIS_MACHINE=standby; shown; same "a machine that runs COVE can become the standby" 0 "$RC"; [ "$RC" = 0 ] || return 0
  same "it runs the database only" db "$(at "$B" sh -c 'cd /opt/cove && docker compose ps -a --format "{{.Service}}"' | sort | paste -sd' ' -)"
  becomes "it follows" 30 yes follows "$A"; does "cove status on B" "follows" "$B" status
  echo "== the standby is away for more changes than the main database keeps"
  at "$A" sh -c "cd $DIR && echo COVE_DB_STANDBY_KEEP=32MB >> .env && ./cove start" >/dev/null 2>&1
  at "$B" sh -c "cd $DIR && docker compose stop db" >/dev/null 2>&1; becomes "A misses it" 30 no follows "$A"
  sql 'CREATE TABLE filler AS SELECT md5(i::text) FROM generate_series(1, 3000000) i' >/dev/null; sql CHECKPOINT >/dev/null; sql 'DROP TABLE filler' >/dev/null
  refuses "db status on A says that it needs a new copy" "it needs a new copy. On $B: ./cove db rejoin" "$A" db status
  # As if the machine had stopped in the middle of an earlier copy: a folder that could open as a main database, not in its place yet.
  at "$B" sh -c "cd $DIR && docker compose run --rm -T --no-deps --entrypoint /bin/bash db -c 'mv \$PGDATA \$PGDATA.new && rm \$PGDATA.new/standby.signal'" >/dev/null 2>&1 </dev/null
  cove "$B" start >/dev/null </dev/null; same "an unfinished copy does not open" "closed empty" "$(cove "$B" db role 30 </dev/null)"
  does "cove db rejoin on B" "now the standby of $A" "$B" db rejoin
  becomes "it follows again" 30 yes follows "$A"
  report="$(report_made)" || bad "no report"; digest="$(report_digest "$report")"; sleep 6
  at "$A" sh -c "cd $DIR && docker compose kill db" >/dev/null 2>&1
  take_over "$B"
  becomes "COVE on A goes on with B's database" 60 200 ready_at "$A"
  call GET /auth/session; same "with the open session" 200 "$STATUS"; same "and the report" "$digest" "$(report_digest "$report")"
  at "$B" sh -c 'openssl ecparam -name secp384r1 -genkey -noout -out /root/backup-key.pem 2>/dev/null'
  does "cove backup on B" "^backup: ok" "$B" backup --out /root/backup-1 --key /root/backup-key.pem
  rc=0; cove "$B" setup-code </dev/null >/dev/null || rc=$?; same "cove setup-code works on B (COVE is set up already)" 3 "$rc"
  refuses "cove restore on B says what it needs" "THIS_MACHINE=both" "$B" restore --in /root/backup-1 --public-key /root/backup-key.pem
  install_at "$B" --skip-verify --reconfigure <<<$'MODE=install\nTHIS_MACHINE=both'; same "install.sh --reconfigure lets B run COVE too" 0 "$RC"; [ "$RC" = 0 ] || shown
  becomes "B is ready" 60 200 ready_at "$B"; same "and still holds the main database" main "$(role "$B")"
  docker rm -fv "$(name_of "$A")" "$(name_of "$B")" >/dev/null
}

faults() {
  echo "== the main machine cannot ask the standby"
  where() { at "$A" "$@"; }
  local out before rc
  healthy_pair() { cove "$A" db status </dev/null >/dev/null && cove "$B" db status </dev/null >/dev/null && echo yes || echo no; }
  in_db() { local m="$1"; shift; at "$m" sh -c "cd $DIR && docker compose exec -T $*" 2>&1 </dev/null; }
  port() { at "$B" iptables "$1" DOCKER-USER -s "$A" -p tcp -m conntrack --ctdir ORIGINAL --ctorigdstport 5432 -j DROP; }   # -I or -D, on B
  cut() { at "$B" iptables "$1" DOCKER-USER -s "$A" -j DROP; at "$B" iptables "$1" DOCKER-USER -d "$A" -j DROP; }   # -I or -D: all between the two databases
  restart_db() { at "$1" sh -c "cd $DIR && docker compose restart db" >/dev/null 2>&1; }
  stop_db() { at "$1" sh -c "cd $DIR && docker compose stop db" >/dev/null 2>&1; }
  first_machine; start_machine "$B"
  invite "$A" "$B" --standby; port -I; join_now "$B"
  [ "$RC" != 0 ] && grep -q "Port 5432 must be open in both directions" <<<"$OUT" && ok "the join of the standby ends with an error that says why" || { bad "the join with a closed port: $RC"; shown; }
  same "the standby follows all the same" yes "$(follows "$A")"
  refuses "db status on A says it" "$A cannot ask $B: no answer. Port 5432 must be open in both directions" "$A" db status
  refuses "and on B" "$A cannot ask this machine" "$B" db status
  # B now expects A from another address. That it refuses A is no take-over, because it never let A in.
  in_db "$B" -e COVE_DB_PEER=192.0.2.99 db bash /run/cove/dbshare.sh access >/dev/null || bad "another list on B"
  port -D; sleep 15
  refuses "db status on A when A comes from another address" "does not accept the address" "$A" db status
  same "A's database stays open" main "$(role "$A")"
  in_db "$B" db bash /run/cove/dbshare.sh access >/dev/null || bad "the right list on B"
  becomes "with both directions open, db status is good on both" 60 yes healthy_pair
  same "A is ready" 200 "$(ready_at "$A")"
  # The lines of the guide, as cron runs them.
  where sh -c "sed -n 's/^\*\/5 \* \* \* \* root //p' /srv/cove/docs/operations/several-machines.md > /root/cron.sh"
  same "the lines that the guide's command for cron says now" 0 "$(where sh /root/cron.sh 2>/dev/null | wc -l)"

  echo "== the watcher dies"
  watcher() { in_db "$A" db cat /var/run/postgresql/cove/guard.pid; }
  health() { at "$A" sh -c "cd $DIR && docker inspect -f '{{.State.Health.Status}}' \$(docker compose ps -q db)"; }
  before="$(watcher)"; in_db "$A" db bash -c "'kill -9 $before'" >/dev/null
  another() { local now; now="$(watcher)"; [ -n "$now" ] && [ "$now" != "$before" ] && echo yes || echo no; }
  becomes "a killed watcher starts again" 30 yes another; becomes "and db status is good" 60 yes healthy_pair
  in_db "$A" db bash -c "'g=\$(cat /var/run/postgresql/cove/guard.pid); p=\$(cut -d\" \" -f4 /proc/\$g/stat); kill -9 \$p \$g'" >/dev/null
  becomes "without it, the container is unhealthy" 90 unhealthy health
  refuses "and db status fails" "watcher that notices a take-over does NOT run" "$A" db status
  where sh /root/cron.sh 2>/dev/null | grep -q "does NOT run" && ok "the line for cron then says it" || bad "the line for cron says nothing"
  restart_db "$A"; becomes "a restart of the database brings it back" 60 yes healthy_pair; becomes "and the container is healthy" 60 healthy health

  echo "== the standby is off, and the main machine is updated or restarts"
  stop_db "$B"
  before="$(at "$A" sh -c "cd $DIR && md5sum .env cove dbshare.sh; docker compose ps -q db")"
  RC=0; OUT="$(at "$A" /srv/cove/install.sh --skip-verify </dev/null 2>&1)" || RC=$?
  [ "$RC" != 0 ] && grep -q "the standby on $B does not answer.*Nothing was changed" <<<"$OUT" && ok "the update on A is refused, with the reason" || { bad "the update without the standby: $RC"; shown; }
  same "nothing was changed" "$before" "$(at "$A" sh -c "cd $DIR && md5sum .env cove dbshare.sh; docker compose ps -q db")"; same "and COVE answers" 200 "$(ready_at "$A")"
  stop_db "$A"
  RC=0; OUT="$(at "$A" /srv/cove/install.sh --skip-verify </dev/null 2>&1)" || RC=$?
  [ "$RC" != 0 ] && grep -q "waits for the standby on $B, which does not answer.*Nothing was changed" <<<"$OUT" && ok "with A's database stopped it is refused too, and says that A waits for the standby" || { bad "the update with both databases stopped: $RC"; shown; }
  restart_db "$A"; becomes "after a restart A waits" 60 "closed unsure" role "$A"
  out="$(echo open | cove "$A" db open)" && grep -q "for this once" <<<"$out" && ok "db open opens it for this once" || bad "db open: $(tail -3 <<<"$out")"
  restart_db "$A"; becomes "after the next restart it waits again" 60 "closed unsure" role "$A"
  at "$B" $DIR/cove start >/dev/null 2>&1 </dev/null; becomes "and opens when the standby answers" 60 main role "$A"; becomes "both are good" 90 yes healthy_pair

  echo "== uninstall on the standby while the main database is off"
  stop_db "$A"
  out="$(echo remove | cove "$B" uninstall)" && bad "uninstall went on" || { grep -q "may hold the only copy" <<<"$out" && ok "it refuses, and says that this may be the only copy" || bad "uninstall: $(tail -3 <<<"$out")"; }
  same "the copy is still there" standby "$(role "$B")"
  at "$A" $DIR/cove start >/dev/null 2>&1 </dev/null; becomes "both are good again" 90 yes healthy_pair

  echo "== A is cut off, B takes over, and someone takes A out"
  cut -I
  take_over "$B"
  does "node remove on B for A" "no longer accepts $A" "$B" node remove --address "$A"
  same "both accept changes for now" 2 "$(mains)"
  cut -D
  becomes "once A sees that it was taken out, it closes" 90 closed closed_as_loser "$A"; same "one main database, on B" "1 main" "$(mains) $(role "$B")"
  refuses "db status on A says so, and what to do" "also took this machine out.*node invite --address $A --standby" "$A" db status
  restart_db "$A"; becomes "it stays closed after a restart" 30 "closed taken-over" role "$A"

  echo "== the new main database is off as well"
  stop_db "$B"; sleep 12; restart_db "$A"; sleep 12
  same "A still knows that B took over" "closed taken-over" "$(role "$A")"
  out="$(cove "$A" db status </dev/null)" || true
  grep -q "$B took over.*Noticed here at 20" <<<"$out" && ! grep -q "db open" <<<"$out" && ok "db status says so with the time, and does not name db open" || bad "db status on A: $out"
  out="$(echo open | cove "$A" db open)" && bad "db open went on with the ordinary word" || { grep -q "goes back to the records from before" <<<"$out" && ok "db open says what it means, and refuses the ordinary word" || bad "db open: $out"; }
  same "it is closed as before" "closed taken-over" "$(role "$A")"
  out="$(echo go back | cove "$A" db open)" && same "with its own words it opens" main "$(role "$A")" || bad "db open with its words: $(tail -3 <<<"$out")"
  at "$A" sh -c "cd $DIR && docker compose logs db 2>&1" | grep "a person opened this database for this start" >/dev/null && ok "the database's log says that a person did it" || bad "nothing in the log"
  restart_db "$A"; becomes "that too holds for one start" 30 "closed taken-over" role "$A"
  at "$B" $DIR/cove start >/dev/null 2>&1 </dev/null; becomes "B is main" 60 main role "$B"

  echo "== A becomes the standby after all"
  same "B keeps nothing for A" 0 "$(sql_at "$B" 'SELECT count(*) FROM pg_replication_slots')"
  invite "$B" "$A" --standby
  refuses "db open is refused while B answers as the main one" "answers as the main database" "$A" db open
  does "cove db rejoin on A" "now the standby of $B" "$A" db rejoin; becomes "both are good" 90 yes healthy_pair
  out="$(echo yes | cove "$A" db delete-old)" || true
  same "db delete-old with another word deletes nothing" 1 "$(in_db "$A" db sh -c "'ls -d /var/lib/postgresql/18/docker.kept-*'" | grep -c '^/var')"
  same "A remembers nothing of before" machines "$(in_db "$A" db ls /var/lib/postgresql/cove | grep -v machines.old)"

  echo "== node remove ends half-way, and runs again"
  at "$B" sh -c "cd $DIR && sed -i 's/:compose.pair.yaml//; s/^COVE_DB_PEER=.*/COVE_DB_PEER=/; s/^COVE_DB_HOSTS=.*/COVE_DB_HOSTS=$B/' .env && docker compose up -d --remove-orphans" >/dev/null 2>&1
  same "B's database runs without the other one" main "$(cove "$B" db role 60 </dev/null)"
  same "what it keeps for A is still there" 1 "$(sql_at "$B" 'SELECT count(*) FROM pg_replication_slots')"
  does "node remove again" "no longer accepts" "$B" node remove --address "$A"
  same "nothing is kept any more" 0 "$(sql_at "$B" 'SELECT count(*) FROM pg_replication_slots')"
  does "db delete-old also works without a standby" "No database was kept aside" "$B" db delete-old
  docker rm -fv "$(name_of "$A")" "$(name_of "$B")" >/dev/null
}

[ -n "$only" ] && [ "$only" != pair ] || pair
[ -n "$only" ] && [ "$only" != holder ] || holder
[ -n "$only" ] && [ "$only" != faults ] || faults

echo
if [ "$fails" = 0 ]; then echo "standby install: ok (${only:-pair, holder and faults}, Docker $docker_version)"; else echo "standby install: $fails failure(s)"; exit 1; fi
