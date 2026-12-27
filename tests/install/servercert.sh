#!/usr/bin/env bash
# Replaces COVE's self-signed certificate on a real installed stack, as docs/operations/server-certificate.md says, and proves it with a browser.
#   servercert.sh [--keep] [--image <tag>]
#       builds COVE from this working copy (or takes the image you name), installs it from deploy/package into a temporary directory with a self-signed
#       certificate, and then through COVE's API: a request, signed by a throwaway authority with the commands taken from the guide, put in, assigned.
#       A Chromium that trusts only that authority then opens COVE without an exception, and refuses it before. Also: the authorities COVE trusts, tls-reset,
#       a restart. Removes all of it again. --keep leaves it up for looking.
# Uses Docker names that start with cove-cert, and the ports 18238 and 18239 on 127.0.0.1 only. Needs docker, node, jq, openssl, curl.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"; repo="$(cd "$here/../.." && pwd)"
project=cove-cert-test; name=cove.example.test; health=http://127.0.0.1:18239
keep=; image=; built=
while [ $# -gt 0 ]; do case "$1" in
  --keep) keep=1; shift ;; --image) image="${2:?--image needs a tag}"; shift 2 ;; *) sed -n '2,8p' "$0" >&2; exit 64 ;;
esac; done
# shellcheck source=tests/install/lib.sh
source "$here/lib.sh"
# shellcheck disable=SC2034 # BASE, JAR and CURL are read by lib.sh, which empties them first
BASE="https://$name:18238"; base="$(mktemp -d "${TMPDIR:-/tmp}/cove-cert.XXXXXX")"; DIR="$base/install"; ca="$base/ca"; JAR="$base/cookies"
where() { "$@"; }
compose() { (cd "$DIR" && docker compose "$@"); }
finish() {
  local code=$?
  if [ -n "$keep" ]; then echo "left up in $DIR. Take down: (cd $DIR && docker compose down -v); docker rm -fv cove-cert-other; rm -rf $base"; exit "$code"; fi
  docker rm -fv cove-cert-other cove-cert-tools >/dev/null 2>&1 || true
  [ ! -f "$DIR/.env" ] || compose down -v --remove-orphans --timeout 5 >/dev/null 2>&1 || true
  [ -z "$built" ] || docker image rm "$image" >/dev/null 2>&1 || true
  docker image rm cove-cert/tools:test >/dev/null 2>&1 || true
  case "$base" in */cove-cert.??????) rm -rf -- "$base" ;; esac
  exit "$code"
}
trap finish EXIT
[ -z "$(docker ps -aq --filter "label=com.docker.compose.project=$project")" ] || { echo "a $project stack exists already; take it down first" >&2; keep=1; exit 1; }
[ -d "$repo/tests/e2e/node_modules/playwright" ] || (cd "$repo/tests/e2e" && npm ci --no-audit --no-fund >/dev/null && npx playwright install chromium >/dev/null)
if [ -z "$image" ]; then
  image=cove-cert/app:test; built=1; echo "building COVE from $repo"
  docker build -q -t "$image" -f "$repo/deploy/images/Dockerfile" "$repo" >/dev/null
fi
docker build -q -t cove-cert/tools:test - >/dev/null <<<$'FROM alpine:3.22\nRUN apk add --no-cache openssl nss-tools'

