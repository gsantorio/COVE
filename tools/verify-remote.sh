#!/usr/bin/env bash
# Verifies that every push URL targets the recorded private repository. Run before each push.
set -euo pipefail
export GH_HOST=github.com
expected_repo="gsantorio/COVE"
expected_id="1507909086"
cd "$(dirname "$0")/.."
urls="$(git remote -v | awk '$3=="(push)"{print $2}' | sort -u)"
[ -n "$urls" ] || { echo "verify-remote: no push remote configured" >&2; exit 1; }
while read -r url; do
  case "$url" in
    https://github.com/$expected_repo.git|https://github.com/$expected_repo|git@github.com:$expected_repo.git) ;;
    *) echo "verify-remote: unexpected push URL: $url" >&2; exit 1 ;;
  esac
done <<<"$urls"
state="$(gh api "repos/$expected_repo" --jq '[(.id|tostring),.full_name,.visibility,(.private|tostring),(.fork|tostring)] | join(" ")')"
want="$expected_id $expected_repo private true false"
if [ "$state" != "$want" ]; then
  echo "verify-remote: destination check failed. got: '$state' want: '$want'" >&2
  exit 1
fi
echo "verify-remote: ok ($want)"
