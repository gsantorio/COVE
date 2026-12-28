#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
echo "== restore (locked)";   dotnet restore Cove.sln --locked-mode
echo "== format check";       dotnet format Cove.sln --verify-no-changes --no-restore
echo "== build";              dotnet build Cove.sln -c Release --no-restore -warnaserror
echo "== unit, schema and connector tests"
dotnet test Cove.sln -c Release --no-build --filter "Category!=Integration" --logger "trx" --results-directory artifacts/test-results
if [ -f src/Cove.Web/package.json ]; then
  echo "== web"; (cd src/Cove.Web && npm ci --no-audit --no-fund && npm run lint && npm run typecheck && npm run check:api && npm test -- --run && npm run build)
fi
if [ -x tools/check-contracts.sh ]; then echo "== contracts"; tools/check-contracts.sh; fi
echo "== fixtures are reproducible"; fixtures/payroll/check.sh
fixtures/tenable/check.sh
fixtures/cyclonedx/check.sh
fixtures/adcs/check.sh
fixtures/sccm/check.sh
fixtures/osquery/check.sh
fixtures/defender/check.sh
fixtures/facts/check.sh
fixtures/vpn/check.sh
fixtures/identity/check.sh
fixtures/tls-tools/check.sh
fixtures/cloudtrail/check.sh
fixtures/sshd/check.sh
fixtures/key-lists/check.sh
echo "== alert rules";        python3 deploy/observability/check_alerts.py
echo "== secret scan";        tools/secret-scan.sh
echo "verify: ok"
