#!/usr/bin/env bash
# Runs docker compose with the operator's local environment file.
set -euo pipefail
cd "$(dirname "$0")/.."
[ -f .local/demo.env ] || { echo "Run 'make setup' first." >&2; exit 1; }
exec docker compose --env-file .local/demo.env "$@"
