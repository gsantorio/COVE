#!/usr/bin/env bash
# Proves COVE's real-use mode with a throwaway identity provider: HTTPS, sign-in, first administrator, refusals, and then
# the root administrator, a second provider that is set up while COVE runs, and accounts with a password and two-step.
#   run.sh [--keep] [--image <tag>]
#       builds COVE from this working copy (or takes the image you name), installs it from deploy/package into a
#       temporary directory, runs every check, and removes all of it again. --keep leaves it up for looking.
#   run.sh --installed <install dir> --url <COVE_URL> --idp <workdir>
#       runs the grant and the browser test against a COVE that is already up, with the provider from 'idp.sh up'.
# Uses Docker projects and names that start with cove-idp, and the ports 18080, 18443 and 19443 on 127.0.0.1 only.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"; repo="$(cd "$here/../../.." && pwd)"
project=cove-idp-test; url=https://cove.example.test:18443; health=http://127.0.0.1:18080
keep=; image=; installed=; idp=
while [ $# -gt 0 ]; do
  case "$1" in
    --keep) keep=1; shift ;;
    --image) image="${2:?--image needs a tag}"; shift 2 ;;
    --installed) installed="$(cd "${2:?--installed needs a directory}" && pwd)"; shift 2 ;;
    --url) url="${2:?--url needs an address}"; shift 2 ;;
    --idp) idp="$(cd "${2:?--idp needs a directory}" && pwd)"; shift 2 ;;
    *) sed -n '2,8p' "$0" >&2; exit 2 ;;
  esac
done
failed=0
check(){ local what="$1"; shift; if "$@" >/dev/null 2>&1; then echo "ok   $what"; else echo "FAIL $what"; failed=1; fi; }
setting(){ sed -n "s/^$2=//p" "$1" | head -1; }

[ -d "$repo/tests/e2e/node_modules/playwright" ] || (cd "$repo/tests/e2e" && npm ci --no-audit --no-fund >/dev/null && npx playwright install chromium >/dev/null)

# The grant and the browser test: the part that any installed COVE can be put through.
signin(){ # install dir, workdir
  local p; p="$(setting "$1/.env" COMPOSE_PROJECT_NAME)"
  "$here/idp.sh" attach "$2" "${p}_edge"
  (cd "$1" && docker compose exec -T api dotnet /app/api/Cove.Api.dll grant --site hq --site-name "Head office" --group cove-admins --role platformAdministrator --name "COVE administrators")
  COVE_URL="$url" COVE_INSTALL="$1" node "$here/signin.mjs" "$2" || failed=1
}
result(){ if [ "$failed" = 0 ]; then echo "idp test: ok"; else echo "idp test: FAILED"; fi; }

if [ -n "$installed" ]; then
  [ -n "$idp" ] || { echo "--installed needs --idp <workdir>" >&2; exit 2; }
  signin "$installed" "$idp"; result; exit "$failed"
fi

base="$(mktemp -d "${TMPDIR:-/tmp}/cove-idp.XXXXXX")"; work="$base/idp-work"; dir="$base/install"; built=
finish(){
  local code=$?
  if [ -n "$keep" ]; then
    echo "left up: COVE in $dir, the provider in $work. Take down with: $here/idp.sh down $work; (cd $dir && docker compose down -v); then remove $base"
    exit "$code"
  fi
  [ ! -d "$work" ] || "$here/idp.sh" down "$work" || true
  [ ! -f "$dir/.env" ] || (cd "$dir" && docker compose down -v --remove-orphans --timeout 5 >/dev/null 2>&1) || true
  [ -z "$built" ] || docker image rm "$image" >/dev/null 2>&1 || true
  case "$base" in */cove-idp.??????) rm -rf -- "$base" ;; esac
  exit "$code"
}
trap finish EXIT

[ -z "$(docker ps -aq --filter "label=com.docker.compose.project=$project")" ] || { echo "a $project stack exists already; take it down first" >&2; keep=; exit 1; }
if [ -z "$image" ]; then
  image=cove-idp/app:test; built=1
  echo "building COVE from $repo"
  docker build -q -t "$image" -f "$repo/deploy/images/Dockerfile" "$repo" >/dev/null
fi
"$here/idp.sh" up "$work"
idp(){ setting "$work/idp.env" "$1"; }

