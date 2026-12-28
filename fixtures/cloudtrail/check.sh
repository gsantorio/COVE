#!/usr/bin/env bash
# Regenerates the cloudtrail fixtures into a temporary directory and compares them byte for byte with the checked-in files.
set -euo pipefail
cd "$(dirname "$0")"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
python3 generate.py --out "$work"
diff -r -x generate.py -x check.sh -x README.md -x __pycache__ "$work" .
echo "cloudtrail fixtures: ok"
