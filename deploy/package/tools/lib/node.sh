#!/usr/bin/env bash
# Shared by install.sh and ./cove: addresses, settings for several machines, and the join file that carries what another machine needs to run COVE.
# Source this file. The caller sets APP_IMAGE.
#
# The join file is text:
#   COVE join file 1 / version ... / salt ... check ... / the encrypted content in base64 / mac ... / sha256 ...
# Two keys come from the code with PBKDF2 (SHA-512, 600,000 rounds), each with its own random salt: one encrypts the
# content (AES-256-CTR), one authenticates everything above the 'mac' line (HMAC-SHA-256, encrypt-then-MAC).
#   sha256  needs no code: a file that was damaged on the way is noticed before anyone types one.
#   check   tells a wrong code from a changed file. It comes from the same derivation and gives nothing else away.
# 'openssl enc' has no authenticated mode, and 'openssl dgst' takes a key only on its command line, where anyone on the
# machine can read it in 'ps'. So the HMAC is put together here from plain SHA-256 (RFC 2104); tests/install/cluster.sh
# compares it with openssl's. Code and keys pass through pipes and the shell's own
# memory. Bash may also put a large text it hands to a program into a temporary file that only its user can read and that
# is deleted at once. None of them is on a command line.

boxed() { # runs a program of this machine, or the one in COVE's image when this machine has no openssl
  if command -v openssl >/dev/null 2>&1; then "$@"
  else docker run --rm -i --network none --read-only --tmpfs /tmp --cap-drop ALL --security-opt no-new-privileges --entrypoint "$1" "$APP_IMAGE" "${@:2}"; fi
}

is_ipv4() { # an address a machine can have, written the usual way
  local part parts
  [[ "$1" =~ ^([0-9]{1,3}\.){3}[0-9]{1,3}$ ]] || return 1
  IFS=. read -r -a parts <<< "$1"
  for part in "${parts[@]}"; do [ "$part" = "$((10#$part))" ] && [ "$part" -le 255 ] || return 1; done
  [ "${parts[0]}" -ge 1 ] && [ "${parts[0]}" != 127 ] && [ "${parts[0]}" -lt 224 ]
}

