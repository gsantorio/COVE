#!/usr/bin/env bash
# Checks prerequisites, architecture, configuration, storage, ports and external dependencies.
# Prints names and states only, never secret values.
set -uo pipefail
cd "$(dirname "$0")/.."
fail=0; warn=0
ok(){ printf '  ok    %s\n' "$1"; }
bad(){ printf '  FAIL  %s\n' "$1"; fail=$((fail+1)); }
note(){ printf '  warn  %s\n' "$1"; warn=$((warn+1)); }
need(){ if command -v "$1" >/dev/null 2>&1; then ok "$1 present ($("$@" 2>&1 | head -1))"; else bad "$1 missing"; fi; }
opt(){ if command -v "$1" >/dev/null 2>&1; then ok "$1 present"; else note "$1 missing ($2)"; fi; }

echo "Host"
arch="$(uname -m)"
[ "$arch" = "x86_64" ] && ok "architecture x86_64" || note "architecture $arch: COVE has only been run on x86_64"
mem_kb="$(awk '/MemTotal/{print $2}' /proc/meminfo 2>/dev/null || echo 0)"
[ "$mem_kb" -ge 3800000 ] && ok "memory $((mem_kb/1024/1024)) GiB" || note "memory below 4 GiB: building the image needs more than running it"
free_kb="$(df -Pk . | awk 'NR==2{print $4}')"
[ "$free_kb" -ge 10485760 ] && ok "free storage $((free_kb/1024/1024)) GiB" || bad "less than 10 GiB free in $(pwd)"

echo "Tools"
need docker --version
if docker compose version >/dev/null 2>&1; then ok "docker compose present"; else bad "docker compose plugin missing"; fi
if docker info >/dev/null 2>&1; then ok "docker daemon reachable"; else bad "docker daemon not reachable"; fi
need dotnet --version
want_sdk="$(sed -n 's/.*"version": *"\([^"]*\)".*/\1/p' global.json)"
dotnet --list-sdks 2>/dev/null | grep -q "^${want_sdk%.*}" && ok ".NET SDK matches global.json band ($want_sdk)" || bad ".NET SDK $want_sdk band not installed"
need node --version
need make --version
need jq --version
need gitleaks version
opt helm "needed for make cluster-test"
opt kubectl "needed for make cluster-test"
opt kind "needed for make cluster-test"

echo "Configuration"
[ -f .local/demo.env ] && ok ".local/demo.env present" || note ".local/demo.env missing: run 'make setup'"
if [ -f .local/demo.env ]; then
  for s in postgres_password cove_db_password demo_token_key; do
    if [ -s ".local/secrets/$s" ]; then ok "secret file $s present"; else bad "secret file $s missing: run 'make setup'"; fi
  done
fi
if git ls-files --error-unmatch .env >/dev/null 2>&1; then bad ".env is tracked by Git"; else ok "no tracked .env"; fi

echo "Ports"
port="$(sed -n 's/^COVE_HTTP_PORT=//p' .local/demo.env 2>/dev/null)"; port="${port:-8080}"
if (ss -ltnH 2>/dev/null || true) | awk '{print $4}' | grep -Eq "[:.]$port\$"; then
  if docker ps --format '{{.Names}}' 2>/dev/null | grep -q '^cove-'; then ok "port $port in use by the running COVE demo"; else bad "port $port already in use"; fi
else ok "port $port free"; fi

echo "External dependencies"
if git remote get-url origin >/dev/null 2>&1; then
  tools/verify-remote.sh >/dev/null 2>&1 && ok "private remote verified" || note "private remote not verified (offline or not signed in)"
else note "no Git remote: local-only fallback"; fi
docker image ls --format '{{.Repository}}' 2>/dev/null | grep -q '^postgres$' && ok "image postgres available locally" || note "image postgres not pulled yet"

echo
echo "doctor: $fail failure(s), $warn warning(s)"
[ "$fail" -eq 0 ]