# What install.sh writes, by hand.
umask 077
mkdir "$dir" "$dir/secrets" "$dir/trusted-ca" "$dir/connection-keys"
cp "$repo"/deploy/package/*.yaml "$repo/deploy/package/dbsetup.sh" "$dir/"
for s in postgres_password cove_db_password cove_migrator_password; do printf '%sAa1!' "$(openssl rand -hex 16)" > "$dir/secrets/$s"; done
cp "$(idp COVE_TLS_CERT_FILE)" "$dir/secrets/tls_certificate"; cp "$(idp COVE_TLS_KEY_FILE)" "$dir/secrets/tls_key"
cp "$(idp IDP_CLIENT_SECRET_FILE)" "$dir/secrets/oidc_client_secret"; cp "$(idp IDP_CA_FILE)" "$dir/trusted-ca/site-ca.crt"
# The containers' own users must read these. On the host the closed directory above keeps everyone else out.
chmod 755 "$dir/trusted-ca" "$dir/connection-keys"; chmod 644 "$dir"/secrets/* "$dir"/trusted-ca/* "$dir/dbsetup.sh"
cat > "$dir/.env" <<ENV
COMPOSE_PROJECT_NAME=$project
COMPOSE_FILE=compose.yaml:compose.database.yaml:compose.production.yaml
COVE_ENVIRONMENT=Production
COVE_APP_IMAGE=$image
COVE_DB_IMAGE=$(grep '^postgres:' "$repo/deploy/compose/images.lock")
COVE_DATABASE=bundled
COVE_LISTEN=127.0.0.1
COVE_HTTPS_PORT=18443
COVE_HEALTH_PORT=18080
COVE_OIDC_AUTHORITY=$(idp IDP_AUTHORITY)
COVE_OIDC_CLIENT_ID=$(idp IDP_CLIENT_ID)
COVE_OIDC_AUDIENCE=$(idp IDP_AUDIENCE)
COVE_OIDC_CLIENT_SECRET=./secrets/oidc_client_secret
ENV
cp "$dir/.env" "$base/good.env"

compose(){ (cd "$dir" && docker compose "$@"); }
healthy(){ for _ in $(seq 1 90); do curl -fsS -m 3 "$health/health/ready" >/dev/null 2>&1 && return 0; sleep 1; done; return 1; }
start(){ compose up -d "$@" >"$base/up.log" 2>&1 && healthy || { tail -5 "$base/up.log"; compose logs --tail 15 dbsetup migrate api 2>&1 | cut -c1-600; echo "FAIL COVE did not start"; failed=1; result; exit 1; }; }
cove(){ curl -sS -m 20 --cacert "$(idp IDP_CA_FILE)" --resolve cove.example.test:18443:127.0.0.1 "$@"; }
sql(){ compose exec -T db psql -X -q -A -t -U postgres -d cove -c "$1" | paste -sd, -; }

echo "starting COVE"; start
check "COVE starts in Production mode on an empty PostgreSQL" true
signin "$dir" "$work"
COVE_URL="$url" COVE_INSTALL="$dir" node "$here/accounts.mjs" "$work" || failed=1

headers="$(cove -D - -o /dev/null "$url/")"
check "the certificate chain is valid for its name, and HSTS is sent" grep -qi '^strict-transport-security: max-age=' <<<"$headers"
ports="$(docker ps --filter "label=com.docker.compose.project=$project" --format '{{.Ports}}' | tr ',' '\n' | grep -o '[^ ]*->.*' | sort | paste -sd' ' -)"
check "published ports are 18080 and 18443 on loopback, nothing else" test "$ports" = "127.0.0.1:18080->8080/tcp 127.0.0.1:18443->8443/tcp"
roles="SELECT g.rolname FROM pg_auth_members m JOIN pg_roles g ON g.oid = m.roleid JOIN pg_roles u ON u.oid = m.member WHERE u.rolname = 'cove_service'"
check "the runtime login is in cove_app only, and no COVE login may pass row-level security" test "$(sql "$roles")/$(sql "SELECT count(*) FROM pg_roles WHERE rolname LIKE 'cove%' AND (rolsuper OR rolbypassrls OR rolcreaterole OR rolcreatedb)")" = "cove_app/0"
check "the runtime login owns nothing, and the tables belong to cove_migrator" test "$(sql "SELECT count(*) FROM pg_shdepend WHERE refobjid = 'cove_service'::regrole AND deptype = 'o'")/$(sql "SELECT DISTINCT tableowner FROM pg_tables WHERE schemaname = 'public'")" = "0/cove_migrator"

# A program's own token: 403 "no role" means issuer, audience and signature were accepted; 401 would mean refused.
curl -sS -m 20 --cacert "$(idp IDP_CA_FILE)" --resolve idp.example.test:19443:127.0.0.1 -d grant_type=client_credentials -d "client_id=$(idp IDP_PROGRAM_ID)" \
  --data-urlencode "client_secret@$(idp IDP_PROGRAM_SECRET_FILE)" "$(idp IDP_AUTHORITY)/protocol/openid-connect/token" \
  | node -e 'let s="";process.stdin.on("data",d=>s+=d).on("end",()=>console.log("Authorization: Bearer "+JSON.parse(s).access_token))' > "$base/token"
check "the API accepts a program's token from the provider (403: no role yet)" test "$(cove -o /dev/null -w '%{http_code}' -H "@$base/token" "$url/api/v1/me")" = 403

# Straight at the API, and without a Content-Length: only the server itself can cut such a body off.
curl -fsS -m 10 -c "$base/jar" -o /dev/null "$health/auth/options"
csrf="$(awk '$6 == "cove.csrf" { print $7 }' "$base/jar")"
long(){ printf '{"username":"'; head -c 1000000 /dev/zero | tr '\0' x; printf '"}'; }
check "a sign-in with a body of 1 MB is refused" test "$(long | curl -sS -m 20 -o /dev/null -w '%{http_code}' -b "$base/jar" -H "X-CSRF-Token: $csrf" -H 'Content-Type: application/json' \
  -H 'Transfer-Encoding: chunked' --data-binary @- "$health/auth/password")" = 413

compose stop >/dev/null 2>&1; start
check "a second start works, database step included" test "$(sql "$roles")" = cove_app

# Each of these changes one thing, and puts it back.
signin_answer(){ cove -o /dev/null -w '%{redirect_url}' "$url/auth/login"; }
log_says(){ compose logs --no-log-prefix --since "$since" api | grep '"level":"warning"' | grep -qF "$1"; }
broken(){ # what, code for the person, words in the log
  since="$(date -u +%Y-%m-%dT%H:%M:%SZ)"; start --force-recreate --no-deps api
  check "$1: the person is sent to the sign-in page with the reason" test "$(signin_answer)" = "$url/?signin=$2"
  check "$1: the log says what to check" log_says "$3"
  cp "$base/good.env" "$dir/.env"
}
sed -i "s#^COVE_OIDC_AUTHORITY=.*#&-wrong#" "$dir/.env"
broken "wrong issuer path" settings "Check the whole address, path included"
sed -i "s#^COVE_OIDC_AUTHORITY=.*#COVE_OIDC_AUTHORITY=https://nobody.example.test/realms/cove#" "$dir/.env"
broken "provider that cannot be reached" unreachable "cannot reach the identity provider"
mv "$dir/trusted-ca/site-ca.crt" "$base/"
broken "certificate that is not trusted" certificate "does not trust the identity provider's certificate"
mv "$base/site-ca.crt" "$dir/trusted-ca/"
cp "$(idp IDP_PROGRAM_SECRET_FILE)" "$dir/secrets/oidc_client_secret"
broken "wrong client secret" settings "refused COVE's request (invalid_request)"
chmod 600 "$dir/secrets/oidc_client_secret"
compose up -d --force-recreate --no-deps api >/dev/null 2>&1
stopped(){ for _ in $(seq 1 30); do compose logs api | grep -qF "Cove:Identity:ClientSecretFile cannot be read" && return 0; sleep 1; done; return 1; }
check "client secret that COVE may not read: COVE stops at once and says so" stopped

sed -i "/^COVE_OIDC_CLIENT_SECRET=/d; s#^COVE_OIDC_CLIENT_ID=.*#COVE_OIDC_CLIENT_ID=$(idp IDP_PUBLIC_CLIENT_ID)#" "$dir/.env"
rm "$dir/secrets/oidc_client_secret"
echo "again as a public client, without a secret"
start --force-recreate --no-deps api
signin "$dir" "$work"
result; exit "$failed"
