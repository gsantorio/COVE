#!/usr/bin/env bash
# A throwaway identity provider (Keycloak) for testing COVE's sign-in. Never for real use.
#   idp.sh up <workdir>                 makes a certificate authority, certificates and passwords in <workdir>, and
#                                       starts Keycloak as https://idp.example.test:19443 (published on 127.0.0.1 only)
#   idp.sh attach <workdir> <network>   lets containers on that Docker network reach it under the same name
#   idp.sh down <workdir>               removes the container, its network and everything 'up' made in <workdir>
# <workdir>/idp.env says where everything is. Nothing secret is printed, and nothing is written into the repository.
set -euo pipefail
image=quay.io/keycloak/keycloak:26.8.4@sha256:d6fa62cdbf02f731d58ecc23d26dc90d3696a7bd839d6452189ad19b454bb165
name=cove-idp-keycloak; net=cove-idp-net; host=idp.example.test; port=19443
cove_host=cove.example.test; cove_port="${COVE_TEST_HTTPS_PORT:-18443}"

die(){ echo "idp: $*" >&2; exit 1; }
usage="usage: idp.sh up <workdir> | attach <workdir> <docker network> | down <workdir>"
action="${1:-}"; [ -n "${2:-}" ] || die "$usage"
here="$(cd "$(dirname "$0")" && pwd)"
umask 077
[ "$action" != up ] || mkdir -p "$2"
[ -d "$2" ] || die "$2 is not a directory"
work="$(cd "$2" && pwd)"; dir="$work/idp"

secret(){ local s; s="$(openssl rand -hex 16)"; printf '%s' "$s" > "$dir/$1"; }
cert(){ # name in <workdir>, host name
  openssl req -new -newkey ec -pkeyopt ec_paramgen_curve:P-256 -nodes -subj "/CN=$2" -keyout "$dir/$1.key" -out "$dir/$1.csr" 2>/dev/null
  openssl x509 -req -in "$dir/$1.csr" -CA "$dir/ca.crt" -CAkey "$dir/ca.key" -set_serial "0x$(openssl rand -hex 12)" -days 7 -out "$dir/$1.crt" \
    -extfile <(printf 'subjectAltName=DNS:%s\nbasicConstraints=critical,CA:FALSE\nkeyUsage=critical,digitalSignature\nextendedKeyUsage=serverAuth\n' "$2") 2>/dev/null
}

