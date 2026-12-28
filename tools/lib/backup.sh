#!/usr/bin/env bash
# Shared by tools/backup.sh, tools/restore.sh and tools/restore-test.sh. Source this file. Requires docker, jq, openssl and GNU tar.
BK_MANIFEST=backup-manifest.json
BK_SIGNATURE=backup-manifest.sig
# shellcheck disable=SC2034 # read by the scripts that source this file
BK_MARKER=.cove-last-backup.json
BK_LIB="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"

bk_die() { echo "$BK_NAME: $*" >&2; exit 1; }
bk_ms() { date +%s%3N; }
bk_seconds() { awk -v ms="$1" 'BEGIN { printf "%.1f", ms / 1000 }'; }

# Keeps a container's image under a tag of our own, because rebuilding the application moves its tag and Docker may then drop the image
# while the container still uses it. Falls back to the current image of the same name. The name is fixed: Docker keeps the tag when it is
# the last one of an image a container uses, and the next run then moves it.
bk_pin_image() { # container tag
  docker tag "$(docker inspect -f '{{.Image}}' "$1")" "$2" 2>/dev/null || docker tag "$(docker inspect -f '{{.Config.Image}}' "$1")" "$2"
}

# Runs SQL from standard input as the server's administrator, over the container's own socket: no password is involved.
bk_sql() { # container database
  docker exec -i "$1" psql -X -q -A -t -v ON_ERROR_STOP=1 -U postgres -d "$2" -f -
}
# With a snapshot name, the state is the one that snapshot sees, whatever was written since.
bk_state() { # container database [snapshot]
  { echo "BEGIN ISOLATION LEVEL REPEATABLE READ READ ONLY;"
    [ -z "${3:-}" ] || echo "SET TRANSACTION SNAPSHOT '$3';"
    cat "$BK_LIB/backup-state.sql"
    echo "COMMIT;"
  } | bk_sql "$1" "$2" | LC_ALL=C sort
}

# Loads a database file into an empty database. Rights and row security name the roles cove_app, cove_reporting and
# cove_migrator, so those must exist first (dbsetup.sh makes them); a role that is missing stops the restore. All or nothing.
bk_load_database() { # container database < database.dump
  docker exec -i "$1" pg_restore -U postgres -d "$2" --exit-on-error --single-transaction
}

# The part of the state that must be the same after a restore, as canonical JSON.
bk_state_json() { # < state lines
  jq -RnS '[inputs | split("|")] as $l
    | ($l | map(select(.[0] == "migration"))[0][1]) as $migration
    | { migration: $migration,
        totals: ($l | map(select(.[0] == "total") | { (.[1]): (.[2] | tonumber) }) | add),
        sites: ($l | map(select(.[0] == "count")) | group_by(.[1]) | map({ code: .[0][1], rowCounts: (map({ (.[2]): (.[3] | tonumber) }) | add) })),
        open: ($l | map(select(.[0] == "open")) | group_by(.[1]) | map({ code: .[0][1], items: (map({ (.[2]): (.[3] | tonumber) }) | add) })),
        snapshots: ($l | map(select(.[0] == "snapshot") | { site: .[1], id: .[2], contentDigest: .[3], recomputedDigest: .[4] })),
        security: { tablesWithRowSecurity: ($l | map(select(.[0] == "security" and .[1] == "rowSecurity" and .[3] == "true")) | length),
                    policies: ($l | map(select(.[0] == "security" and .[1] == "policy")) | length),
                    grants: ($l | map(select(.[0] == "security" and (.[1] | test("grant"; "i")))) | length),
                    lines: ($l | map(select(.[0] == "security") | join("|"))) } }'
}
# "<TAB>"-separated digest, kind and path of every file the database refers to, from the state lines.
bk_references() { # < state lines
  awk -F'|' -v OFS='\t' '$1 == "reference" { print $4, $2, $3 }' | LC_ALL=C sort -t "$(printf '\t')" -k3,3
}

# "sha256<TAB><TAB>path" of every complete file that the database itself holds.
bk_stored() { # < state lines
  awk -F'|' -v OFS='\t' '$1 == "stored" { print $4, "", $3 }'
}
# How many references have no file with the digest recorded for them.
bk_unresolved() { # files.tsv references.tsv
  awk -F'\t' 'FILENAME == ARGV[1] { have[$3] = $1; next } have[$3] != $1 { n++ } END { print n + 0 }' "$1" "$2"
}
# One setting of a container, or nothing.
bk_setting() { # container name
  docker inspect -f '{{range .Config.Env}}{{println .}}{{end}}' "$1" | sed -n "s/^$2=//p" | tail -1
}

