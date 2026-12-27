#!/usr/bin/env bash
# Regenerates the CycloneDX and context fixtures into a temporary directory and compares them byte for byte with the checked-in files.
set -euo pipefail
cd "$(dirname "$0")/.."
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
for set in cyclonedx context; do
  python3 "$set/generate.py" --out "$work/$set"
  diff -r -x generate.py -x check.sh -x README.md -x __pycache__ "$work/$set" "$set"
done
echo "cyclonedx and context fixtures: ok"
