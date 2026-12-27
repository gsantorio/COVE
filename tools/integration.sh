#!/usr/bin/env bash
# Integration tests against real PostgreSQL in disposable containers.
# The connector that reads a Cipherazzi Relay database is tested against SQL Server, the only server such a database runs on. That
# image has its own license: those tests run only when the person who starts them has accepted it (COVE_ACCEPT_MSSQL_EULA=Y).
set -euo pipefail
cd "$(dirname "$0")/.."
# An acceptance that 'make setup' of COVE 0.1 recorded still counts.
if [ -z "${COVE_ACCEPT_MSSQL_EULA:-}" ] && grep -q '^ACCEPT_EULA=Y$' .local/demo.env 2>/dev/null; then export COVE_ACCEPT_MSSQL_EULA=Y; fi
dotnet build Cove.sln -c Release -warnaserror -v q --nologo | tail -3
dotnet test tests/Cove.IntegrationTests -c Release --no-build --filter "Category=Integration" --logger "trx;LogFileName=integration.trx" --results-directory artifacts/test-results
if [ "${COVE_ACCEPT_MSSQL_EULA:-}" = "Y" ]; then
  dotnet test tests/Cove.RelayTests -c Release --no-build --filter "Category=Integration" --logger "trx;LogFileName=relay.trx" --results-directory artifacts/test-results
else
  echo "integration: SKIPPED the Relay connector's tests. They need the SQL Server Developer license: read https://go.microsoft.com/fwlink/?linkid=857698 and set COVE_ACCEPT_MSSQL_EULA=Y to run them."
fi
tools/test-scan-diver.sh
tools/test-forward-diver.sh
echo "integration: ok"