# The throwaway authority, and the certificate the installer would have made.
umask 077; mkdir "$ca" "$DIR" "$DIR/secrets" "$DIR/trusted-ca" "$DIR/connection-keys"
openssl req -x509 -newkey ec -pkeyopt ec_paramgen_curve:P-256 -nodes -days 3 -subj "/CN=COVE throwaway authority" -addext "keyUsage=critical,keyCertSign,cRLSign" -keyout "$ca/ca.key" -out "$ca/ca.crt" 2>/dev/null
openssl req -x509 -newkey ec -pkeyopt ec_paramgen_curve:P-256 -nodes -days 800 -subj "/CN=$name" -addext "subjectAltName=DNS:$name,IP:127.0.0.1" -addext "extendedKeyUsage=serverAuth" -keyout "$DIR/secrets/tls_key" -out "$DIR/secrets/tls_certificate" 2>/dev/null
cp "$repo"/deploy/package/*.yaml "$repo/deploy/package/dbsetup.sh" "$DIR/"
for s in postgres_password cove_db_password cove_migrator_password; do printf '%sAa1!' "$(openssl rand -hex 16)" > "$DIR/secrets/$s"; done
chmod 755 "$DIR/trusted-ca" "$DIR/connection-keys"; chmod 644 "$DIR"/secrets/* "$DIR/dbsetup.sh"
cat > "$DIR/.env" <<ENV
COMPOSE_PROJECT_NAME=$project
COMPOSE_FILE=compose.yaml:compose.database.yaml:compose.production.yaml
COVE_ENVIRONMENT=Production
COVE_APP_IMAGE=$image
COVE_DB_IMAGE=$(grep '^postgres:' "$repo/deploy/compose/images.lock")
COVE_DATABASE=bundled
COVE_LISTEN=127.0.0.1
COVE_HTTPS_PORT=18238
COVE_HEALTH_PORT=18239
ENV

ready() { for _ in $(seq 1 120); do curl -fsS -m 3 "$health/health/ready" >/dev/null 2>&1 && return 0; sleep 1; done; return 1; }
# shellcheck disable=SC2034
trusting() { CURL=(--resolve "$name:18238:127.0.0.1" --cacert "$1"); }   # curl checks the certificate each time, against this one alone
shown() { openssl s_client -connect 127.0.0.1:18238 -servername "$name" </dev/null 2>/dev/null | openssl x509 -noout -fingerprint -sha256 | sed 's/.*=//; s/://g' | tr 'A-F' 'a-f'; }
print() { openssl x509 -in "$1" -noout -fingerprint -sha256 | sed 's/.*=//; s/://g' | tr 'A-F' 'a-f'; }
soon() { for _ in $(seq 1 20); do [ "$(shown)" = "$1" ] && return 0; sleep 0.5; done; return 1; }
started() { docker inspect -f '{{.State.StartedAt}}' "$(compose ps -q api)"; }
app() { compose exec -T api dotnet /app/api/Cove.Api.dll "$@"; }
browsers="${PLAYWRIGHT_BROWSERS_PATH:-$HOME/.cache/ms-playwright}"
# A browser of its own, with a certificate store of its own that holds this authority or none. It gets no switch that weakens the check.
browser() { # with | without
  local home="$base/home-$1"; rm -rf -- "$home"; mkdir -p "$home/.pki/nssdb"; cp "$ca/ca.crt" "$home/.pki/nssdb/ca.crt"
  timeout 60 docker run --rm --name cove-cert-tools --network none -v "$home/.pki/nssdb:/db" cove-cert/tools:test sh -c \
    "certutil -d sql:/db -N --empty-password && { [ $1 = without ] || certutil -d sql:/db -A -t C,, -n throwaway -i /db/ca.crt; }" >/dev/null 2>&1 || bad "no certificate store for the browser"
  HOME="$home" XDG_DATA_HOME="" PLAYWRIGHT_BROWSERS_PATH="$browsers" node --input-type=module - "$repo" "$BASE" <<'JS'
import { createRequire } from 'node:module';
const [repo, url] = process.argv.slice(2);
const { chromium } = createRequire(`${repo}/tests/e2e/package.json`)('playwright');
const browser = await chromium.launch({ channel: 'chromium', args: ['--host-resolver-rules=MAP *.example.test 127.0.0.1'] });
try {
  const page = await browser.newPage();
  await page.goto(url + '/');
  await page.getByLabel('Username').waitFor();
  console.log(`opened, ${await page.evaluate(() => (isSecureContext ? 'secure' : 'not secure'))}`);
} catch (e) { console.log(/net::(\w+)/.exec(String(e))?.[1] ?? String(e).split('\n')[0]); }
await browser.close();
JS
}

echo "starting COVE with a self-signed certificate"
compose up -d >"$base/up.log" 2>&1 && ready || { tail -5 "$base/up.log"; compose logs --tail 15 2>&1 | cut -c1-400; bad "COVE did not start"; exit 1; }
trusting "$DIR/secrets/tls_certificate"
forget; first_code="$(app setup-code)"
call POST /auth/setup "$(jq -nc --arg c "$first_code" --arg u "$ADMIN" --arg p "$ADMIN_PASSWORD" '{ code: $c, username: $u, displayName: "Root administrator", password: $p, siteName: "Head office" }')"
same "the root administrator is there" "200 done" "$STATUS $(field .next)"
own=/api/v1/instance/server-certificate; installer="$(print "$DIR/secrets/tls_certificate")"; since="$(started)"
call GET "$own"; same "COVE says it is self-signed and from the installer" "installer selfSigned $installer" "$(field '"\(.source) \(.inUse.judgment) \(.inUse.fingerprint)"')"
same "cove status can read the days left" "ok 799 installer true" "$(curl -fsS "$health/health/certificate" | jq -r '"\(.status) \(.daysLeft) \(.source) \(.selfSigned)"')"
same "a browser refuses the self-signed certificate" ERR_CERT_AUTHORITY_INVALID "$(browser without)"

# The request, and the guide's own commands for the authority.
call POST "$own/requests" "$(jq -nc --arg n "$name" '{ names: [$n, "10.20.0.8"], keyType: "ecdsa-p256", organization: "Example Ltd" }')"
same "COVE makes a request" 201 "$STATUS"; field .requestPem > "$ca/cove.csr"
same "OpenSSL accepts the request and its signature" "Certificate request self-signature verify OK" "$(openssl req -in "$ca/cove.csr" -noout -verify 2>&1)"
section="$(sed -n '/^### OpenSSL/,/^### Another/p' "$repo/docs/operations/server-certificate.md")"
block() { awk -v want="$1" '/^```/ { inside = !inside; if (inside) n++; next } inside && n == want' <<<"$section"; }
block 1 > "$ca/cove.ext"; command="$(block 2)"
grep -q '^subjectAltName = DNS:cove.example.test' "$ca/cove.ext" && [[ "$command" == "openssl x509 -req "* ]] && ok "the guide holds the extension file and the command" || bad "the guide's OpenSSL part has changed: '$command'"
(cd "$ca" && bash -c "$command" 2>/dev/null); cat "$ca/cove.crt" "$ca/ca.crt" > "$ca/chain.pem"
json() { jq -nc --rawfile pem "$1" '{ certificatePem: $pem }'; }
call POST "$own/certificates" "$(json "$ca/ca.crt")"; same "the authority's own certificate is refused here" "422 is_authority" "$STATUS $(field .code)"
call POST "$own/certificates" "$(json "$ca/chain.pem")"; same "COVE takes the signed certificate" "201 0" "$STATUS $(field '.notes | length')"
id="$(field .stored.id)"; signed="$(print "$ca/cove.crt")"
same "and goes on with the one in use" "$installer" "$(shown)"
call PUT "$own/assignment" "{\"certificateId\":\"$id\"}"; same "it is assigned" "200 console fine" "$STATUS $(field '"\(.source) \(.inUse.judgment)"')"
soon "$signed" && ok "new connections get it" || bad "COVE shows another certificate"
same "nothing was restarted" "$since" "$(started)"
trusting "$ca/ca.crt"; call GET "$own"; same "curl with the authority alone reaches COVE" "200" "$STATUS"
same "a browser that trusts the authority opens COVE without an exception" "opened, secure" "$(browser with)"
same "a browser that does not, refuses it" ERR_CERT_AUTHORITY_INVALID "$(browser without)"
same "the days left are of the new one" "ok 396 console false" "$(curl -fsS "$health/health/certificate" | jq -r '"\(.status) \(.daysLeft) \(.source) \(.selfSigned)"')"

# A system of the organization with a certificate of the same authority: COVE calls it when it tests a sign-in provider.
trust=/api/v1/instance/trusted-authorities
openssl req -new -newkey ec -pkeyopt ec_paramgen_curve:P-256 -nodes -subj "/CN=other" -keyout "$ca/other.key" -out "$ca/other.csr" 2>/dev/null
openssl x509 -req -in "$ca/other.csr" -CA "$ca/ca.crt" -CAkey "$ca/ca.key" -CAcreateserial -days 2 -extfile <(printf 'extendedKeyUsage=serverAuth\nsubjectAltName=DNS:other.example.test') -out "$ca/other.crt" 2>/dev/null
network="$(docker inspect -f '{{range $n, $_ := .NetworkSettings.Networks}}{{$n}} {{end}}' "$(compose ps -q api)" | cut -d' ' -f1)"
docker run -d --name cove-cert-other --network "$network" --network-alias other.example.test -v "$ca:/ca:ro" cove-cert/tools:test openssl s_server -accept 443 -www -cert /ca/other.crt -key /ca/other.key -quiet >/dev/null
call POST /api/v1/instance/providers '{"code":"other","name":"Other","preset":"other","issuer":"https://other.example.test","clientId":"cove","clientSecret":null,"scopes":["openid"],"groupsClaim":null,"nameClaim":"name","emailClaim":"email","enabled":false}'
same "a provider to call" 201 "$STATUS"
tested() { call POST /api/v1/instance/providers/other/test; field '[.checks[] | select(.result == "failed") | .message] | join(" ")'; }
says_untrusted() { tested | grep -q "does not trust the identity provider's certificate"; }
says_untrusted && ok "COVE does not trust it before" || bad "before: $(tested)"
call POST "$trust" "$(json "$ca/other.crt")"; same "a server's certificate is refused as an authority" "422 not_an_authority" "$STATUS $(field .code)"
call POST "$trust" "$(json "$ca/ca.crt")"; same "the authority is added" "201 1" "$STATUS $(field .added)"; authority="$(field '.items[0].id')"
after="$(tested)"   # that server is no provider, so the test still fails, and now for another reason
case "$after" in ""|*"does not trust"*) bad "COVE still does not trust it: '$after'" ;; *) ok "COVE trusts it from the next call on, and says: $after" ;; esac
call DELETE "$trust/$authority"; same "the authority is removed" 204 "$STATUS"
says_untrusted && ok "COVE refuses it again" || bad "after: $(tested)"
same "still nothing was restarted" "$since" "$(started)"

compose restart -t 5 api >/dev/null 2>&1; ready || bad "COVE did not come back"
same "after a restart COVE shows the assigned one" "$signed" "$(shown)"
out="$(app tls-reset 2>"$base/err")" && rc=0 || rc=$?
same "tls-reset says what it did" "0 one line" "$rc $([ "$(wc -l <<<"$out")" = 1 ] && [ -n "$out" ] && echo 'one line')"
soon "$installer" && ok "COVE answers with the installer's certificate again" || bad "tls-reset changed nothing"
app tls-reset >/dev/null 2>&1 && rc=0 || rc=$?; same "a second tls-reset has nothing to do" 3 "$rc"
app tls-reset --now >/dev/null 2>&1 && rc=0 || rc=$?; same "tls-reset takes no options" 64 "$rc"
trusting "$DIR/secrets/tls_certificate"; call GET "$own"; same "the console offers the way forward again" "$id" "$(field .wayBack.certificateId)"

# No key in what anyone can read.
call GET /api/v1/instance/audit-events; audit="$BODY"; same "the audit trail has each step" "assigned requested reset stored" "$(jq -r '[.items[].action | select(startswith("serverCertificate.")) | ltrimstr("serverCertificate.")] | unique | join(" ")' <<<"$audit")"
if { echo "$audit"; compose logs --no-color 2>&1; } | grep -q 'PRIVATE KEY'; then bad "a private key is in the audit trail or a log"; else ok "no private key in the audit trail or the logs"; fi
if [ "$fails" = 0 ]; then echo "servercert test: ok"; else echo "servercert test: $fails FAILED"; exit 1; fi
