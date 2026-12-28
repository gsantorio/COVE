#!/usr/bin/env bash
# Builds the offline package of a release, or checks one.
#
#   tools/offline-bundle.sh build  <output-dir> [--sign-key <private-key.pem>]
#   tools/offline-bundle.sh verify <unpacked-package-dir> [--public-key <public-key.pem>]
#
# 'build' writes cove-<version>-offline.tar, which unpacks to cove-<version>/ and holds everything for a machine:
# COVE's image, the PostgreSQL image, the installer, and the Helm chart for Kubernetes. Next to it: SHA256SUMS.
# The package holds no secret, no trust store and no signing key: the installer generates passwords on the destination
# machine. The signature is made with OpenSSL (ECDSA with SHA-384, a classical algorithm) using a key kept outside the
# repository; without --sign-key the package is unsigned and says so.
set -euo pipefail
cd "$(dirname "$0")/.."
export PATH="/usr/local/bin:/usr/local/dotnet:$PATH"
die() { echo "offline-bundle: $*" >&2; exit 1; }
mode="${1:-}"; dir="${2:-}"; shift 2 2>/dev/null || true
[ -n "$mode" ] && [ -n "$dir" ] || die "usage: build <output-dir> [--sign-key key.pem] | verify <package-dir> [--public-key key.pem]"
key=""; pub=""
while [ $# -gt 0 ]; do
  case "$1" in
    --sign-key) key="${2:-}"; shift 2 ;;
    --public-key) pub="${2:-}"; shift 2 ;;
    *) die "unknown argument $1" ;;
  esac
done

if [ "$mode" = verify ]; then
  [ -x "$dir/install.sh" ] || die "$dir is not an unpacked COVE package"
  if [ -n "$pub" ]; then exec "$dir/install.sh" verify --public-key "$pub"; else exec "$dir/install.sh" verify; fi
fi

