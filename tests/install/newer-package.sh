#!/usr/bin/env bash
# Makes a package of a made-up later version, for the update in standby.sh: this commit with version 0.9.99 and one more
# change of the database, which adds an empty table. It is for tests only and must never be handed out.
#
#   tests/install/newer-package.sh <output-dir>
set -euo pipefail
out="${1:-}"; [ -n "$out" ] || { echo "usage: tests/install/newer-package.sh <output-dir>" >&2; exit 64; }
out="$(readlink -m "$out")"
cd "$(dirname "$0")/../.."; home="$PWD"
[ -z "$(git status --porcelain)" ] || { echo "the working tree has uncommitted changes" >&2; exit 1; }
copy="$(mktemp -d)"; trap 'cd "$home"; git worktree remove --force "$copy" >/dev/null 2>&1 || true; rm -rf "$copy"' EXIT
git worktree add -q --detach "$copy" HEAD
[ ! -d .local/cache ] || { mkdir -p "$copy/.local"; cp -r .local/cache "$copy/.local/"; }
cd "$copy"
sed -i 's:<Version>.*</Version>:<Version>0.9.99</Version>:' Directory.Build.props
sed -i 's/^appVersion:.*/appVersion: "0.9.99"/' deploy/helm/cove/Chart.yaml
cat > src/Cove.Data/Migrations/29991231235959_Later.cs <<'CS'
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Cove.Data.Migrations;

[DbContext(typeof(CoveDbContext))]
[Migration("29991231235959_Later")]
public sealed class Later : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("CREATE TABLE \"MadeUpLater\" (\"Id\" integer);");
}
CS
git add -A; git -c user.name=test -c user.email=test@example.test commit -qm "Made-up later version, for a test"
tools/offline-bundle.sh build "$out"
docker rmi cove/app:0.9.99 >/dev/null   # the package holds it