case "$action" in
up)
  case "$work/" in "$(cd "$here/../../.." && pwd)"/*) die "choose a directory outside the repository: it will hold keys and passwords" ;; esac
  [ ! -e "$dir" ] || die "$dir exists already; run 'idp.sh down $2' first"
  ! docker container inspect "$name" >/dev/null 2>&1 || die "$name is running already; take it down first"
  mkdir -p "$dir/import"
  openssl req -x509 -newkey ec -pkeyopt ec_paramgen_curve:P-256 -nodes -days 7 -subj "/CN=COVE throwaway test authority" \
    -addext 'basicConstraints=critical,CA:TRUE' -addext 'keyUsage=critical,keyCertSign,cRLSign' -keyout "$dir/ca.key" -out "$dir/ca.crt" 2>/dev/null
  cert idp "$host"; cert cove "$cove_host"
  secret client_secret; secret console_secret; secret program_secret; secret alice; secret bob; secret carol
  printf 'alice=%s\nbob=%s\ncarol=%s\n' "$(cat "$dir/alice")" "$(cat "$dir/bob")" "$(cat "$dir/carol")" > "$dir/passwords"

  # COVE with a secret, COVE as a public client, COVE as a provider that is set up in its console, and a program that calls the API with a token of its own.
  mappers='[
    { "name": "groups", "protocol": "openid-connect", "protocolMapper": "oidc-group-membership-mapper",
      "config": { "claim.name": "groups", "full.path": "false", "id.token.claim": "true", "access.token.claim": "false", "userinfo.token.claim": "false" } },
    { "name": "cove-api audience", "protocol": "openid-connect", "protocolMapper": "oidc-audience-mapper",
      "config": { "included.custom.audience": "cove-api", "id.token.claim": "false", "access.token.claim": "true" } } ]'
  flow='"protocol": "openid-connect", "standardFlowEnabled": true, "implicitFlowEnabled": false, "directAccessGrantsEnabled": false'
  client="$flow"', "redirectUris": ["https://'"$cove_host:$cove_port"'/auth/callback"],
      "attributes": { "pkce.code.challenge.method": "S256" }, "protocolMappers": '"$mappers"
  cat > "$dir/import/cove-realm.json" <<JSON
{ "realm": "cove", "enabled": true, "sslRequired": "all",
  "groups": [ { "name": "cove-admins" }, { "name": "cove-auditors" } ],
  "clients": [
    { "clientId": "cove", "name": "COVE", "publicClient": false, "secret": "$(cat "$dir/client_secret")", $client },
    { "clientId": "cove-public", "name": "COVE without a secret", "publicClient": true, $client },
    { "clientId": "cove-console", "name": "COVE, set up in its console", "publicClient": false, "secret": "$(cat "$dir/console_secret")", $flow,
      "redirectUris": ["https://$cove_host:$cove_port/auth/callback/keycloak"], "attributes": { "pkce.code.challenge.method": "S256" }, "protocolMappers": $mappers },
    { "clientId": "cove-program", "name": "A program that calls the API", "publicClient": false, "secret": "$(cat "$dir/program_secret")", "protocol": "openid-connect",
      "standardFlowEnabled": false, "directAccessGrantsEnabled": false, "serviceAccountsEnabled": true, "protocolMappers": $mappers } ],
  "users": [
    { "username": "alice", "enabled": true, "firstName": "Alice", "lastName": "Example", "email": "alice@example.test", "emailVerified": true,
      "groups": ["/cove-admins"], "credentials": [ { "type": "password", "value": "$(cat "$dir/alice")", "temporary": false } ] },
    { "username": "bob", "enabled": true, "firstName": "Bob", "lastName": "Example", "email": "bob@example.test", "emailVerified": true,
      "credentials": [ { "type": "password", "value": "$(cat "$dir/bob")", "temporary": false } ] },
    { "username": "carol", "enabled": true, "firstName": "Carol", "lastName": "Example", "email": "carol@example.test", "emailVerified": true,
      "groups": ["/cove-auditors"], "credentials": [ { "type": "password", "value": "$(cat "$dir/carol")", "temporary": false } ] } ] }
JSON
  # Keycloak runs as its own user. The directory above these files stays closed to everyone else on this machine.
  chmod 755 "$dir/import"; chmod 644 "$dir/import/cove-realm.json" "$dir/idp.crt" "$dir/idp.key"
  cat > "$work/idp.env" <<ENV
IDP_AUTHORITY=https://$host:$port/realms/cove
IDP_CLIENT_ID=cove
IDP_PUBLIC_CLIENT_ID=cove-public
IDP_AUDIENCE=cove-api
IDP_CLIENT_SECRET_FILE=$dir/client_secret
IDP_CONSOLE_CLIENT_ID=cove-console
IDP_CONSOLE_SECRET_FILE=$dir/console_secret
IDP_PROGRAM_ID=cove-program
IDP_PROGRAM_SECRET_FILE=$dir/program_secret
IDP_CA_FILE=$dir/ca.crt
COVE_TLS_CERT_FILE=$dir/cove.crt
COVE_TLS_KEY_FILE=$dir/cove.key
IDP_TLS_CERT_FILE=$dir/idp.crt
IDP_NETWORK=$net
IDP_PASSWORDS_FILE=$dir/passwords
ENV
  docker network create "$net" >/dev/null
  # No administrator account is made: the realm comes from the file, and nobody needs to sign in to Keycloak itself.
  docker run -d --name "$name" --network "$net" --network-alias "$host" -p "127.0.0.1:$port:$port" \
    --memory 1g --cap-drop ALL --security-opt no-new-privileges:true -e JAVA_OPTS_KC_HEAP='-Xms128m -Xmx512m' \
    -v "$dir/import:/opt/keycloak/data/import:ro" -v "$dir/idp.crt:/run/idp.crt:ro" -v "$dir/idp.key:/run/idp.key:ro" \
    "$image" start --import-realm --http-enabled=false --https-port="$port" --hostname="https://$host:$port" \
    --https-certificate-file=/run/idp.crt --https-certificate-key-file=/run/idp.key >/dev/null
  for _ in $(seq 1 120); do
    if curl -fsS -m 5 --cacert "$dir/ca.crt" --resolve "$host:$port:127.0.0.1" "https://$host:$port/realms/cove/.well-known/openid-configuration" >/dev/null 2>&1; then
      echo "idp: Keycloak answers at https://$host:$port/realms/cove; settings are in $work/idp.env"; exit 0
    fi
    [ "$(docker inspect -f '{{.State.Running}}' "$name")" = true ] || break
    sleep 2
  done
  docker logs --tail 40 "$name" >&2; die "Keycloak did not start; run 'idp.sh down $2'" ;;
attach)
  [ -n "${3:-}" ] || die "$usage"
  if docker inspect -f '{{range $n, $v := .NetworkSettings.Networks}}{{println $n}}{{end}}' "$name" | grep -qxF "$3"; then echo "idp: already on $3"; exit 0; fi
  docker network connect --alias "$host" "$3" "$name"
  echo "idp: reachable on $3 as $host:$port" ;;
down)
  docker rm -fv "$name" >/dev/null 2>&1 || true
  docker network rm "$net" >/dev/null 2>&1 || true
  rm -rf "$dir" "$work/idp.env"
  rmdir "$work" 2>/dev/null || true
  echo "idp: removed" ;;
*) die "$usage" ;;
esac
