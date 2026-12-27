#!/usr/bin/env bash
# Stops the demo. Volumes (database, queue, evidence, session keys) are kept.
set -euo pipefail
cd "$(dirname "$0")/.."
tools/compose.sh stop
echo "stop: containers stopped; volumes retained. Remove everything with 'tools/compose.sh down -v' (destroys demo data)."
