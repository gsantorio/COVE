# Shared by offline.sh, update.sh and production.sh: the test machine, and COVE's first launch driven through its API.
# Source this file. Needs docker, jq and openssl. It sets 'fails'; passwords and codes stay in variables and pipes.
# shellcheck shell=bash
fails=0
ok() { echo "ok   $*"; }
bad() { echo "FAIL $*"; fails=$((fails + 1)); }
same() { if [ -n "$2" ] && [ "$2" = "$3" ]; then ok "$1"; else bad "$1: expected '$2', found '$3'"; fi; }   # what, expected, found

machine() { # name, Docker version, docker-run options... : a machine with its own Docker and no network, or on the
  # network the options name. That one must have no way out ('docker network create --internal').
  local name="$1" version="$2" i net=(--network none); shift 2
  [[ " $* " != *" --network "* ]] || net=()
  docker build -q -t "cove-install-test/dind:$version" - >/dev/null <<DOCKERFILE
FROM docker:$version-dind
RUN apk add --no-cache bash curl openssl coreutils findutils tar gzip
DOCKERFILE
  docker rm -fv "$name" >/dev/null 2>&1 || true
  docker run -d --privileged "${net[@]}" --name "$name" -e DOCKER_TLS_CERTDIR= "$@" "cove-install-test/dind:$version" >/dev/null
  # Its log is read first: a 'docker exec' during the first second can stop the start script of older versions, which moves
  # every process of the container to another control group.
  for i in $(seq 1 60); do docker logs "$name" 2>&1 | grep 'API listen on' >/dev/null && docker exec "$name" docker info >/dev/null 2>&1 && break; [ "$i" -lt 60 ] || { echo "the inner Docker did not start"; docker logs --tail 20 "$name"; exit 1; }; sleep 1; done
  echo "     Docker $(docker exec "$name" docker version --format '{{.Server.Version}}'), Compose $(docker exec "$name" docker compose version --short)"
  if docker exec "$name" sh -c 'ip route 2>/dev/null | grep -q default'; then bad "the machine has a default route"; else ok "the machine has no route out"; fi
}

# COVE's API. The caller defines 'where' (runs a command where COVE answers) and sets BASE, DIR, and CURL (more curl options).
BASE="" DIR="" CURL=() STATUS="" BODY=""
JAR="/tmp/cove-test-cookies"
call() { # METHOD path [json] [curl options...] -> STATUS and BODY
  local method="$1" path="$2" json="${3:-}" out csrf; shift 2; shift || true
  csrf="$(where sh -c "awk '\$6 == \"cove.csrf\" { print \$7 }' $JAR 2>/dev/null" || true)"
  out="$(printf '%s' "$json" | where curl -sS -m 60 "${CURL[@]}" -b "$JAR" -c "$JAR" -X "$method" -H "X-CSRF-Token: $csrf" ${json:+-H 'Content-Type: application/json' --data-binary @-} "$@" -w '\n%{http_code}' "$BASE$path")" || true
  STATUS="${out##*$'\n'}"; BODY="${out%$'\n'*}"
}
field() { jq -r "$1" <<<"$BODY" 2>/dev/null || true; }
forget() { where rm -f "$JAR"; call GET /auth/options; }   # a browser that was never here

ADMIN=root.admin; ADMIN_PASSWORD="$(openssl rand -hex 16)"
setup_code() { sed -n 's/^ *Setup code //p' <<<"$1" | head -1; }   # from what the installer printed
code_stays_on_the_screen() { # code : it is in no file of the installation and in no log
  if [ -z "$1" ]; then bad "the installer printed no setup code"
  elif printf '%s' "$1" | where sh -c "grep -rqF \"\$(cat)\" '$DIR'"; then bad "the setup code is in a file of the installation"
  elif where sh -c "cd '$DIR' && docker compose logs --no-color 2>&1" | grep -F "$1" >/dev/null; then bad "the setup code is in a log"
  else ok "the setup code is on the screen only"; fi
}
first_launch() { # setup code, 'required' or 'offered', whether a site is asked for (true or false)
  local code="$1" body
  forget
  same "COVE says that setup is $2" "$2" "$(field .setup)"
  same "setup asks for a first site: $3" "$3" "$(field .setupNeedsSite)"
  call GET /api/v1/instance/accounts; case "$STATUS" in 401|403|409) ok "nothing opens before setup ($STATUS)" ;; *) bad "before setup, the accounts answer $STATUS" ;; esac
  body() { jq -nc --arg c "$1" --arg u "$ADMIN" --arg p "$ADMIN_PASSWORD" --argjson s "$2" '{ code: $c, username: $u, displayName: "Root administrator", password: $p, siteName: (if $s then "Head office" else null end) }'; }
  call POST /auth/setup "$(body WRONG-CODE-0000 "$3")"; same "a wrong setup code is refused" "422 setup_code_wrong" "$STATUS $(field .code)"
  call POST /auth/setup "$(body "$code" "$3")"; same "the setup code makes the administrator and signs them in" "200 done" "$STATUS $(field .next)"
  call GET /auth/session; same "the session is open" 200 "$STATUS"
  forget; call POST /auth/setup "$(body "$code" "$3")"; same "the setup code does not work twice" "409 already_set_up" "$STATUS $(field .code)"
  local rc=0; body="$(where "$DIR/cove" setup-code 2>/dev/null)" || rc=$?
  same "cove setup-code gives nothing once COVE is set up" "3 ''" "$rc '$body'"
}
password_works() { # what
  forget; call POST /auth/password "$(jq -nc --arg u "$ADMIN" '{ username: $u, password: "not the password" }')"; same "$1: a wrong password is refused" "422 sign_in_failed" "$STATUS $(field .code)"
  call POST /auth/password "$(jq -nc --arg u "$ADMIN" --arg p "$ADMIN_PASSWORD" '{ username: $u, password: $p }')"; same "$1: the administrator signs in with the password" "200 done" "$STATUS $(field .next)"
}
