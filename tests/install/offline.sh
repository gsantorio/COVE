#!/usr/bin/env bash
# Installs a COVE offline package on a machine that has no network at all, and checks that it works.
#
#   tests/install/offline.sh <package.tar> [--mode sample|install] [--https] [--docker 29|25|...] [--memory 2g] [--keep]
#
# The "machine" is a Docker-in-Docker container started with '--network none': it has its own Docker daemon and no
# route to anything, so an image that is not in the package cannot be fetched. The package is unpacked inside it and
# installed with an answers file, exactly as INSTALL.md says. Then the script checks that COVE answers, goes through the
# first launch (mode install), runs the installer a second time, checks that it refuses a folder of 0.1.0, takes a
# backup, removes everything, installs again, and restores the backup into the fresh installation.
# --https installs for other computers, with the certificate the installer makes, and then has another one chosen in the
# console, which has to come back with the backup. --memory gives the test machine that
# much memory and no swap.
# Needs Docker with permission to run privileged containers, and the internet once, to build the test machine's image.
set -euo pipefail
usage="usage: tests/install/offline.sh <package.tar> [--mode sample|install] [--https] [--docker VERSION] [--memory SIZE] [--keep]"
package="${1:-}"; [ -f "$package" ] || { echo "$usage" >&2; exit 64; }
shift; mode=install; https=0; docker_version=29; keep=0; limit=()
while [ $# -gt 0 ]; do
  case "$1" in --mode) mode="$2"; shift 2 ;; --https) https=1; shift ;; --docker) docker_version="$2"; shift 2 ;; --memory) limit=(--memory "$2" --memory-swap "$2"); shift 2 ;; --keep) keep=1; shift ;; *) echo "$usage" >&2; exit 64 ;; esac
done
# shellcheck source=tests/install/lib.sh
source "$(dirname "$0")/lib.sh"
package="$(readlink -f "$package")"; name="${COVE_TEST_PREFIX:-cove-install-test}-$mode-$docker_version"
inside() { docker exec -i "$name" "$@"; }
where() { inside "$@"; }
cleanup() {
  [ "$keep" = 1 ] && { echo "kept: docker exec -it $name bash   (remove with: docker rm -fv $name)"; return; }
  docker rm -fv "$name" >/dev/null 2>&1 || true
}
trap cleanup EXIT

echo "== a machine with Docker $docker_version and no network"
machine "$name" "$docker_version" "${limit[@]}" -v "$package:/media/$(basename "$package"):ro"
DIR=/opt/cove; health=http://127.0.0.1:8080
if [ "$https" = 1 ]; then BASE=https://cove.example.test:8443; CURL=(--cacert /opt/cove/secrets/tls_certificate --resolve cove.example.test:8443:127.0.0.1)
else BASE=http://127.0.0.1:8080; fi

echo "== unpack and install ($mode)"
inside sh -c "mkdir -p /srv && tar -xf /media/*.tar -C /srv"
dir="$(inside sh -c 'ls -d /srv/cove-*')"
{
  echo "MODE=$mode"
  [ "$https" = 0 ] || printf 'HOST_NAME=cove.example.test\nPORT=8443\n'
} | inside sh -c 'cat > /root/answers.env'
start=$(date +%s)
if out="$(inside "$dir/install.sh" --config /root/answers.env 2>&1)"; then ok "install.sh finished in $(( $(date +%s) - start )) s"; else bad "install.sh failed"; tail -30 <<<"$out"; fi
sed 's/^\( *Setup code \).*/\1(not shown)/; s/^/     /' <<<"$out"
code="$(setup_code "$out")"

echo "== checks"
[ "$(inside curl -s -o /dev/null -w '%{http_code}' $health/health/ready)" = 200 ] && ok "COVE answers on 127.0.0.1:8080" || bad "COVE does not answer"
inside /opt/cove/cove status >/dev/null 2>&1 && ok "cove status" || bad "cove status"
if [ "$mode" = install ]; then
  code_stays_on_the_screen "$code"
  first_launch "$code" required true
  same "there is no built-in account" 404 "$(inside curl -s -o /dev/null -w '%{http_code}' $health/auth/demo/users)"
  password_works "after setup"
  call GET /api/v1/instance/sites; site="$(field '.items[0].code')"; [ -n "$site" ] && [ "$site" != null ] && ok "the first site exists ($site)" || bad "no site after setup: $STATUS"
