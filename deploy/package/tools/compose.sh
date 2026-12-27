#!/usr/bin/env bash
# Runs docker compose for this installation: its folder holds the settings (.env) and names the files to combine.
set -euo pipefail
cd "$(dirname "$0")/.."
[ -f .env ] || { echo "This folder holds no COVE installation (no .env). Run install.sh from the package." >&2; exit 1; }
exec docker compose "$@"
