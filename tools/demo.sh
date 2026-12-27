#!/usr/bin/env bash
# Starts the synthetic demo and imports the Payroll fixtures through the normal pipeline (API -> queue -> worker).
# Nothing is inserted directly into the database and no totals are precomputed.
set -euo pipefail
cd "$(dirname "$0")/.."
[ -f .local/demo.env ] && [ -s .local/secrets/postgres_password ] || { echo "demo: run 'make setup' first." >&2; exit 1; }
port="$(sed -n 's/^COVE_HTTP_PORT=//p' .local/demo.env)"; export COVE_URL="http://127.0.0.1:${port:-8080}"

echo "== starting the stack"
tools/compose.sh up -d --build --quiet-pull --remove-orphans 2>&1 | grep -Ev '^\s*$|Container .* (Running|Created|Started|Starting|Waiting|Healthy|Exited|Creating|Recreate|Recreated)|Network|Volume|Image|Building|Built|^#|resolving' || true
echo "== waiting for readiness"
for i in $(seq 1 120); do
  if curl -fsS -m 3 "$COVE_URL/health/ready" >/dev/null 2>&1; then break; fi
  [ "$i" = 120 ] && { echo "demo: the API did not become ready. See 'tools/compose.sh logs api migrate seed'." >&2; exit 1; }
  sleep 1
done

tools/sample-data.sh

echo
echo "COVE demo is running:  $COVE_URL"
echo "Sign in on the page with a synthetic user, for example:"
echo "  Ana Reyes (analyst, west)      Eli Novak (analyst, east)      Morgan Hale (executive viewer, west)"
echo "Run with COVE_DEMO_STAGE=b (recorded change, verified closure) or =c (late evidence, then regression) to play the later Payroll stages."
echo "All data is fictional (example.test). Stop with 'make stop'; volumes and evidence are kept."
