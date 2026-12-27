#!/usr/bin/env bash
# Installs a COVE offline package with HTTPS and a throwaway identity provider, and signs in through it.
#
#   tests/install/production.sh <package.tar> [--settings-provider | --from-empty | --external-database | --update-from <0.2.0-package.tar>] [--keep]
#
# It runs on this machine's Docker (the provider needs a network), under the project name cove-idp-install and the
# ports 18080, 18443 and 19443 on 127.0.0.1. The provider is tests/install/idp/idp.sh.
# Without an option: install, then in a browser: the setup page, signing out and in with the password, adding the
# provider in the console, and signing in through it (console.mjs; SCREENSHOTS=<dir> keeps pictures). The other options take the provider from the answers file, as COVE 0.2.0 did, and end with the
# browser test (tests/install/idp/run.sh --installed):
#   --settings-provider  a fresh installation
#   --from-empty         installed without a provider, which --reconfigure then adds
#   --external-database  COVE uses a PostgreSQL that is not its own: a second container with TLS (cove-idp-postgres),
#                        prepared with the SQL of docs/operations/database.md
#   --update-from        0.2.0 installed with MODE=production, then updated in place with <package.tar>
set -euo pipefail
usage="usage: tests/install/production.sh <package.tar> [--settings-provider | --from-empty | --external-database | --update-from <0.2.0-package.tar>] [--keep]"
package="${1:-}"; [ -f "$package" ] || { echo "$usage" >&2; exit 64; }
shift; way=console; old=""; keep=0
while [ $# -gt 0 ]; do case "$1" in
  --settings-provider) way=settings; shift ;; --from-empty) way=empty; shift ;; --external-database) way=external; shift ;;
  --update-from) way=update; old="${2:-}"; [ -f "$old" ] || { echo "$usage" >&2; exit 64; }; old="$(readlink -f "$old")"; shift 2 ;;
  --keep) keep=1; shift ;; *) echo "$usage" >&2; exit 64 ;; esac; done
here="$(cd "$(dirname "$0")" && pwd)"; package="$(readlink -f "$package")"
# shellcheck source=tests/install/lib.sh
source "$here/lib.sh"
work="$(mktemp -d)"; DIR="$work/install"; dir="$DIR"
where() { "$@"; }
cleanup() {
  [ "$keep" = 1 ] && { echo "kept: $work (remove: tests/install/idp/idp.sh down $work/idp-work; echo delete | $dir/cove uninstall --delete-data; rm -rf $work)"; return; }
  "$here/idp/idp.sh" down "$work/idp-work" >/dev/null 2>&1 || true
  docker rm -fv cove-idp-postgres >/dev/null 2>&1 || true
  [ ! -x "$dir/cove" ] || echo delete | "$dir/cove" uninstall --delete-data >/dev/null 2>&1 || true
  rm -rf "$work" "$JAR"
}
trap cleanup EXIT

JAR="$work/cookies"
tar -xf "$package" -C "$work"; pkg="$(ls -d "$work"/cove-*)"
echo "== a throwaway identity provider"
"$here/idp/idp.sh" up "$work/idp-work" >/dev/null
value() { sed -n "s/^$1=//p" "$work/idp-work/idp.env" | head -1; }

common="PROJECT=cove-idp-install
INSTALL_DIR=$dir"
answers() { # with the provider from the answers file, or without
  cat <<ANSWERS
MODE=${1}
LISTEN=127.0.0.1
PORT=18443
HEALTH_PORT=18080
HOST_NAME=cove.example.test
TLS_CERTIFICATE=$(value COVE_TLS_CERT_FILE)
TLS_KEY=$(value COVE_TLS_KEY_FILE)
TRUSTED_CA_FILES=$(value IDP_CA_FILE)
$common
ANSWERS
}
provider_answers() {
  cat <<ANSWERS
OIDC_AUTHORITY=$(value IDP_AUTHORITY)
OIDC_CLIENT_ID=$(value IDP_CLIENT_ID)
OIDC_CLIENT_SECRET_FILE=$(value IDP_CLIENT_SECRET_FILE)
OIDC_AUDIENCE=$(value IDP_AUDIENCE)
SITE_CODE=hq
SITE_NAME=Head office
FIRST_ADMIN_GROUP=cove-admins
ANSWERS
}
BASE=https://cove.example.test:18443; CURL=(--cacert "$(value IDP_CA_FILE)" --resolve cove.example.test:18443:127.0.0.1)

