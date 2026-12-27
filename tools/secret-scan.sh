#!/usr/bin/env bash
# Scans the working tree and Git history for secrets. Findings fail the build; values are redacted.
set -euo pipefail
cd "$(dirname "$0")/.."
command -v gitleaks >/dev/null || { echo "secret-scan: gitleaks not installed (see docs/operations/local-setup.md)" >&2; exit 1; }
gitleaks dir . --redact --no-banner --config .gitleaks.toml
if git rev-parse --verify -q HEAD >/dev/null; then gitleaks git . --redact --no-banner --config .gitleaks.toml; fi
# Belt and braces: block tracked files that must never be committed.
bad="$(git ls-files -co --exclude-standard | grep -Ei '\.(pfx|p12|pem|key|pcap|pcapng|bak|mdf)$|(^|/)\.env$' || true)"
[ -z "$bad" ] || { echo "secret-scan: forbidden file types present:"; echo "$bad"; exit 1; }
echo "secret-scan: ok"