else
  site=west
  forget; call GET /auth/demo/users; call POST /auth/demo/login '{"user":"demo:ana.west"}'; same "a sample account signs in" 200 "$STATUS"
  grep -q 'demo:ana.west' <<<"$(inside curl -s $health/auth/demo/users)" && ok "the sample accounts exist" || bad "the sample accounts are missing"
  inside grep -q "Discovery coverage" /opt/cove/install.log && ok "the sample data was loaded through the pipeline" || { bad "the sample data did not load"; inside tail -5 /opt/cove/install.log; }
fi
inside cp "$JAR" /root/session-before
if [ "$https" = 1 ]; then
  same "COVE answers over HTTPS with its own certificate, under its name" 200 "$(inside curl -s -o /dev/null -w '%{http_code}' "${CURL[@]}" $BASE/health/ready)"
  inside openssl x509 -in /opt/cove/secrets/tls_certificate -noout -text | grep 'ASN1 OID: prime256v1' >/dev/null && ok "the certificate has an ECDSA P-256 key" || bad "unexpected key in the certificate"
  same "the plain port is for this machine only" 127.0.0.1:8080 "$(inside sh -c 'cd /opt/cove && docker compose port api 8080')"
else same "COVE is on 127.0.0.1 only" 127.0.0.1:8080 "$(inside sh -c 'cd /opt/cove && docker compose port api 8080')"; fi
inside sh -c 'docker image ls --format "{{.Repository}}:{{.Tag}}" | sort | tr "\n" " "' | grep -qE "^cove/app:[^ ]+ cove/postgres:[^ ]+ $" && ok "only the package's two images are on the machine" || bad "unexpected images"
[ "$(inside stat -c %a /opt/cove/secrets)" = 700 ] && [ "$(inside stat -c %a /opt/cove/.env)" = 600 ] && ok "secrets folder and settings are closed to other accounts" || bad "file modes are wrong"
[ -z "$(inside sh -c 'cd /opt/cove && docker compose port db 5432 2>/dev/null' | grep -v ':0$')" ] && ok "the database is on no port of the machine" || bad "the database is published"
leaks=0; for s in postgres_password cove_db_password cove_migrator_password; do
  inside sh -c "cd /opt/cove && docker compose logs --no-color 2>&1 | grep -qF \"\$(cat secrets/$s)\"" && leaks=1; done
[ "$leaks" = 0 ] && ok "no database password in any log" || bad "a database password is in a log"
out="$(inside /opt/cove/cove requeue --site "$site" --queue import 2>&1)" || true; grep -q "no such job was set aside in this site" <<<"$out" && ok "cove requeue reaches the queue" || bad "cove requeue: $out"
! { cat <<<"$out"; inside cat /opt/cove/install.log; inside sh -c 'cd /opt/cove && docker compose logs --no-color'; } 2>&1 | grep "Cannot load library" >/dev/null && ok "no missing library is reported" || bad "a missing library is reported"
inside docker stats --no-stream --format '     {{.Name}} {{.MemUsage}}'
echo "     $(inside sh -c 'du -scm /var/lib/docker /var/lib/containerd 2>/dev/null | tail -1 | cut -f1') MB on disk for images, containers and data"

echo "== run the installer again (the update path)"
if inside "$dir/install.sh" --skip-verify </dev/null >/dev/null 2>&1 && [ "$(inside curl -s -o /dev/null -w '%{http_code}' $health/health/ready)" = 200 ]; then ok "second run keeps the settings and COVE answers"; else bad "second run"; fi
inside sh -c 'diff <(grep -v "^#" /opt/cove/.env) <(grep -v "^#" /opt/cove/.env.previous)' >/dev/null && ok "settings unchanged by the second run" || bad "settings changed"