db_parameters() { # the list of database hosts -> what follows the login in the connection string of a machine without a database
  # The database must show a certificate of this installation's own authority, for the address it is reached by.
  printf ';SSL Mode=VerifyFull;Root Certificate=/run/cove/nodes/ca.crt'
  # Two: the one that accepts writes. A host that is gone must not take the usual 15 seconds of each attempt.
  case "$1" in *,*) printf ';Target Session Attributes=primary;Timeout=5' ;; esac
}
pair_compose() { local v; v="$(docker compose version --short 2>/dev/null)"; [ "$(printf '%s\n2.24.4\n' "${v#v}" | sort -V | head -1)" = 2.24.4 ]; }   # its files need this version or a later one
env_set() { # KEY=VALUE... : changes these lines of ./.env, or adds them
  local pair key
  cp -p .env .env.new
  for pair in "$@"; do
    key="${pair%%=*}"
    if grep -q "^$key=" .env.new; then K="$key" V="$pair" awk 'index($0, ENVIRON["K"] "=") == 1 { $0 = ENVIRON["V"] } 1' .env.new > .env.edit && cat .env.edit > .env.new
    else printf '%s\n' "$pair" >> .env.new; fi
  done
  rm -f .env.edit; mv .env.new .env
}

JOIN_FIRST_LINE="COVE join file 1"

# 25 characters of 32 = 125 bits from the system's random source. No I, L, O or U, so nothing looks like something else.
join_code() {
  local alphabet=0123456789ABCDEFGHJKMNPQRSTVWXYZ n i=0 out=""
  for n in $(od -An -v -tu1 -N25 /dev/urandom); do
    if [ "$i" -gt 0 ] && [ $((i % 5)) = 0 ]; then out+=-; fi
    out+="${alphabet:$((n & 31)):1}"; i=$((i + 1))
  done
  [ "$i" = 25 ] && printf '%s' "$out"
}
join_code_clean() { # what a person typed -> the 25 characters. Letter case, spaces and hyphens do not matter.
  local code="${1^^}"
  code="${code//[^0-9A-Z]/}"; code="${code//O/0}"; code="${code//[IL]/1}"
  printf '%s' "$code"
}

# Runs in 'sh' of this machine or of COVE's image. Standard input: the code on one line, then the content (seal) or the
# join file (open). Exit codes of open: 4 wrong code, 5 changed.
# shellcheck disable=SC2016 # expanded by the inner shell
JOIN_SCRIPT='
set -eu
IFS= read -r code
derive() { openssl enc -aes-256-ctr -pbkdf2 -iter 600000 -md sha512 -S "$1" -P -pass fd:3 3<<K
$code
K
}
part() { printf "%s\n" "$derived" | sed -n "s/^$1 *= *//p" | tr A-F a-f; }
crypt() { openssl enc -aes-256-ctr -pbkdf2 -iter 600000 -md sha512 -a "$@" -pass fd:3 3<<K
$code
K
}
bytes() { # hex, number to XOR each byte with, length to fill up to
  hex=$1; n=0
  while [ -n "$hex" ] || [ "$n" -lt "$3" ]; do
    if [ -n "$hex" ]; then byte=${hex%"${hex#??}"}; hex=${hex#??}; else byte=00; fi
    printf "\\$(printf %03o $((0x$byte ^ $2)))"; n=$((n + 1))
  done
}
sha() { openssl dgst -sha256 -r | cut -d" " -f1; }
hmac() { inner=$({ bytes "$1" 54 64; cat; } | sha); { bytes "$1" 92 64; bytes "$inner" 0 0; } | sha; }
case "$1" in
  seal)
    salt=$(openssl rand -hex 8); derived=$(derive "$salt"); key=$(part key); check=$(part iv)
    [ ${#key} = 64 ] && [ ${#check} = 32 ]
    body=$(crypt -e -salt)
    text="$2
version $3
salt $salt check $check
$body"
    text="$text
mac $(printf "%s\n" "$text" | hmac "$key")"
    printf "%s\nsha256 %s\n" "$text" "$(printf "%s\n" "$text" | sha)" ;;
  open)
    file=$(cat)
    salt=$(printf "%s\n" "$file" | sed -n "3s/^salt \([0-9a-f]\{16\}\) check .*/\1/p"); [ -n "$salt" ] || exit 5
    derived=$(derive "$salt"); key=$(part key); check=$(part iv)
    [ ${#key} = 64 ] || exit 1
    [ "$(printf "%s\n" "$file" | sed -n "3s/.* check //p")" = "$check" ] || exit 4
    [ "$(printf "%s\n" "$file" | sed -n "s/^mac //p")" = "$(printf "%s\n" "$file" | sed "/^mac /,\$d" | hmac "$key")" ] || exit 5
    printf "%s\n" "$file" | sed "1,3d; /^mac /,\$d" | crypt -d ;;
  hmac) hmac "$code" ;;   # for the test: key in hex on the first line, then the message
esac'

join_seal() { # code, version < content > join file
  { printf '%s\n' "$1"; cat; } | boxed sh -c "$JOIN_SCRIPT" join seal "$JOIN_FIRST_LINE" "$2"
}
join_open() { # code, join file -> the content. 4: wrong code, 5: the file was changed
  { printf '%s\n' "$1"; cat "$2"; } | boxed sh -c "$JOIN_SCRIPT" join open
}
join_check() { # join file -> nothing, or what is wrong with it. Needs no code.
  local said
  [ -f "$1" ] && [ -r "$1" ] || { echo "That file was not found or cannot be read: $1"; return 1; }
  [ "$(head -c 200 "$1" | tr -d '\0' | head -1)" = "$JOIN_FIRST_LINE" ] || { echo "$1 is not a join file. Make one on the first machine: ./cove node invite --address THIS-MACHINE"; return 1; }
  said="$(sed -n 's/^sha256 //p' "$1")"
  [ -n "$said" ] && [ "$(sed '/^sha256 /,$d' "$1" | sha256sum | cut -d' ' -f1)" = "$said" ] \
    || { echo "The join file is damaged or was changed. Copy it again from the first machine, or make a new one."; return 1; }
}