if [ "$way" = console ]; then
  echo "== install"
  answers install > "$work/install.env"
  if out="$("$pkg/install.sh" --config "$work/install.env" 2>&1)"; then ok "install.sh finished"; else bad "install.sh failed"; tail -25 <<<"$out"; fi
  same "COVE answers over HTTPS, and its certificate is valid for its name" 200 "$(curl -s -o /dev/null -w '%{http_code}' "${CURL[@]}" "$BASE/health/ready")"
  echo "== first launch in a browser"
  code="$(setup_code "$out")"; code_stays_on_the_screen "$code"
  "$here/idp/idp.sh" attach "$work/idp-work" cove-idp-install_edge >/dev/null
  if COVE_URL="$BASE" SETUP_CODE="$code" ROOT_USER="$ADMIN" ROOT_PASSWORD="$ADMIN_PASSWORD" COVE_EXPECT_VERSION="$(cat "$pkg/VERSION")" node "$here/console.mjs" "$work/idp-work" ${SCREENSHOTS:+"$SCREENSHOTS"}; then ok "the browser test"; else bad "the browser test failed"; fi
  password_works "after the browser"
  call GET /api/v1/instance/providers; same "the client secret is saved" true "$(field '.items[] | select(.code == "keycloak") | .secretSet')"
  grep -qF "$(cat "$(value IDP_CONSOLE_SECRET_FILE)")" <<<"$BODY" && bad "COVE gives the client secret back" || ok "and does not come back"
  if out="$("$dir/cove" status 2>&1)"; then ok "cove status"; else bad "cove status: $(tail -2 <<<"$out")"; fi
  grep -q "through provider 'keycloak' works" <<<"$out" && ok "it names the provider added in the console" || bad "it does not name the provider"
  echo
  if [ "$fails" = 0 ]; then echo "production install: ok (provider added in COVE)"; else echo "production install: $fails failure(s)"; exit 1; fi
  exit
fi

extra=()
if [ "$way" = empty ]; then
  echo "== install without a provider first"
  answers install > "$work/first.env"
  "$pkg/install.sh" --config "$work/first.env" > "$work/first.out" 2>&1 && ok "installed" || { bad "the first install failed"; tail -20 "$work/first.out"; }
  extra=(--reconfigure)
fi
if [ "$way" = update ]; then
  echo "== install 0.2.0 with this provider"
  mkdir "$work/old"; tar -xf "$old" -C "$work/old"
  { answers production; provider_answers; } > "$work/old.env"
  old_pkg="$(ls -d "$work"/old/cove-*)"
  "$old_pkg/install.sh" --config "$work/old.env" > "$work/old.out" 2>&1 && ok "installed" || { bad "the 0.2.0 install failed"; tail -20 "$work/old.out"; }
  before="$(cd "$dir" && md5sum secrets/*)"
fi

database=""
if [ "$way" = external ]; then
  echo "== a PostgreSQL of the site's own, with TLS"
  pg="$work/pg"; mkdir -m 755 "$pg"; address="$(docker network inspect bridge -f '{{(index .IPAM.Config 0).Gateway}}')"
  openssl req -x509 -newkey ec -pkeyopt ec_paramgen_curve:P-256 -nodes -days 2 -subj "/CN=COVE throwaway database authority" -keyout "$pg/ca.key" -out "$pg/ca.crt" 2>/dev/null
  openssl req -new -newkey ec -pkeyopt ec_paramgen_curve:P-256 -nodes -subj "/CN=database" -keyout "$pg/server.key" -out "$pg/server.csr" 2>/dev/null
  openssl x509 -req -in "$pg/server.csr" -CA "$pg/ca.crt" -CAkey "$pg/ca.key" -days 2 -extfile <(echo "subjectAltName=IP:$address") -out "$pg/server.crt" 2>/dev/null
  for f in admin service migrator; do openssl rand -hex 16 > "$pg/$f"; done
  chmod 755 "$work"; chmod 644 "$pg/admin" "$pg/server.crt"; chown 999 "$pg/server.key"; chmod 600 "$pg/server.key"
  docker run -d --name cove-idp-postgres -p "$address:18205:5432" -v "$pg:/run/pg:ro" -e POSTGRES_PASSWORD_FILE=/run/pg/admin "$(grep '^postgres:' "$here/../../deploy/compose/images.lock")" \
    -c ssl=on -c ssl_cert_file=/run/pg/server.crt -c ssl_key_file=/run/pg/server.key >/dev/null
  for _ in $(seq 1 60); do docker exec cove-idp-postgres pg_isready -q -h 127.0.0.1 && break; sleep 1; done
  # The block of SQL in the guide, as it stands there, with the two passwords filled in.
  awk '/^```sql$/ && !done { on = 1; next } /^```$/ { if (on) done = 1; on = 0 } on' "$here/../../docs/operations/database.md" \
    | sed "s/<migrator password>/$(cat "$pg/migrator")/; s/<service password>/$(cat "$pg/service")/" > "$work/roles.sql"
  grep -q 'CREATE DATABASE cove OWNER cove_migrator' "$work/roles.sql" || { echo "the SQL was not found in docs/operations/database.md" >&2; exit 1; }
  docker exec -i cove-idp-postgres psql -X -q -U postgres -v ON_ERROR_STOP=1 < "$work/roles.sql"
  database="DATABASE=external
