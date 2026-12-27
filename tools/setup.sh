#!/usr/bin/env bash
# One-time local setup. Generates secrets outside tracked files. Safe to run again: it keeps what is there.
set -euo pipefail
cd "$(dirname "$0")/.."
umask 077
mkdir -p .local/secrets .local/connection-keys && chmod 700 .local .local/secrets
gen(){ [ -s ".local/secrets/$1" ] || { head -c 48 /dev/urandom | base64 | tr -dc 'A-Za-z0-9' | head -c 32 > ".local/secrets/$1"; chmod 644 ".local/secrets/$1"; echo "setup: generated $1"; }; }
gen postgres_password; gen cove_db_password; gen cove_migrator_password; gen demo_token_key
if [ ! -f .local/demo.env ]; then
  { echo "COVE_ENVIRONMENT=Demo"; echo "COVE_HTTP_PORT=8080"; } > .local/demo.env
  chmod 600 .local/demo.env
  echo "setup: wrote .local/demo.env"
fi
echo "setup: done"
