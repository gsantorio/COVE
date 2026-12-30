#!/usr/bin/env bash
# Verifies that every push URL targets this repository, known by its ID, and that it is not a fork. Run before each push.
set -euo pipefail
export GH_HOST=github.com
expected_repo="gsantorio/COVE"
expected_id="1518083022"
cd "$(dirname "$0")/.."
urls="$(git remote -v | awk '$3=="(push)"{print $2}' | sort -u)"
[ -n "$urls" ] || { echo "verify-remote: no push remote configured" >&2; exit 1; }
while read -r url; do
  case "$url" in
    https://github.com/$expected_repo.git|https://github.com/$expected_repo|git@github.com:$expected_repo.git) ;;
    *) echo "verify-remote: unexpected push URL: $url" >&2; exit 1 ;;
  esac
done <<<"$urls"
state="$(gh api "repos/$expected_repo" --jq '[(.id|tostring),.full_name,(.fork|tostring),.visibility] | join(" ")')"
want="$expected_id $expected_repo false"
if [ "${state% *}" != "$want" ]; then
  echo "verify-remote: destination check failed. got: '$state' want: '$want <visibility>'" >&2
  exit 1
fi
echo "verify-remote: ok ($state)"