DATABASE_HOST=$address
DATABASE_PORT=18205
DATABASE_PASSWORD_FILE=$pg/service
DATABASE_MIGRATOR_PASSWORD_FILE=$pg/migrator
DATABASE_CA_FILE=$pg/ca.crt"
fi

if [ "$way" = update ]; then
  echo "== update it in place"
  if "$pkg/install.sh" --skip-verify </dev/null --dir "$dir" > "$work/production.out" 2>&1; then ok "install.sh finished"; else bad "install.sh failed"; tail -25 "$work/production.out"; fi
  same "the version" "$(cat "$pkg/VERSION")" "$(sed -n 's/^COVE_VERSION=//p' "$dir/.env")"
  same "passwords, certificate and client secret are the same" "$before" "$(cd "$dir" && md5sum secrets/*)"
  same "the provider is the same" "$(value IDP_AUTHORITY) $(value IDP_CLIENT_ID)" "$(sed -n 's/^COVE_OIDC_AUTHORITY=//p' "$dir/.env") $(sed -n 's/^COVE_OIDC_CLIENT_ID=//p' "$dir/.env")"
else
  echo "== install with the provider from the answers file"
  { answers production; provider_answers; printf '%s\n' "$database"; } > "$work/production.env"
  if "$pkg/install.sh" --skip-verify "${extra[@]}" --config "$work/production.env" > "$work/production.out" 2>&1; then ok "install.sh finished"; else bad "install.sh failed"; tail -25 "$work/production.out"; fi
fi
if [ "$way" != update ]; then
  grep -q "cove-admins is platform administrator of site 'hq'" "$work/production.out" && ok "the first administrator was let in to site 'hq'" || { bad "the grant did not work"; grep -A3 "first administrator" "$work/production.out" || true; tail -5 "$dir/install.log" || true; }
fi
code="$(setup_code "$(cat "$work/production.out")")"; code_stays_on_the_screen "$code"
rm -f "$work/production.env"
# The provider is not on COVE's network yet, as on a site where its name does not resolve.
grep -q "NOT WORKING YET: COVE cannot reach" "$work/production.out" && ok "the installer says plainly that it cannot reach the provider" || { bad "the installer did not notice the unreachable provider"; grep -A3 "Asking your identity provider" "$work/production.out" || true; }
"$dir/cove" status >/dev/null 2>&1 && bad "cove status is content while sign-in cannot work" || ok "cove status reports that sign-in does not work"
"$here/idp/idp.sh" attach "$work/idp-work" cove-idp-install_edge >/dev/null
# COVE keeps a provider's failure for half a minute before it asks again.
for _ in $(seq 1 15); do out="$("$dir/cove" status 2>&1)" && break; sleep 3; done
grep -q "^Sign-in through .* works" <<<"$out" && ok "once the provider can be reached, cove status says it answers" || bad "cove status after connecting the provider: $(tail -1 <<<"$out")"
if [ "$way" = external ]; then
  [ -z "$(cd "$dir" && docker compose ps -aq --status running db 2>/dev/null)" ] && ! docker volume inspect cove-idp-install_cove-db >/dev/null 2>&1 && ok "COVE brought no database of its own" || bad "a database of the package is there"
  [ "$(docker exec cove-idp-postgres psql -X -U postgres -Atc "SELECT count(*) > 0 AND bool_and(s.ssl) AND bool_and(a.usename = 'cove_service') FROM pg_stat_activity a JOIN pg_stat_ssl s USING (pid) WHERE a.datname = 'cove' AND a.usename IS NOT NULL")" = t ] && ok "COVE is connected as cove_service, encrypted" || bad "the connections to the external database are not as expected"
  if out="$(cd "$dir" && timeout 120 docker compose run --rm -T --no-deps -e SSL_CERT_DIR=/etc/ssl/certs migrate 2>&1)"; then bad "a database with a certificate COVE does not trust was accepted"
  elif grep -qi certificate <<<"$out"; then ok "without the site's certificate authority, COVE refuses the database's certificate"; else bad "refused, but not for the certificate: $(tail -3 <<<"$out" | cut -c1-300)"; fi
fi
echo "== sign in with a browser"
"$here/idp/run.sh" --installed "$dir" --url https://cove.example.test:18443 --idp "$work/idp-work" 2>&1 | tee "$work/signin.out" | grep -E "^(ok|FAIL|idp test)" || true
grep -q "^idp test: ok" "$work/signin.out" || bad "the browser test failed"
echo "== a root administrator next to the provider"
first_launch "$code" offered false
password_works "with a provider from the settings"

echo
if [ "$fails" = 0 ]; then echo "production install: ok ($way)"; else echo "production install: $fails failure(s)"; exit 1; fi