[ "$mode" = build ] || die "unknown mode $mode"
[ ! -e "$dir" ] || [ -z "$(ls -A "$dir" 2>/dev/null)" ] || die "$dir exists and is not empty"
[ -z "$key" ] || [ -f "$key" ] || die "signing key $key not found"
[ -d deploy/helm/cove ] || die "the Helm chart is missing"
[ -z "$(git status --porcelain)" ] || die "the working tree has uncommitted changes; a package is built from a commit"
for t in docker dotnet jq helm gzip tar sha256sum curl; do command -v "$t" >/dev/null || die "$t is required"; done
version="$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' Directory.Build.props)"
[[ "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || die "Directory.Build.props does not hold a plain version"
[ "$version" = "$(sed -n 's/^appVersion: *"\(.*\)"/\1/p' deploy/helm/cove/Chart.yaml)" ] || die "the chart's appVersion differs from the version in Directory.Build.props"
commit="$(git rev-parse HEAD)"; short="$(git rev-parse --short=12 HEAD)"
mkdir -p "$dir"; out="$(cd "$dir" && pwd)"; name="cove-$version"; stage="$out/.stage/$name"
trap 'rm -rf "$out/.stage"' EXIT
mkdir -p "$stage"/{images,chart,contracts,migrations,docs,tools/lib,bin,licenses/jq,licenses/postgresql,licenses/ccadb,fixtures}
compress() { if command -v pigz >/dev/null; then pigz -6; else gzip -6; fi; }
lock() { grep -E "^$1" deploy/compose/images.lock | head -1; }

echo "== building the application image cove/app:$version"
app="cove/app:$version"
docker build -q --provenance=false --sbom=false -t "$app" -f deploy/images/Dockerfile . >/dev/null
docker save "$app" | compress > "$stage/images/cove-app.tar.gz"

db_source="$(lock 'postgres:')"
[[ "$db_source" == *@sha256:* ]] || die "deploy/compose/images.lock does not name PostgreSQL by digest"
db="cove/$(sed 's/@.*//' <<< "$db_source")-$(echo "${db_source##*sha256:}" | cut -c1-12)"   # cove/postgres:18-<digest start>
echo "== the database image $db"
docker image inspect "$db_source" >/dev/null 2>&1 || docker pull -q --platform linux/amd64 "$db_source" >/dev/null || die "image $db_source is not available"
docker tag "$db_source" "$db"
docker save "$db" | compress > "$stage/images/postgres.tar.gz"
printf 'COVE_APP_IMAGE=%s\nCOVE_DB_IMAGE=%s\nCOVE_DB_SOURCE=%s\n' "$app" "$db" "$db_source" > "$stage/images.env"
# PostgreSQL's license text as the image carries it. The other programs in the image keep theirs in /usr/share/doc there.
for f in postgresql-18 postgresql-client-18; do
  docker run --rm --network none --entrypoint cat "$db_source" "/usr/share/doc/$f/copyright" > "$stage/licenses/postgresql/$f.txt"
  grep -q 'License: PostgreSQL' "$stage/licenses/postgresql/$f.txt" || die "the PostgreSQL image no longer carries its license text where expected"
done

echo "== installer, compose files, tools, sample data"
cp deploy/package/{install.sh,cove,compose.yaml,compose.database.yaml,compose.external.yaml,compose.builtin.yaml,compose.local.yaml,compose.production.yaml,compose.several.yaml,compose.pair.yaml,compose.joined.yaml,dbsetup.sh,dbshare.sh,answers.example.env} "$stage/"
cp deploy/package/tools/compose.sh tools/backup.sh tools/restore.sh tools/sample-data.sh "$stage/tools/"
cp tools/lib/api.sh tools/lib/backup.sh tools/lib/backup-state.sql deploy/package/tools/lib/node.sh "$stage/tools/lib/"
chmod 755 "$stage"/{install.sh,cove,dbsetup.sh,dbshare.sh} "$stage"/tools/*.sh
printf '%s\n' "$version" > "$stage/VERSION"
cp LICENSE "$stage/LICENSE"
# The application holds the list of public roots from the CCADB, whose license asks for its text.
cp src/Cove.Data/Certificates/CDLA-Permissive-2.0.txt "$stage/licenses/ccadb/"
# Only the files the sample loader reads.
for f in $(grep -o 'fixtures/[A-Za-z0-9/._-]*' tools/sample-data.sh | sort -u); do
  mkdir -p "$stage/$(dirname "$f")"; cp -r "$f" "$stage/$(dirname "$f")/"
done

# jq: the sample loader and the backup need it, and an offline machine may not have it. Pinned by checksum.
jq_version=1.8.1; jq_sha=020468de7539ce70ef1bceaf7cde2e8c4f2ca6c3afb84642aabc5c97d9fc2a0d
cache=.local/cache; mkdir -p "$cache"
[ -f "$cache/jq-$jq_version-linux-amd64" ] || curl -fsSL -o "$cache/jq-$jq_version-linux-amd64" "https://github.com/jqlang/jq/releases/download/jq-$jq_version/jq-linux-amd64"
[ -f "$cache/jq-$jq_version-COPYING" ] || curl -fsSL -o "$cache/jq-$jq_version-COPYING" "https://raw.githubusercontent.com/jqlang/jq/jq-$jq_version/COPYING"
echo "$jq_sha  $cache/jq-$jq_version-linux-amd64" | sha256sum --quiet -c - || die "the cached jq does not match its pinned checksum"
install -m 755 "$cache/jq-$jq_version-linux-amd64" "$stage/bin/jq"
cp "$cache/jq-$jq_version-COPYING" "$stage/licenses/jq/COPYING"

echo "== chart, contracts, migration script, guides"
helm lint deploy/helm/cove -f deploy/helm/cove/examples/disconnected.yaml >/dev/null || die "helm lint failed"
helm package deploy/helm/cove -d "$stage/chart" >/dev/null
[ ! -d deploy/helm/cove/examples ] || cp -r deploy/helm/cove/examples "$stage/chart/examples"
cp -r contracts/. "$stage/contracts/"
# A fresh checkout has neither the tool nor the packages yet.
{ dotnet tool restore && dotnet restore src/Cove.Api && dotnet ef migrations script --idempotent --project src/Cove.Data --startup-project src/Cove.Api -o "$stage/migrations/cove-idempotent.sql"; } > "$out/.stage/ef.log" 2>&1 \
  || { tail -5 "$out/.stage/ef.log" >&2; die "could not write the migration script"; }
for d in docs/operations docs/runbooks; do [ ! -d "$d" ] || cp -r "$d" "$stage/docs/"; done
cp docs/offline-packages.md docs/dependencies.md "$stage/docs/"
[ ! -d deploy/observability ] || cp -r deploy/observability "$stage/observability"
# The install guide sits at the top of the package; its links then need the folder in front.
sed -E 's#\]\(([a-z0-9-]+\.md)#](docs/operations/\1#g; s#\]\(\.\./#](docs/#g' docs/operations/offline-install.md > "$stage/INSTALL.md"

sums() { (cd "$1" && find . -type f ! -name SHA256SUMS ! -name SHA256SUMS.sig -print0 | LC_ALL=C sort -z | xargs -0 sha256sum); }
echo "== packing"
jq -n --arg version "$version" --arg commit "$commit" --arg app "$app" --arg db "$db" --arg dbs "$db_source" --arg built "$(date -u +%Y-%m-%dT%H:%M:%SZ)" \
      --arg dbv "$(docker run --rm --network none --entrypoint postgres "$db_source" --version)" --arg chart "$(cd "$stage/chart" && echo cove-*.tgz)" \
      --arg signed "$([ -n "$key" ] && echo true || echo false)" --arg jq "jq $jq_version (MIT), sha256 $jq_sha" '{
  schema: "cove.install-bundle/3", version: $version, commit: $commit, builtAt: $built,
  applicationImage: { reference: $app, file: "images/cove-app.tar.gz" },
  databaseImage: { reference: $db, source: $dbs, version: $dbv, file: "images/postgres.tar.gz", license: "PostgreSQL License: licenses/postgresql/" },
  installer: "install.sh (one machine or several, Docker Compose); INSTALL.md",
  chart: ("chart/" + $chart), migrationScript: "migrations/cove-idempotent.sql",
  tools: [$jq],
  fonts: "none required: reports are written with the base PDF fonts and no font files",
  trustBundle: "not included: passwords are generated on the destination machine; the operator supplies certificates, CA files and the client secret there",
  signature: (if $signed == "true" then "SHA256SUMS.sig: ECDSA with SHA-384 over SHA256SUMS (classical algorithm)" else "none: unsigned package" end)
}' > "$stage/MANIFEST.json"
sums "$stage" > "$stage/SHA256SUMS"
[ -z "$key" ] || openssl dgst -sha384 -sign "$key" -out "$stage/SHA256SUMS.sig" "$stage/SHA256SUMS"
tar -C "$out/.stage" --owner=0 --group=0 --numeric-owner -cf "$out/$name-offline.tar" "$name"
echo "   $name-offline.tar  $(du -h "$out/$name-offline.tar" | cut -f1)"
(cd "$out" && sha256sum "$name-offline.tar" > SHA256SUMS)
if [ -n "$key" ]; then
  openssl dgst -sha384 -sign "$key" -out "$out/SHA256SUMS.sig" "$out/SHA256SUMS"
  openssl pkey -in "$key" -pubout -out "$out/$name-release-public-key.pem"
fi
echo "offline-bundle: wrote $out ($([ -n "$key" ] && echo signed || echo UNSIGNED), version $version, commit $short)"
