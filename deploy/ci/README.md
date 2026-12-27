# CI definitions (held back)

`github/ci.yml` is the private CI workflow. It is **not active**: the owner chose to keep CI out of GitHub for now, and the push credential lacks the `workflow` scope. To activate later:

1. Owner grants the scope: `gh auth refresh -h github.com -s workflow`.
2. `mkdir -p .github/workflows && git mv deploy/ci/github/ci.yml .github/workflows/ci.yml`, commit, `tools/verify-remote.sh`, push.

Until then `make verify` and `make integration` are run locally and their results recorded in `docs/build-status.md`.
