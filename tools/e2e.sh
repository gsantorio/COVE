#!/usr/bin/env bash
# Browser and API workflow against the running demo, then every page at every screen size. Starts the demo if needed
# and takes it through every stage.
set -euo pipefail
cd "$(dirname "$0")/.."
port="$(sed -n 's/^COVE_HTTP_PORT=//p' .local/demo.env 2>/dev/null)"; export COVE_URL="http://127.0.0.1:${port:-8080}"
# The checks cover the whole Payroll story (baseline, recorded change, regression), so the demo is taken through
# its last stage first. Every step is idempotent: running it again changes nothing.
COVE_DEMO_STAGE=c tools/demo.sh >/dev/null
(cd tests/e2e && npm ci --no-audit --no-fund >/dev/null && npx playwright install chromium >/dev/null && node smoke.mjs ../../artifacts/e2e && node layout.mjs)
echo "e2e: ok (screenshots of synthetic data in artifacts/e2e)"