echo "== a folder of 0.1.0 is refused"
inside sh -c 'mkdir -p /opt/old && printf "COMPOSE_PROJECT_NAME=old\nCOVE_VERSION=0.1.0\nCOVE_MODE=empty\nCOVE_SQL_IMAGE=cove/sql-server:2022\nMSSQL_PID=Developer\n" > /opt/old/.env && docker volume create old_cove-sql >/dev/null'
before="$(inside md5sum /opt/old/.env)"
if out="$(inside "$dir/install.sh" --skip-verify --dir /opt/old </dev/null 2>&1)"; then bad "a 0.1.0 folder was accepted"
elif grep -q "keeps its data in SQL Server" <<<"$out" && [ "$(inside md5sum /opt/old/.env)" = "$before" ] && [ "$(inside sh -c 'ls -A /opt/old')" = .env ] && inside docker volume inspect old_cove-sql >/dev/null; then ok "the installer stops, says why, and changes nothing"
else bad "refused, but not as expected: $(tail -3 <<<"$out")"; fi
inside sh -c 'docker volume rm old_cove-sql >/dev/null; rm -rf /opt/old'

# When the first site was made: another installation cannot have the same moment. An empty one has no other record yet.
born() { inside sh -c "cd /opt/cove && docker compose exec -T db psql -X -U postgres -d cove -Atc 'SELECT min(\"CreatedAt\") FROM \"Sites\"'"; }
served() { inside sh -c "openssl s_client -connect 127.0.0.1:8443 -servername cove.example.test </dev/null 2>/dev/null | openssl x509 -noout -fingerprint -sha256"; }
answers_with() { for _ in $(seq 1 20); do [ "$(served)" = "$1" ] && return 0; sleep 1; done; return 1; }   # every replica takes a change within seconds
says() { inside /opt/cove/cove status 2>&1 | grep '^Certificate:' || true; }
if [ "$https" = 1 ]; then
  echo "== a certificate chosen in the console"
  same "cove status describes the installer's" "Certificate: 364 days left (self-signed, from the installer's file)." "$(says)"
  installers="$(served)"; tls=/api/v1/instance/server-certificate
  call POST $tls/requests '{"names":["cove.example.test"],"keyType":"ecdsa-p256","organization":"Example Ltd"}'; same "COVE makes a certificate request" 201 "$STATUS"
  field .requestPem | inside sh -c 'cd /root && cat > r.csr && printf "extendedKeyUsage=serverAuth\nsubjectAltName=DNS:cove.example.test\n" > r.ext &&
    openssl req -x509 -newkey ec -pkeyopt ec_paramgen_curve:P-256 -nodes -days 90 -subj "/CN=Test authority" -addext keyUsage=critical,keyCertSign -keyout ca.key -out ca.crt 2>/dev/null &&
    openssl x509 -req -in r.csr -CA ca.crt -CAkey ca.key -CAcreateserial -days 20 -extfile r.ext -out r.crt 2>/dev/null && cat r.crt ca.crt > r.pem'
  call POST $tls/certificates "$(inside cat /root/r.pem | jq -Rsc '{ certificatePem: . }')"; same "COVE takes the signed certificate" 201 "$STATUS"
  call PUT $tls/assignment "$(jq -nc --arg id "$(field .stored.id)" '{ certificateId: $id }')"; same "and it is chosen" 200 "$STATUS"
  chosen="$(inside openssl x509 -in /root/r.crt -noout -fingerprint -sha256)"; answers_with "$chosen" && ok "COVE answers with it" || bad "COVE answers with another certificate"
  CURL=(--cacert /root/ca.crt --resolve cove.example.test:8443:127.0.0.1)   # from here on only this authority is trusted
  says | grep -qE '^Certificate: only (19|20) days left \(chosen in the console\)\. Replace it' && ok "cove status says that it ends soon, and what to do" || bad "cove status: $(says)"
  out="$(inside "$dir/install.sh" --skip-verify </dev/null 2>&1 || true)"; grep -q "chosen in the console, not the installer's file" <<<"$out" && ok "the installer says that the console's certificate wins" || bad "the installer does not say which certificate is used"
