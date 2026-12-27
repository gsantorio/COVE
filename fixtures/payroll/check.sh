#!/usr/bin/env bash
# Regenerates every fixture into a temporary directory and compares it byte for byte with the checked-in files.
set -euo pipefail
cd "$(dirname "$0")/.."
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
python3 payroll/generate.py --out "$work"
diff -r -x generate.py -x check.sh -x __pycache__ "$work/payroll" payroll
diff -r "$work/malformed" malformed
echo "fixtures: ok"