# "sha256<TAB>bytes<TAB>path" for every file in the given tar archives, in byte order of the path.
bk_list_objects() { # archive...
  local a
  for a in "$@"; do
    # shellcheck disable=SC2016 # expanded by the shell that tar starts for each member
    tar -xf "$a" --to-command='printf "%s\t%s\t%s\n" "$(sha256sum | cut -d" " -f1)" "$TAR_SIZE" "$TAR_FILENAME"'
  done | LC_ALL=C sort -t "$(printf '\t')" -k3,3
}

bk_public_fingerprint() { # public-key.pem -> sha256 of the SubjectPublicKeyInfo
  openssl pkey -pubin -in "$1" -outform DER 2>/dev/null | sha256sum | cut -d' ' -f1
}

bk_file_entry() { # path role -> manifest entry
  jq -n --arg n "$(basename "$1")" --arg r "$2" --arg s "$(sha256sum "$1" | cut -d' ' -f1)" --argjson b "$(stat -c %s "$1")" '{ name: $n, role: $r, bytes: $b, sha256: $s }'
}

# Refuses a backup unless the manifest was signed by the given key and every file is exactly what the manifest says.
# The key comes from the operator. Nothing inside the backup is trusted, so a key found there is never used.
bk_verify() { # directory public-key.pem  (returns 1 and says why)
  local dir="$1" key="$2" m="$1/$BK_MANIFEST" name bytes sha role
  [ -f "$m" ] && [ -f "$dir/$BK_SIGNATURE" ] || { echo "refused: the manifest or its signature is missing"; return 1; }
  openssl pkey -pubin -in "$key" -noout -text 2>/dev/null | grep -q 'secp384r1' || { echo "refused: the verification key is not a P-384 public key"; return 1; }
  openssl dgst -sha384 -verify "$key" -signature "$dir/$BK_SIGNATURE" "$m" >/dev/null 2>&1 || { echo "refused: the manifest signature does not verify with this key"; return 1; }
  # Version 3 (COVE 0.3.0) added the key ring. Version 2 has none.
  case "$(jq -r .schema "$m")" in cove.backup/2|cove.backup/3) ;; *) echo "refused: this is not a backup this version can read (manifest schema $(jq -r .schema "$m"))"; return 1 ;; esac
  [ "$(jq '([.files[].role] | sort) as $r | ($r - ["keyRing"]) == ["database","evidenceReports","evidenceStaged","objectList","referenceList"] and ($r | length) == ($r | unique | length) and (.schema == "cove.backup/3" or ($r | index("keyRing")) == null)' "$m")" = true ] || { echo "refused: the manifest does not list the expected files"; return 1; }
  while IFS=$'\t' read -r name role bytes sha; do
    [[ "$name" =~ ^[A-Za-z0-9][A-Za-z0-9._-]*$ ]] || { echo "refused: unsafe file name in the manifest"; return 1; }
    [ -f "$dir/$name" ] && [ ! -L "$dir/$name" ] || { echo "refused: $name is missing"; return 1; }
    [ "$(stat -c %s "$dir/$name")" = "$bytes" ] || { echo "refused: $name ($role) has a different size"; return 1; }
    [ "$(sha256sum "$dir/$name" | cut -d' ' -f1)" = "$sha" ] || { echo "refused: $name ($role) does not match its recorded SHA-256"; return 1; }
  done < <(jq -r '.files[] | [.name, .role, .bytes, .sha256] | @tsv' "$m")
  [ "$(sha256sum "$dir/evidence-objects.tsv" | cut -d' ' -f1)" = "$(jq -r .evidence.objectListSha256 "$m")" ] || { echo "refused: the object list does not match its digest"; return 1; }
  echo "verified: signature by key $(jq -r .signing.keyId "$m" | cut -c1-16)..., $(jq '.files | length' "$m") files, $(jq .evidence.objectCount "$m") evidence objects"
}

# Compares a restored database with the signed manifest, part by part. Prints one line for each; returns 1 on a difference.
# 'security' is row-level security, policies, triggers, functions and the rights of cove_app.
bk_compare_state() { # state.json manifest
  local part bad=0
  for part in migration totals sites open snapshots security; do
    if cmp -s <(jq -S ".$part" "$1") <(jq -S "if \"$part\" == \"migration\" then .application.migration else .$part end" "$2"); then echo "  same: $part"
    else echo "  DIFFERENT: $part"; bad=1; fi
  done
  return $bad
}
