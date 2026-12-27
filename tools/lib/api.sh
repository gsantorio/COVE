#!/usr/bin/env bash
# Small helpers for driving the COVE API from scripts. Source this file. Requires curl and jq.
# Tokens and cookies stay in a private temp directory and are never printed.
COVE_URL="${COVE_URL:-http://127.0.0.1:8080}"
COVE_TMP="$(mktemp -d)"; chmod 700 "$COVE_TMP"
trap 'rm -rf "$COVE_TMP"' EXIT
JAR="$COVE_TMP/cookies"

cove_login() { # user
  curl -fsS -c "$JAR" -o /dev/null "$COVE_URL/auth/demo/users"
  local csrf; csrf="$(awk '$6=="cove.csrf"{print $7}' "$JAR")"
  curl -fsS -b "$JAR" -c "$JAR" -H "X-CSRF-Token: $csrf" -H 'Content-Type: application/json' \
    -d "{\"user\":\"$1\"}" -o /dev/null "$COVE_URL/auth/demo/login"
}
cove_csrf() { awk '$6=="cove.csrf"{print $7}' "$JAR"; }
cove_get() { # site path
  curl -fsS -b "$JAR" -H "X-Cove-Site: $1" "$COVE_URL$2"
}
cove_wait_import() { # site import-id wanted-status-regex
  local status
  for _ in $(seq 1 120); do
    status="$(cove_get "$1" "/api/v1/imports/$2" | jq -r .status)"
    if [[ "$status" =~ ^($3)$ ]]; then echo "$status"; return 0; fi
    case "$status" in failed|cancelled) echo "$status"; return 1 ;; esac
    sleep 0.5
  done
  echo "timeout($status)"; return 1
}
cove_import_file() { # site source file [completeSnapshot]
  local site="$1" source="$2" file="$3" complete="${4:-false}" id status run
  id="$(curl -fsS -b "$JAR" -H "X-Cove-Site: $site" -H "X-CSRF-Token: $(cove_csrf)" \
        --form-string "manifest={\"sourceCode\":\"$source\",\"completeSnapshot\":$complete}" -F "file=@$file" \
        "$COVE_URL/api/v1/imports/preview" | jq -r .id)"
  status="$(cove_wait_import "$site" "$id" 'previewed')" || { echo "  preview $id: $status"; cove_get "$site" "/api/v1/imports/$id" | jq -c .failure; return 1; }
  id="$(curl -fsS -b "$JAR" -H "X-Cove-Site: $site" -H "X-CSRF-Token: $(cove_csrf)" -X POST "$COVE_URL/api/v1/imports/$id/commit" | jq -r .id)"
  status="$(cove_wait_import "$site" "$id" 'succeeded|partial')" || { echo "  commit $id: $status"; cove_get "$site" "/api/v1/imports/$id" | jq -c .failure; return 1; }
  run="$(cove_get "$site" "/api/v1/imports/$id" | jq -c '.counts')"
  printf '  %-44s %s %s %s\n' "$(basename "$(dirname "$file")")/$(basename "$file")" "$id" "$status" "$run"
}
cove_post() { # site path json-body  -> response body (fails on HTTP error, printing the problem code)
  local out code
  out="$(curl -sS -b "$JAR" -H "X-Cove-Site: $1" -H "X-CSRF-Token: $(cove_csrf)" -H 'Content-Type: application/json' -d "$3" -w '\n%{http_code}' "$COVE_URL$2")"
  code="${out##*$'\n'}"; out="${out%$'\n'*}"
  if [ "$code" -ge 400 ]; then echo "  POST $2 -> $code $(echo "$out" | jq -r '.code // empty' 2>/dev/null)" >&2; return 1; fi
  printf '%s' "$out"
}
cove_sample_commit() { # zip  -> the commit in the name of the folder that holds everything
  grep -aoE 'example-payroll-[0-9a-f]{40}/' "$1" | sort -u | sed 's/.*-//; s#/$##'
}
cove_has_review() { # name commit  < list of code reviews. The list holds the newest review of each project.
  jq -e --arg name "$1" --arg commit "$2" 'any(.items[]; .name == $name and .repository.ref == $commit)' >/dev/null
}
cove_ingest_file() { # site route source file [options-json]
  local site="$1" route="$2" source="$3" file="$4" options="${5:-null}" id status
  id="$(curl -fsS -b "$JAR" -H "X-Cove-Site: $site" -H "X-CSRF-Token: $(cove_csrf)" \
        --form-string "manifest={\"sourceCode\":\"$source\",\"options\":$options}" -F "file=@$file" \
        "$COVE_URL/api/v1/ingest/$route" | jq -r .id)"
  status="$(cove_wait_import "$site" "$id" 'succeeded|partial')" || { echo "  ingest $id: $status"; cove_get "$site" "/api/v1/imports/$id" | jq -c .failure; return 1; }
  printf '  %-44s %s %s %s\n' "$(basename "$(dirname "$file")")/$(basename "$file")" "$id" "$status" "$(cove_get "$site" "/api/v1/imports/$id" | jq -c '.counts')"
}