fi

echo "== backup, then remove"
first="$(born)"
inside sh -c 'openssl ecparam -name secp384r1 -genkey -noout -out /root/backup-key.pem 2>/dev/null && openssl pkey -in /root/backup-key.pem -pubout -out /root/backup-key.pub'
if out="$(inside /opt/cove/cove backup --out /root/backup-1 --key /root/backup-key.pem 2>&1)" && grep -q '^backup: ok' <<<"$out"; then ok "cove backup"; else bad "cove backup: $(tail -4 <<<"$out")"; fi
inside test -e /root/backup-1 && ! grep -q WARNING <<<"$out" && ok "the backup and its marker are written, without a warning" || bad "the backup gave a warning: $(grep WARNING <<<"$out")"
echo delete | inside /opt/cove/cove uninstall --delete-data >/dev/null 2>&1
[ -z "$(inside sh -c 'docker ps -aq; docker volume ls -q')" ] && ! inside test -e /opt/cove && ok "uninstall --delete-data leaves no container, volume or folder" || bad "uninstall left something"

echo "== restore the backup into a fresh installation"
if inside "$dir/install.sh" --skip-verify --config /root/answers.env >/dev/null 2>&1; then ok "installed again"; else bad "the second installation failed"; fi
[ -n "$first" ] && [ "$(born)" != "$first" ] && ok "the fresh installation does not hold the old records" || bad "cannot tell the two installations apart"
if out="$(inside /opt/cove/cove restore --in /root/backup-1 --public-key /root/backup-key.pub --yes 2>&1)" && grep -q '^restore: ok' <<<"$out"; then ok "cove restore, and the loaded copy matched the signed manifest"; else bad "cove restore: $(tail -4 <<<"$out")"; fi
same "the old records are back" "$first" "$(born)"
[ "$(inside curl -s -o /dev/null -w '%{http_code}' $health/health/ready)" = 200 ] && ok "COVE answers after the restore" || bad "COVE does not answer after the restore"
inside cp /root/session-before "$JAR"; call GET /auth/session; same "a session from before the backup goes on: the key ring came back" 200 "$STATUS"
[ "$mode" != install ] || password_works "after the restore"
if [ "$https" = 1 ]; then
  answers_with "$chosen" && ok "COVE answers with the chosen certificate again: its key came back and could be opened" || bad "after the restore COVE answers with another certificate"
  [ "$installers" != "$(inside openssl x509 -in /opt/cove/secrets/tls_certificate -noout -fingerprint -sha256)" ] && ok "the new installation had made another one" || bad "the two installations have the same certificate"
  rc=0; inside /opt/cove/cove tls-reset >/dev/null 2>&1 || rc=$?; same "cove tls-reset" 0 "$rc"
  answers_with "$(inside openssl x509 -in /opt/cove/secrets/tls_certificate -noout -fingerprint -sha256)" && ok "COVE answers with the installer's certificate" || bad "cove tls-reset changed nothing"
  rc=0; out="$(inside /opt/cove/cove tls-reset 2>&1 >/dev/null)" || rc=$?; same "a second time there is nothing to do, and it says so" "3 1" "$rc $(grep -c 'no certificate is assigned' <<<"$out")"
  rc=0; inside /opt/cove/cove tls-reset --now >/dev/null 2>&1 || rc=$?; same "it takes no options" 64 "$rc"
fi
# Signing in and taking a job from the queue use two functions of the database that work only with their owner's rights.
if [ "$mode" = sample ]; then inside /opt/cove/cove sample-data >/dev/null 2>&1 && ok "sign-in, imports and reports work in the restored installation" || bad "the sample data does not load after the restore"; fi

echo
if [ "$fails" = 0 ]; then echo "offline install: ok ($mode, Docker $docker_version)"; else echo "offline install: $fails failure(s)"; exit 1; fi
