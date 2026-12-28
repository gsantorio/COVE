#!/usr/bin/env bash
# Installs COVE on this machine from the offline package. Nothing is downloaded: every image is in the package.
#
#   ./install.sh                       asks a few questions, then installs
#   ./install.sh --config answers.env  installs without asking (see answers.example.env)
#   ./install.sh --join FILE           adds this machine to a COVE that already runs (several-machines.md)
#   ./install.sh check                 only checks this machine and the package
#   ./install.sh verify [--public-key release-key.pem]   only checks the package's files
#
# Options: --dir DIR (where COVE's settings live, default /opt/cove), --project NAME (default cove; a second
# installation on one machine needs its own folder and name), --reconfigure (ask again on a machine that already has
# COVE; data and passwords are kept), --skip-verify (do not check the package's files again).
# The full guide is INSTALL.md.
set -euo pipefail
PKG="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
umask 077

say() { printf '%s\n' "$*"; }
note() { printf '  %s\n' "$*"; }
die() { printf '\ninstall: %s\n' "$*" >&2; exit 1; }
step() { printf '\n== %s\n' "$*"; }
have() { command -v "$1" >/dev/null 2>&1; }

is_local() { case "$1" in localhost|127.*) return 0 ;; *) return 1 ;; esac; }
is_address() { [[ "$1" =~ ^([0-9]{1,3}\.){3}[0-9]{1,3}$ ]]; }

VERSION="$(cat "$PKG/VERSION" 2>/dev/null || true)"
[ -n "$VERSION" ] || die "this folder is not a COVE package (no VERSION file). Run install.sh from the unpacked package."

# ---------------------------------------------------------------------------------------------------------------
# Arguments
# ---------------------------------------------------------------------------------------------------------------
ACTION=install CONFIG="" DIR="" NAME="" RECONFIGURE=0 SKIP_VERIFY=0 PUBLIC_KEY="" JOIN=""
while [ $# -gt 0 ]; do
  case "$1" in
    check|verify) ACTION="$1"; shift ;;
    --config) CONFIG="${2:-}"; [ -n "$CONFIG" ] || die "--config needs a file."; shift 2 ;;
    --dir) DIR="${2:-}"; [ -n "$DIR" ] || die "--dir needs a folder."; shift 2 ;;
    --project) NAME="${2:-}"; [ -n "$NAME" ] || die "--project needs a name."; shift 2 ;;
    --public-key) PUBLIC_KEY="${2:-}"; [ -n "$PUBLIC_KEY" ] || die "--public-key needs a file."; shift 2 ;;
    --join) JOIN="${2:-}"; [ -n "$JOIN" ] || die "--join needs the join file from the other machine."; shift 2 ;;
    --reconfigure) RECONFIGURE=1; shift ;;
    --skip-verify) SKIP_VERIFY=1; shift ;;
    -h|--help|help) sed -n '2,14p' "${BASH_SOURCE[0]}" | sed 's/^# \{0,1\}//'; exit 0 ;;
    *) die "unknown argument '$1'. Try ./install.sh --help" ;;
  esac
done

# ---------------------------------------------------------------------------------------------------------------
# The package's own files
# ---------------------------------------------------------------------------------------------------------------
# Files someone may add next to the package without breaking it: an answers file and a log.
listed() { (cd "$PKG" && find . -type f ! -name SHA256SUMS ! -name SHA256SUMS.sig ! -name 'answers.env' ! -name 'install.log' -print0 | LC_ALL=C sort -z | xargs -0 -r printf '%s\n'); }

verify_package() {
  [ -f "$PKG/SHA256SUMS" ] || die "the package has no SHA256SUMS file. It is incomplete."
  have sha256sum || die "sha256sum is needed to check the package and was not found."
  if [ -n "$PUBLIC_KEY" ]; then
    have openssl || die "openssl is needed to check the signature and was not found."
    [ -f "$PKG/SHA256SUMS.sig" ] || die "a public key was given, but this package is not signed."
    openssl dgst -sha384 -verify "$PUBLIC_KEY" -signature "$PKG/SHA256SUMS.sig" "$PKG/SHA256SUMS" >/dev/null 2>&1 \
      || die "the signature does not match this public key. Do not install this package."
    say "signature: ok"
  elif [ -f "$PKG/SHA256SUMS.sig" ]; then
    say "signature: present, NOT checked (give --public-key release-key.pem to check it)"
  else
    say "signature: none (this package is not signed)"
  fi
  (cd "$PKG" && sha256sum --quiet -c SHA256SUMS) || die "a file in the package is damaged or was changed. Copy the package again."
  diff <(listed) <(awk '{ print $2 }' "$PKG/SHA256SUMS") >/dev/null \
    || die "the package holds a file its checksum list does not name, or lacks one it names. Unpack it again into an empty folder."
  say "checksums: ok ($(wc -l < "$PKG/SHA256SUMS") files)"
}

if [ "$ACTION" = verify ]; then verify_package; exit 0; fi

# shellcheck source=deploy/package/tools/lib/node.sh
source "$PKG/tools/lib/node.sh"

# ---------------------------------------------------------------------------------------------------------------
# This machine
# ---------------------------------------------------------------------------------------------------------------
manifest() { sed -n "s/^$1=//p" "$PKG/images.env" | head -1; }
APP_IMAGE="$(manifest COVE_APP_IMAGE)"; DB_IMAGE="$(manifest COVE_DB_IMAGE)"
[ -n "$APP_IMAGE" ] && [ -n "$DB_IMAGE" ] || die "the package's images.env is incomplete."

check_machine() {
  local problems=0 mem_kb free_kb root
  [ "$(uname -s)" = Linux ] || { note "NOT OK  this is not Linux. COVE's images are Linux images."; problems=1; }
  case "$(uname -m)" in x86_64|amd64) note "ok      64-bit Intel/AMD processor" ;; *) note "NOT OK  processor is $(uname -m); the images are for x86-64 only."; problems=1 ;; esac
  if ! have docker; then
    note "NOT OK  Docker was not found. Install Docker Engine with the Compose plugin first (INSTALL.md, 'Before you start')."; return 1
  fi
  if ! docker info >/dev/null 2>&1; then
    note "NOT OK  Docker is installed, but this account may not use it or it is not running. Try with sudo, or start Docker."; return 1
  fi
  note "ok      Docker $(docker version --format '{{.Server.Version}}' 2>/dev/null)"
  local compose; compose="$(docker compose version --short 2>/dev/null || true)"
  if [ -z "$compose" ]; then note "NOT OK  the Docker Compose plugin ('docker compose') was not found."; problems=1
  elif [ "${compose%%.*}" -lt 2 ] 2>/dev/null; then note "NOT OK  Docker Compose $compose is too old; version 2 or later is needed."; problems=1
  else note "ok      Docker Compose $compose"; fi
  mem_kb="$(awk '/^MemTotal:/ { print $2 }' /proc/meminfo 2>/dev/null || echo 0)"
  # Measured with tests/install/offline.sh: COVE with sample data uses about 700 MB of memory, and 2.6 GB of disk.
  if [ "$mem_kb" -lt 1900000 ]; then note "WARNING this machine has $((mem_kb / 1024)) MB of memory. 2 GB or more is advised; with less, COVE may be slow or fail to start."
  else note "ok      $(((mem_kb + 524288) / 1048576)) GB of memory"; fi
  root="$(docker info --format '{{.DockerRootDir}}' 2>/dev/null || echo /var/lib/docker)"
  free_kb="$(df -Pk "$root" 2>/dev/null | awk 'NR == 2 { print $4 }')"
  if [ -n "$free_kb" ] && [ "$free_kb" -lt 3000000 ]; then note "NOT OK  only $((free_kb / 1024 / 1024)) GB free where Docker keeps its data ($root). 3 GB or more is needed."; problems=1
  elif [ -n "$free_kb" ]; then note "ok      $((free_kb / 1024 / 1024)) GB free where Docker keeps its data"; fi
  return $problems
}

# ---------------------------------------------------------------------------------------------------------------
# Answers: from --config, from an earlier installation, or asked
# ---------------------------------------------------------------------------------------------------------------
declare -A CFG=() OLD=()
read_pairs() { # file array-name : KEY=VALUE lines, never run as a script
  local line key value; local -n into="$2"   # the caller's array
  while IFS= read -r line || [ -n "$line" ]; do
    line="${line%$'\r'}"
    [[ "$line" =~ ^[[:space:]]*(#|$) ]] && continue
    [[ "$line" =~ ^[[:space:]]*([A-Za-z_][A-Za-z0-9_]*)=(.*)$ ]] || die "$1: this line is not KEY=VALUE: $line"
    key="${BASH_REMATCH[1]}"; value="${BASH_REMATCH[2]}"
    value="${value#"${value%%[![:space:]]*}"}"; value="${value%"${value##*[![:space:]]}"}"
    if [[ "$value" =~ ^\"(.*)\"$ ]] || [[ "$value" =~ ^\'(.*)\'$ ]]; then value="${BASH_REMATCH[1]}"; fi
    # shellcheck disable=SC2034 # a reference to the array the caller named
    into["$key"]="$value"
  done < "$1"
}
if [ -n "$CONFIG" ]; then [ -f "$CONFIG" ] || die "the answers file $CONFIG was not found."; read_pairs "$CONFIG" CFG; fi
[ -z "$NAME" ] || CFG[PROJECT]="$NAME"
[ -z "$JOIN" ] || { CFG[MODE]="join"; CFG[JOIN_FILE]="$JOIN"; }
INTERACTIVE=0; if [ -z "$CONFIG" ] && [ -t 0 ]; then INTERACTIVE=1; fi

answer() { # KEY "question" default [validator]  -> prints the answer
  local key="$1" question="$2" default="${3:-}" check="${4:-}" value reason
  if [ -n "${CFG[$key]+x}" ]; then
    value="${CFG[$key]}"
    if [ -n "$check" ] && ! reason="$($check "$value")"; then die "answers file: $key: $reason"; fi
    printf '%s' "$value"; return
  fi
  if [ "$INTERACTIVE" = 0 ]; then
    if [ -n "$default" ]; then printf '%s' "$default"; return; fi
    printf '%s\n' "$key" >> "$MISSING_FILE"; return
  fi
  while :; do
    if [ -n "$default" ]; then printf '%s [%s]: ' "$question" "$default" > /dev/tty; else printf '%s: ' "$question" > /dev/tty; fi
    IFS= read -r value < /dev/tty || die "no answer."
    value="${value#"${value%%[![:space:]]*}"}"; value="${value%"${value##*[![:space:]]}"}"
    [ -n "$value" ] || value="$default"
    if [ -z "$value" ]; then printf '  An answer is needed.\n' > /dev/tty; continue; fi
    if [ -n "$check" ] && ! reason="$($check "$value")"; then printf '  %s\n' "$reason" > /dev/tty; continue; fi
    printf '%s' "$value"; return
  done
}
optional() { # KEY "question" [validator] [present value] [hint]  -> the answer, or nothing. Enter keeps the present value.
  local key="$1" question="$2" check="${3:-}" present="${4:-}" hint="${5:-Enter to skip}" value reason
  [ -z "$present" ] || hint="Enter keeps the present one"
  if [ -n "${CFG[$key]+x}" ]; then
    value="${CFG[$key]}"
    if [ -n "$value" ] && [ -n "$check" ] && ! reason="$($check "$value")"; then die "answers file: $key: $reason"; fi
    printf '%s' "$value"; return
  fi
  [ "$INTERACTIVE" = 1 ] || { printf '%s' "$present"; return 0; }
  while :; do
    printf '%s (%s): ' "$question" "$hint" > /dev/tty
    IFS= read -r value < /dev/tty || return 0
    value="${value#"${value%%[![:space:]]*}"}"; value="${value%"${value##*[![:space:]]}"}"
    if [ -n "$value" ] && [ -n "$check" ] && ! reason="$($check "$value")"; then printf '  %s\n' "$reason" > /dev/tty; continue; fi
    printf '%s' "${value:-$present}"; return
  done
}
setting() { # KEY default validator -> from the answers file, else the default; never asked on the screen
  local value="${CFG[$1]:-$2}" reason
  if ! reason="$($3 "$value")"; then die "answers file: $1: $reason"; fi
  printf '%s' "$value"
}
# The value of an installation that exists, so that --reconfigure offers what is there; else the default.
was() { printf '%s' "${OLD[$1]:-$2}"; }
WORK="$(mktemp -d)"; trap 'rm -rf "$WORK"' EXIT
MISSING_FILE="$WORK/missing"; : > "$MISSING_FILE"

# Validators print the reason and fail.
mode_of() { case "$1" in 1|sample) echo sample ;; 2|install|empty|production) echo install ;; 3|join) echo join ;; esac; }   # 'empty' and 'production' are the names of 0.2.0
v_mode() { [ -n "$(mode_of "$1")" ] || { echo "Choose 1, 2 or 3 (or sample, install, join)."; return 1; }; }
machines_of() { case "$1" in 1|one) echo one ;; 2|several) echo several ;; esac; }
v_machines() { [ -n "$(machines_of "$1")" ] || { echo "Choose 1 or 2 (or one, several)."; return 1; }; }
v_common() { v_host "$1" >/dev/null && ! is_local "$1" || { echo "Several machines need a name or address that other computers can use, for example cove.example.test."; return 1; }; }
role_of() { case "$1" in 1|run) echo run ;; 2|standby) echo standby ;; 3|both) echo both ;; esac; }
v_role() { [ -n "$(role_of "$1")" ] || { echo "Choose 1, 2 or 3 (or run, standby, both)."; return 1; }; }
v_node() { is_ipv4 "$1" || { echo "Give this machine's own IPv4 address, for example 192.0.2.11. The other machines and the load balancer reach it by that."; return 1; }; }
v_hosts() { # one address of a machine with a database, or two
  local host list; IFS=, read -r -a list <<< "$1"
  [ ${#list[@]} -ge 1 ] && [ ${#list[@]} -le 2 ] && [ "$(IFS=,; echo "${list[*]}")" = "$1" ] || return 1
  for host in "${list[@]}"; do is_ipv4 "$host" || return 1; done
}
v_number() { [[ "$1" =~ ^[0-9]{1,15}$ ]]; }
v_size() { [[ "$1" =~ ^[0-9]{1,9}(kB|MB|GB|TB)?$ ]]; }
v_join() { join_check "$1"; }
v_port() { [[ "$1" =~ ^[0-9]{1,5}$ ]] && [ "$1" -ge 1 ] && [ "$1" -le 65535 ] || { echo "A port is a number from 1 to 65535."; return 1; }; }
v_listen() { [[ "$1" =~ ^([0-9]{1,3}\.){3}[0-9]{1,3}$ ]] || { echo "Give an IPv4 address of this machine: 127.0.0.1 for this machine only, 0.0.0.0 for every address it has."; return 1; }; }
unsafe() { case "$1" in *[\'\"\\\$\`]*) return 0 ;; esac; [[ "$1" =~ [[:cntrl:]] ]]; }
v_plain() { [ -n "$1" ] && [ "${#1}" -le 80 ] && ! unsafe "$1" || { echo "Use up to 80 characters, without quotes, backslash, dollar sign or backtick."; return 1; }; }
v_code() { [[ "$1" =~ ^[a-z][a-z0-9-]{0,30}$ ]] || { echo "A site code is a short word in small letters, digits and hyphens, for example hq."; return 1; }; }
v_host() { [[ "$1" =~ ^[A-Za-z0-9]([A-Za-z0-9.-]{0,251}[A-Za-z0-9])?$ ]] || { echo "Give the name people type in the browser, for example cove.example.test (no https://, no port)."; return 1; }; }
v_https() { [[ "$1" == https://?* ]] && ! [[ "$1" =~ [[:space:]] ]] && ! unsafe "$1" || { echo "This must be an address that starts with https://"; return 1; }; }
v_local() { is_local "$1" || { echo "The sample data has accounts without a password, so it answers on this machine only (127.0.0.1). From another computer, use SSH; INSTALL.md shows how."; return 1; }; }
v_certificate() { [ "$1" = self-signed ] || v_file "$1"; }
v_file() { [ -f "$1" ] && [ -r "$1" ] || { echo "That file was not found or cannot be read: $1"; return 1; }; }
v_word() { [ -n "$1" ] && [ "${#1}" -le 200 ] && ! [[ "$1" =~ [[:space:]] ]] && ! unsafe "$1" || { echo "Use one word without spaces, quotes, backslash, dollar sign or backtick."; return 1; }; }
v_database() { case "$1" in bundled|external) ;; *) echo "Give bundled (COVE brings its own PostgreSQL) or external (a PostgreSQL you already run)."; return 1 ;; esac; }
v_yesno() { case "$1" in yes|no) ;; *) echo "Answer yes or no."; return 1 ;; esac; }
v_dbname() { [[ "$1" =~ ^[A-Za-z_][A-Za-z0-9_-]{0,62}$ ]] || { echo "Use letters, digits, hyphen and underscore, up to 63 characters."; return 1; }; }
v_project() { [[ "$1" =~ ^[a-z][a-z0-9_-]{0,30}$ ]] || { echo "Use small letters, digits, hyphen and underscore, starting with a letter."; return 1; }; }

# ---------------------------------------------------------------------------------------------------------------
# Start
# ---------------------------------------------------------------------------------------------------------------
say "COVE $VERSION, offline package"
if [ "$SKIP_VERIFY" = 0 ]; then step "Checking the package"; verify_package; fi
step "Checking this machine"
check_machine || die "this machine is not ready. Fix what is marked NOT OK above, then run install.sh again."

if [ -z "$DIR" ]; then
  DIR="${CFG[INSTALL_DIR]:-}"
  if [ -z "$DIR" ]; then if [ -w /opt ] || [ "$(id -u)" = 0 ]; then DIR=/opt/cove; else DIR="$HOME/cove"; fi; fi
fi
case "$DIR" in /*) ;; *) die "give --dir as a full path, starting with /." ;; esac
[[ "$DIR" =~ [[:space:]] ]] && die "the folder name must not hold a space."

EXISTING=0
if [ -f "$DIR/.env" ]; then
  EXISTING=1; read_pairs "$DIR/.env" OLD
  say ""
  say "COVE ${OLD[COVE_VERSION]:-?} is already installed in $DIR (${OLD[COVE_MODE]:-?})."
  if [ -n "${OLD[COVE_SQL_IMAGE]:-}${OLD[MSSQL_PID]:-}" ]; then
    die "this installation keeps its data in SQL Server. COVE $VERSION uses PostgreSQL, so it cannot update it, and nothing was changed.
You can:
  - keep it as it is and stop here, or
  - install COVE $VERSION next to it, in another folder and under another name:
      ./install.sh --dir ${DIR}-pg --project ${OLD[COMPOSE_PROJECT_NAME]:-cove}-pg
The new installation starts empty: no data is carried over. INSTALL.md, 'Coming from 0.1.0', has the details."
  fi
  if [ -n "${OLD[COVE_VERSION]:-}" ] && [ "$(printf '%s\n%s\n' "${OLD[COVE_VERSION]}" "$VERSION" | sort -V | tail -1)" != "$VERSION" ]; then
    die "this package is older than the installation, and an older COVE may not know the newer database. Nothing was changed. Going back is described in docs/operations/compose-upgrade.md."
  fi
fi

if [ "$ACTION" = check ]; then say ""; say "This machine and the package are ready. Run ./install.sh to install."; exit 0; fi

# ---------------------------------------------------------------------------------------------------------------
# Questions
# ---------------------------------------------------------------------------------------------------------------
qstep() { [ "$INTERACTIVE" = 0 ] || step "$@"; }
port_busy() { (exec 3<>"/dev/tcp/$1/$2") 2>/dev/null; }
present() { # secret file of an installation that exists, by name, or nothing
  if [ "$EXISTING" = 1 ] && [ -s "$DIR/secrets/$1" ]; then printf '%s' "$DIR/secrets/$1"; fi
}
free_port() { # address, first choice -> the first port of the next twenty that nothing answers on
  local p
  for p in $(seq "$2" $(($2 + 19))); do port_busy "$1" "$p" || { printf '%s' "$p"; return; }; done
  printf '%s' "$2"
}
addresses() { # this machine's own IPv4 addresses, without the ones Docker and the like made
  if have ip; then ip -o -4 addr show scope global 2>/dev/null | awk '$2 !~ /^(docker|br-|veth|virbr|cni|flannel|podman)/ { sub("/.*", "", $4); print $4 }'
  else hostname -I 2>/dev/null | tr ' ' '\n' | grep -E '^[0-9.]+$'; fi || true
}
machine_name() { # what others can probably reach this machine by
  local a; a="$(addresses | head -1)"
  printf '%s' "${a:-$(hostname 2>/dev/null || echo localhost)}"
}
OLD_MODE="${OLD[COVE_MODE]:-}"
OLD_TLS="${OLD[COVE_TLS]:-none}"; [ "$OLD_MODE" != production ] || OLD_TLS=site   # 0.2.0 did not write it down
# one: an installation of one machine. first: holds the database of several, or its standby. joined: a machine without a database.
OLD_NODE="${OLD[COVE_NODE]:-one}" NODE=one
DB_PEER="${OLD[COVE_DB_PEER]:-}"   # the other machine with a database, when there are two
APPS="${OLD[COVE_APP_REPLICAS]:-1}" # 0: this machine holds a database and does not run COVE
JOINING=0                          # 1: this run gives the machine its copy of the database, or new files for it
MAIN=1                             # 0: the main database is on another machine
SHARED_TLS=0                       # 1: the certificate that COVE made on the first machine came in the join file
CA_LIST=()
declare -A IN=() IN_FILES=()   # what the join file carries
load_image() { # name of the file in the package, the image it must hold
  local file="$PKG/images/$1.tar.gz"
  [ -f "$file" ] || die "the package has no $(basename "$file"). Copy the package again."
  docker load -q -i "$file" >/dev/null || die "Docker could not load $(basename "$file")."
  docker image inspect "$2" >/dev/null 2>&1 || die "$(basename "$file") was loaded, but it does not hold $2. The package is inconsistent."
  note "loaded $2"
}
from_join() { # name in the join file -> a copy in a private folder that goes away with the installer
  base64 -d <<< "${IN_FILES[$1]}" > "$WORK/${1##*/}" && printf '%s' "$WORK/${1##*/}"
}
open_join() { # reads the join file into IN and IN_FILES. Nothing is written: not here, and not before the database was reached.
  local file reason made code content status key value folder name tries=0
  file="$(answer JOIN_FILE "Join file from the first machine" "" v_join)"
  [ -n "$file" ] || return 0   # named in MISSING_FILE
  reason="$(join_check "$file")" || die "$reason"
  made="$(sed -n '2s/^version //p' "$file")"
  # Nothing vouches for this line before a code is typed, so nothing but a version may reach the screen.
  [[ "$made" =~ ^[0-9A-Za-z.+-]{1,40}$ ]] || die "the join file does not say which version made it. Make a new one where the main database is. Nothing was changed."
  [ "$made" = "$VERSION" ] || die "the join file is from COVE $made and this package is $VERSION. Use the same package as the machine that made the file, or update that one first and make a new join file there. Nothing was changed."
  if [ -z "${CFG[JOIN_CODE_FILE]:-}" ] && [ "$INTERACTIVE" = 0 ]; then
    if ! { : > /dev/tty; } 2>/dev/null; then echo JOIN_CODE_FILE >> "$MISSING_FILE"; return 0; fi
  fi
  if ! have openssl; then say "This machine has no openssl, so the one in COVE's image opens the file."; load_image cove-app "$APP_IMAGE"; fi
  while :; do
    if [ -n "${CFG[JOIN_CODE_FILE]:-}" ]; then
      v_file "${CFG[JOIN_CODE_FILE]}" >/dev/null || die "answers file: JOIN_CODE_FILE: $(v_file "${CFG[JOIN_CODE_FILE]}")"
      code="$(tr -d '\r\n' < "${CFG[JOIN_CODE_FILE]}")"
    else
      printf 'Code for the join file (it does not show while you type): ' > /dev/tty
      IFS= read -rs code < /dev/tty || die "no answer."
      printf '\n' > /dev/tty
    fi
    status=0; content="$(join_open "$(join_code_clean "$code")" "$file")" || status=$?
    case "$status" in
      0) break ;;
      4) reason="this code does not open the join file. Letter case, spaces and hyphens do not matter; every letter and digit does."
         tries=$((tries + 1))
         if [ -n "${CFG[JOIN_CODE_FILE]:-}" ] || [ "$tries" -ge 5 ]; then die "$reason Nothing was changed."; fi
         printf '  %s\n' "$reason" > /dev/tty ;;
      5) die "the code is right, but the join file was changed after it was made. Do not use it. Make a new one where the main database is. Nothing was changed." ;;
      *) die "the join file could not be opened (openssl gave an error). Nothing was changed." ;;
    esac
  done
  while IFS= read -r value; do
    if [[ "$value" == "FILE "* ]]; then
      read -r _ folder name value <<< "$value"
      case "$folder" in secrets|nodes|trusted-ca|connection-keys) ;; *) die "the join file holds something this version does not know. Nothing was changed." ;; esac
      [[ "$name" =~ ^[A-Za-z0-9_][A-Za-z0-9._-]*$ ]] || die "the join file holds a file with an unexpected name. Nothing was changed."
      IN_FILES["$folder/$name"]="$value"
    else key="${value%%=*}"; IN["$key"]="${value#*=}"; fi
  done <<< "$content"
  for key in ADDRESS EXPIRES COVE_HOST_NAME COVE_DB_HOSTS COVE_DB_PORT COVE_DB_NAME COVE_DB_USER; do [ -n "${IN[$key]:-}" ] || die "the join file is incomplete ($key). Make a new one where the main database is."; done
  for key in "${!IN[@]}"; do ! unsafe "${IN[$key]}" || die "the join file holds an unusable value ($key). Nothing was changed."; done
  known() { # KEY validator : a value the file may leave out, but not get wrong
    [ -z "${IN[$1]:-}" ] || "$2" "${IN[$1]}" >/dev/null || die "the join file holds an unusable value ($1). Nothing was changed."
  }
  # Whoever has the code can put anything into the file, and these go into the connection to the database.
  known ADDRESS v_node; known MAIN v_node; known EXPIRES v_number; known COVE_DB_HOSTS v_hosts; known COVE_DB_PORT v_port; known COVE_DB_NAME v_dbname
  known COVE_DB_USER v_dbname; known COVE_HOST_NAME v_host; known COVE_HTTPS_PORT v_port; known COVE_DB_MAX_CONNECTIONS v_number; known COVE_DB_STANDBY_KEEP v_size
  known COVE_WEBHOOK_URL v_https; known COVE_WEBHOOK_POLL_MINUTES v_number
  [ "$(date +%s)" -lt "${IN[EXPIRES]}" ] || die "the join file has expired: it was good until $(date -u -d "@${IN[EXPIRES]}" '+%Y-%m-%d %H:%M' 2>/dev/null || echo "24 hours after it was made") UTC, and this machine's clock says $(date -u '+%Y-%m-%d %H:%M'). Make a new one where the main database is: ./cove node invite --address ${IN[ADDRESS]}. Nothing was changed."
  # The rest of the installer takes these as if they came from an answers file.
  for key in OIDC_AUTHORITY OIDC_CLIENT_ID OIDC_AUDIENCE; do CFG[$key]="${IN[COVE_$key]:-}"; done
  [ -z "${IN_FILES[secrets/oidc_client_secret]:-}" ] || CFG[OIDC_CLIENT_SECRET_FILE]="$(from_join secrets/oidc_client_secret)"
  if [ -n "${IN_FILES[secrets/tls_certificate]:-}" ] && [ -z "${CFG[TLS_CERTIFICATE]:-}" ] && [ "${IN[COVE_TLS]:-}" = self-signed ]; then
    SHARED_TLS=1; CFG[TLS_CERTIFICATE]=self-signed
  elif [ -n "${IN_FILES[secrets/tls_certificate]:-}" ] && [ -z "${CFG[TLS_CERTIFICATE]:-}" ]; then
    CFG[TLS_CERTIFICATE]="$(from_join secrets/tls_certificate)"; CFG[TLS_KEY]="$(from_join secrets/tls_key)"
  fi
  note "the join file is for ${IN[ADDRESS]}, to join ${IN[COVE_HOST_NAME]}"
}
ask_role() { # a machine that joins: what it does. Only a file made with --standby gives a choice.
  local role=run
  [ -n "${IN[ADDRESS]:-}" ] || return 0   # an answer is missing; it is named later
  if [ -n "${IN[MAIN]:-}" ]; then
    if [ "$INTERACTIVE" = 1 ] && [ -z "${CFG[THIS_MACHINE]+x}" ]; then
      qstep "What this machine does"
      say "  1  run      Runs COVE. The database stays on ${IN[MAIN]} alone."
      say "  2  standby  Holds a copy of the database that can take over. People do not reach COVE here."
      say "  3  both     Runs COVE and holds the copy."
    fi
    role="$(role_of "$(answer THIS_MACHINE "Which one? (1, 2 or 3)" both v_role)")"
  elif [ -n "${CFG[THIS_MACHINE]:-}" ] && [ "$(role_of "${CFG[THIS_MACHINE]}")" != run ]; then
    die "this join file does not let the machine hold the standby database. Make one that does: ./cove node invite --address ${IN[ADDRESS]} --standby. Nothing was changed."
  fi
  if [ "$role" = run ]; then
    [ -z "$DB_PEER" ] || die "this machine holds one of the two databases. To give it new files, use a join file made with --standby. Nothing was changed."
    return 0
  fi
  JOINING=1 DB_PEER="${IN[MAIN]}" APPS=1; [ "$role" = both ] || APPS=0
}
from_first() { # setting -> from the join file, else what this machine has already
  if [ -n "${IN[ADDRESS]:-}" ]; then printf '%s' "${IN[$1]:-}"; else was "$1" ""; fi
}
ask_all() {
  local name listen port certificate="" hint machines key
  MODE="$(mode_of "$OLD_MODE")"; NODE="$OLD_NODE"
  if [ -z "$MODE" ] || [ -n "${CFG[MODE]+x}" ]; then
    qstep "How COVE should run"
    if [ "$INTERACTIVE" = 1 ]; then
      say "  1  sample   A look at COVE with made-up data and built-in accounts. Nothing of yours is in it."
      say "  2  install  COVE for your own use, starting empty. You create the administrator in the browser."
      say "  3  join     Add this machine to a COVE that already runs. Needs the join file from its first machine."
    fi
    MODE="$(answer MODE "Which one? (1, 2 or 3)" "$MODE" v_mode)"; MODE="$(mode_of "$MODE")"
    if [ "$MODE" = join ]; then
      if [ "$EXISTING" = 1 ] && [ "$OLD_NODE" != joined ] && [ -z "$DB_PEER" ]; then die "this folder holds an installation of its own, with its own records, so it cannot join another one. Nothing was changed. Join from a machine without COVE, or give another --dir and --project."; fi
      qstep "Joining"; open_join; MODE=install NODE=joined; ask_role
    fi
  fi
  PROJECT="$(setting PROJECT "$(was COMPOSE_PROJECT_NAME cove)" v_project)"

  # COVE brings its own PostgreSQL and asks nothing about it. A site's own PostgreSQL is named in an answers file.
  if [ "$NODE" = joined ]; then DATABASE=joined; else DATABASE="$(setting DATABASE "$(was COVE_DATABASE bundled)" v_database)"; fi
  if [ "$NODE" = joined ]; then :
  elif [ "$NODE" = first ]; then
    if [ -n "$DB_PEER" ] && [ -n "${CFG[THIS_MACHINE]:-}" ]; then
      case "$(role_of "${CFG[THIS_MACHINE]}")" in both) APPS=1 ;; standby) APPS=0 ;; *) die "THIS_MACHINE is both or standby on a machine that holds a database. To take the database away from it: ./cove node remove, on the other one." ;; esac
    fi
    [ "$(machines_of "${CFG[MACHINES]:-several}")" = several ] || die "this is the first of several machines, and its files are in the database. It cannot go back to an installation of one machine. It also runs well alone: just invite nobody."
  elif [ "$MODE" = install ] && { [ "$DATABASE" = bundled ] || [ -n "${CFG[MACHINES]:-}" ]; }; then
    if [ "$INTERACTIVE" = 1 ] && [ -z "${CFG[MACHINES]+x}" ]; then
      qstep "One machine or several?"
      say "  1  one      COVE runs on this machine alone."
      say "  2  several  This is the first of several. More machines join later, to share the load or as a spare."
    fi
    machines="$(answer MACHINES "Which one? (1 or 2)" one v_machines)"
    if [ "$(machines_of "$machines")" = several ]; then NODE=first; fi
    [ "$NODE" = one ] || [ "$DATABASE" = bundled ] || die "MACHINES=several works with the PostgreSQL that COVE brings, not with DATABASE=external. With a PostgreSQL of yours, several machines run on Kubernetes: docs/operations/kubernetes.md."
  elif [ "$MODE" = sample ] && [ "$(machines_of "${CFG[MACHINES]:-one}")" != one ]; then die "the sample data answers on one machine only. Leave out MACHINES, or choose MODE=install."; fi
  if [ "$DATABASE" = external ]; then
    [ "$MODE" != sample ] || die "DATABASE=external is not for the sample data, which brings its own database."
    DB_HOST="$(answer DATABASE_HOST "Host name of your PostgreSQL" "$(was COVE_DB_HOST "")" v_host)"
    DB_PORT="$(setting DATABASE_PORT "$(was COVE_DB_PORT 5432)" v_port)"
    DB_NAME="$(setting DATABASE_NAME "$(was COVE_DB_NAME cove)" v_dbname)"
    DB_USER="$(setting DATABASE_USER "$(was COVE_DB_USER cove_service)" v_dbname)"
    DB_MIGRATOR="$(setting DATABASE_MIGRATOR_USER "$(was COVE_DB_MIGRATOR_USER cove_migrator)" v_dbname)"
    DB_PASSWORD_FILE="$(answer DATABASE_PASSWORD_FILE "File that holds the password of $DB_USER" "$(present cove_db_password)" v_file)"
    DB_MIGRATOR_FILE="$(answer DATABASE_MIGRATOR_PASSWORD_FILE "File that holds the password of $DB_MIGRATOR" "$(present cove_migrator_password)" v_file)"
    DB_VERIFY="$(setting DATABASE_VERIFY_CERTIFICATE "$(was COVE_DB_VERIFY yes)" v_yesno)"
    DB_CA_FILE="$(optional DATABASE_CA_FILE "Certificate authority file for your PostgreSQL" v_file)"
  fi

  NODE_ADDRESS="" DB_HOSTS="" DB_LISTEN_PORT=""
  HOST_NAME=127.0.0.1 LISTEN=127.0.0.1 TLS=none TLS_CERT="" TLS_KEY="" HEALTH_PORT=""
  OIDC_AUTHORITY="" OIDC_CLIENT_ID="" OIDC_SECRET_FILE="" OIDC_AUDIENCE="" ADMIN_GROUP="" ADMIN_USER="" SITE_CODE="" SITE_NAME=""
  if [ "$MODE" = sample ]; then
    LISTEN="$(setting LISTEN 127.0.0.1 v_local)"; LISTEN=127.0.0.1
  elif [ -n "$MODE" ]; then
    qstep "The address"
    name="$(was COVE_HOST_NAME "")"; listen="${CFG[LISTEN]:-$(was COVE_LISTEN 127.0.0.1)}"
    if [ -z "$name" ] || { is_local "$name" && ! is_local "$listen"; }; then
      # An answers file, or an installation of 0.2.0, that names only the address to listen on.
      case "$listen" in 0.0.0.0) name="$(machine_name)" ;; localhost|127.*) name=127.0.0.1 ;; *) name="$listen" ;; esac
    fi
    if [ "$NODE" != one ]; then
      if [ "$NODE" = joined ]; then
        name="$(from_first COVE_HOST_NAME)"; name="${name:-127.0.0.1}"
        [ "$INTERACTIVE" = 0 ] || say "People reach COVE at $name, as on the other machines."
      else
        if [ "$INTERACTIVE" = 1 ]; then
          say "What will people type to reach COVE? With several machines this is one common address: the name that your own"
          say "load balancer or DNS answers for and spreads over the machines, for example cove.example.test."
        fi
        ! is_local "$name" || name="${CFG[HOST_NAME]:-}"
        name="$(answer HOST_NAME "Common address" "$name" v_common)"
      fi
      [ -z "$name" ] || CFG[HOST_NAME]="$name"
    elif [ "$INTERACTIVE" = 1 ]; then
      say "What will people type to reach COVE? 127.0.0.1 keeps COVE to this machine. To let other computers in,"
      say "give this machine's name, for example cove.example.test, or its address ($(machine_name))."
    fi
    HOST_NAME="$(answer HOST_NAME "Name or address" "$name" v_host)"
    if [ "$NODE" != one ]; then
      if [ "$INTERACTIVE" = 1 ]; then say "Now this machine's own address: the other machines and the load balancer reach it by that."; fi
      name="$(was COVE_NODE_ADDRESS "$(addresses | head -1)")"; [ -z "${IN[ADDRESS]:-}" ] || name="${IN[ADDRESS]}"
      # The other machines look for the standby at the address it was invited with.
      if [ "$JOINING" = 1 ]; then CFG[NODE_ADDRESS]="$name"; [ "$INTERACTIVE" = 0 ] || say "It is $name, as in the join file."; fi
      NODE_ADDRESS="$(answer NODE_ADDRESS "This machine's own address" "$name" v_node)"
    fi
    if [ "$NODE" = first ]; then
      DB_LISTEN_PORT="$(setting DATABASE_LISTEN_PORT "$(was COVE_DB_LISTEN_PORT 5432)" v_port)"; DB_HOSTS="$NODE_ADDRESS"
      [ "$NODE_ADDRESS" != "$(was COVE_NODE_ADDRESS "")" ] || DB_HOSTS="$(was COVE_DB_HOSTS "$NODE_ADDRESS")"
    elif [ "$NODE" = joined ]; then
      DB_HOSTS="$(from_first COVE_DB_HOSTS)" DB_PORT="$(from_first COVE_DB_PORT)" DB_NAME="$(from_first COVE_DB_NAME)" DB_USER="$(from_first COVE_DB_USER)"
    fi
    listen="$(was COVE_LISTEN 127.0.0.1)"
    if is_local "$HOST_NAME"; then listen=127.0.0.1
    elif is_local "$listen" && is_local "$(was COVE_HOST_NAME 127.0.0.1)"; then listen=0.0.0.0; fi
    LISTEN="$(setting LISTEN "$listen" v_listen)"
    if ! is_local "$HOST_NAME" || ! is_local "$LISTEN" || [ -n "${CFG[TLS_CERTIFICATE]:-}" ]; then
      # Anyone beyond this machine: always HTTPS.
      [ "$OLD_TLS" != site ] || certificate="$(present tls_certificate)"
      hint="Enter: COVE makes one itself, and browsers will warn about it"
      TLS_CERT="$(optional TLS_CERTIFICATE "Certificate file for $HOST_NAME (PEM, with its chain)" v_certificate "$certificate" "$hint")"
      if [ -z "$TLS_CERT" ] || [ "$TLS_CERT" = self-signed ]; then TLS=self-signed; TLS_CERT=""
      else
        TLS=site
        if [ "$TLS_CERT" = "$certificate" ]; then certificate="$(present tls_key)"; else certificate=""; fi
        TLS_KEY="$(answer TLS_KEY "Private key file for that certificate (PEM, no passphrase)" "$certificate" v_file)"
      fi
    else LISTEN=127.0.0.1; fi
  fi

  # The first free port is taken without asking. --reconfigure asks, because that is how a port is changed.
  if [ "$TLS" = none ]; then
    port="$(was COVE_HTTP_PORT "$(was COVE_HEALTH_PORT "")")"; [ -n "$port" ] || port="$(free_port 127.0.0.1 8080)"
  else
    port="$(was COVE_HTTPS_PORT "${IN[COVE_HTTPS_PORT]:-}")"   # one port on every machine is easier for a load balancer
    # An installation of 0.2.0 that others already reach keeps its port, now with HTTPS.
    [ -n "$port" ] || is_local "$(was COVE_LISTEN 127.0.0.1)" || port="$(was COVE_HTTP_PORT "")"
    if [ -z "$port" ]; then if port_busy 127.0.0.1 443; then port="$(free_port 127.0.0.1 8443)"; else port=443; fi; fi
  fi
  if [ "$EXISTING" = 1 ]; then PORT="$(answer PORT "Port" "$port" v_port)"; else PORT="$(setting PORT "$port" v_port)"; fi
  if [ "$TLS" != none ]; then
    port="$(was COVE_HEALTH_PORT "$(was COVE_HTTP_PORT "")")"
    if [ -z "$port" ] || [ "$port" = "$PORT" ]; then port=8080; [ "$PORT" != 8080 ] || port=8081; port="$(free_port 127.0.0.1 "$port")"; fi
    HEALTH_PORT="$(setting HEALTH_PORT "$port" v_port)"
    [ "$HEALTH_PORT" != "$PORT" ] || die "PORT and HEALTH_PORT must be two different ports."
  fi

  if [ "$MODE" = install ]; then
    # Sign-in providers are added in COVE itself. One can still come from an answers file, as in 0.2.0; it is never asked for.
    OIDC_AUTHORITY="${CFG[OIDC_AUTHORITY]-$(was COVE_OIDC_AUTHORITY "")}"
    if [ -n "$OIDC_AUTHORITY" ]; then
      OIDC_AUTHORITY="$(setting OIDC_AUTHORITY "$OIDC_AUTHORITY" v_https)"
      if [ -z "${CFG[OIDC_CLIENT_ID]:-}${OLD[COVE_OIDC_CLIENT_ID]:-}" ]; then echo OIDC_CLIENT_ID >> "$MISSING_FILE"
      else
        OIDC_CLIENT_ID="$(setting OIDC_CLIENT_ID "$(was COVE_OIDC_CLIENT_ID "")" v_word)"
        OIDC_AUDIENCE="$(setting OIDC_AUDIENCE "$(was COVE_OIDC_AUDIENCE "$OIDC_CLIENT_ID")" v_word)"
      fi
      OIDC_SECRET_FILE="${CFG[OIDC_CLIENT_SECRET_FILE]-$(present oidc_client_secret)}"
      [ -z "$OIDC_SECRET_FILE" ] || v_file "$OIDC_SECRET_FILE" >/dev/null || die "answers file: OIDC_CLIENT_SECRET_FILE: $(v_file "$OIDC_SECRET_FILE")"
    fi
    if [ -n "${CFG[FIRST_ADMIN_GROUP]:-}${CFG[FIRST_ADMIN_USER]:-}" ]; then
      [ -n "$OIDC_AUTHORITY" ] || die "answers file: FIRST_ADMIN_GROUP and FIRST_ADMIN_USER name someone at the sign-in provider in OIDC_AUTHORITY, and none is given. Without a provider, leave them out: you create the administrator in the browser."
      if [ -n "${CFG[FIRST_ADMIN_GROUP]:-}" ]; then ADMIN_GROUP="$(setting FIRST_ADMIN_GROUP "" v_word)"; else ADMIN_USER="$(setting FIRST_ADMIN_USER "" v_word)"; fi
      SITE_CODE="$(setting SITE_CODE "$([ "$OLD_MODE" = empty ] && echo lab || echo hq)" v_code)"   # 'lab' is the site a trial of 0.2.0 made
      SITE_NAME="$(setting SITE_NAME "$(was COVE_SITE_NAME "Head office")" v_plain)"
    elif [ -n "${CFG[SITE_NAME]:-}" ]; then say "  SITE_NAME is not used: you name your first site on COVE's first page."; fi
    IFS=',' read -r -a CA_LIST <<< "${CFG[TRUSTED_CA_FILES]:-}"
  fi
  if [ -n "${IN[ADDRESS]:-}" ]; then   # alerts go where the other machine sends them
    for key in COVE_WEBHOOK_URL COVE_WEBHOOK_POLL_MINUTES; do OLD[$key]="${IN[$key]:-}"; [ -n "${OLD[$key]}" ] || unset "OLD[$key]"; done
    if [ -n "${IN_FILES[secrets/webhook_token]:-}" ]; then OLD[COVE_WEBHOOK_TOKEN_FILE]=./secrets/webhook_token; else unset "OLD[COVE_WEBHOOK_TOKEN_FILE]"; fi
  fi
  if [ "$JOINING" = 1 ]; then
    # From here on it is a machine with a database, like the one it joins. The settings of the database itself come along.
    NODE=first DATABASE=bundled DB_LISTEN_PORT="$DB_PORT"
    for key in COVE_DB_MAX_CONNECTIONS COVE_DB_STANDBY_KEEP; do [ -z "${IN[$key]:-}" ] || OLD[$key]="${IN[$key]}"; done
  elif [ "$NODE" = first ]; then DB_PORT="$DB_LISTEN_PORT" DB_NAME=cove DB_USER=cove_service; fi
}
url() { # the address people open
  if [ "$TLS" = none ]; then printf 'http://127.0.0.1:%s' "$PORT"
  else printf 'https://%s%s' "$HOST_NAME" "$([ "$PORT" = 443 ] || echo ":$PORT")"; fi
}

# An installation that exists keeps its answers unless --reconfigure or an answers file is given.
UPDATE=0
if [ "$EXISTING" = 1 ] && [ "$RECONFIGURE" = 0 ] && [ -z "$CONFIG" ]; then
  UPDATE=1
  if [ "$OLD_MODE" = empty ]; then
    say "Its built-in account without a password stops working. Your site and records stay. You then create an"
    say "administrator with a password in the browser, with a setup code that is shown at the end."
    is_local "$(was COVE_LISTEN 127.0.0.1)" || say "It is open to other computers, so its address changes from http:// to https://."
  fi
  if [ "$INTERACTIVE" = 1 ]; then
    printf 'Update it to %s with the same settings? Data and passwords are kept. Take a backup first. (yes or no): ' "$VERSION" > /dev/tty
    IFS= read -r reply < /dev/tty || reply=""
    case "${reply,,}" in y|yes) ;; *) say "Nothing was changed. To change the settings, run ./install.sh --reconfigure"; exit 0 ;; esac
    INTERACTIVE=0
  fi
fi
ask_all
if [ -s "$MISSING_FILE" ]; then
  if [ -n "$CONFIG" ]; then die "the answers file lacks: $(sort -u "$MISSING_FILE" | paste -sd' ' -). See answers.example.env."; fi
  die "there is no terminal to ask on. Give the answers in a file: ./install.sh --config answers.env (see answers.example.env)."
fi
if [ "$INTERACTIVE" = 0 ]; then
  step "Settings${CONFIG:+ from $CONFIG}"
  if [ "$DATABASE" = external ]; then note "$MODE, your PostgreSQL at $DB_HOST:$DB_PORT, database $DB_NAME"
  elif [ "$NODE" = joined ]; then note "joins the COVE whose database is on ${DB_HOSTS//,/ or }"
  elif [ "$JOINING" = 1 ]; then note "holds the standby of the database on $DB_PEER$([ "$APPS" = 0 ] || echo ", and runs COVE")"
  elif [ -n "$DB_PEER" ]; then note "$MODE, one of two machines with a database (the other one: $DB_PEER)"
  elif [ "$NODE" = first ]; then note "$MODE, the first of several, with a PostgreSQL that other machines use too ($NODE_ADDRESS:$DB_LISTEN_PORT)"
  else note "$MODE, with its own PostgreSQL"; fi
  case "$TLS:$SHARED_TLS" in none:*) note "$(url), this machine only" ;; site:*) note "$(url), your certificate" ;; *:1) note "$(url), the certificate made on the first machine" ;; *) note "$(url), a certificate made on this machine" ;; esac
  [ -z "$OIDC_AUTHORITY" ] || note "sign-in also at $OIDC_AUTHORITY (redirect address there: $(url)/auth/callback)"
  note "folder $DIR"
fi
if [ "$EXISTING" = 1 ]; then
  [ "${OLD[COVE_DATABASE]:-bundled}" = "$DATABASE" ] || [ "$JOINING$OLD_NODE" = 1joined ] || die "this installation uses the '${OLD[COVE_DATABASE]:-bundled}' database, and its records would not move to the other one. Install next to it with another --dir and --project."
  [ "${OLD[COMPOSE_PROJECT_NAME]:-cove}" = "$PROJECT" ] || die "this folder holds the installation '${OLD[COMPOSE_PROJECT_NAME]:-cove}'. Give another --dir for a second installation."
  if [ "$OLD_MODE" = sample ] && [ "$MODE" != sample ]; then
    die "this installation holds made-up sample data, which must never mix with real records. Remove it first with '$DIR/cove uninstall --delete-data', or install next to it with another --dir and --project."
  fi
  if [ "$OLD_MODE" != sample ] && [ "$MODE" = sample ]; then
    die "this installation may hold real records, and sample data must never mix with them. Install the sample next to it with another --dir and --project."
  fi
  if [ "$MODE" = sample ] && ! is_local "$(was COVE_LISTEN 127.0.0.1)"; then
    say "  Other computers could reach this sample until now. It has no passwords, so from now on it answers on this machine only."
  fi
fi

# ---------------------------------------------------------------------------------------------------------------
# Checks that need the answers
# ---------------------------------------------------------------------------------------------------------------
if [ "$EXISTING" = 0 ]; then
  # A name that is in use would take over, or be refused by, what another installation left in Docker.
  other="$(docker ps -a --filter "label=com.docker.compose.project=$PROJECT" --format '{{.Label "com.docker.compose.project.working_dir"}}' | sort -u | head -1)"
  [ -z "$other" ] || die "the name '$PROJECT' is already used by another installation on this machine ($other). Choose another folder and name: ./install.sh --dir ${DIR}-2 --project ${PROJECT}-2"
  left="$(docker volume ls -q --filter "label=com.docker.compose.project=$PROJECT" | head -5 | paste -sd' ' -)"
  [ -z "$left" ] || die "Docker still holds data of an earlier installation named '$PROJECT' ($left). Nothing was changed. Use another name (--project), or, if nobody needs that data, remove it yourself with 'docker volume rm'."
fi
own_port() { case "$1" in "${OLD[COVE_HTTP_PORT]:-}"|"${OLD[COVE_HTTPS_PORT]:-}"|"${OLD[COVE_HEALTH_PORT]:-}") return 0 ;; *) return 1 ;; esac; }   # COVE itself answers there
probe="$LISTEN"; [ "$probe" != 0.0.0.0 ] || probe=127.0.0.1
if ! own_port "$PORT" && port_busy "$probe" "$PORT"; then die "port $PORT on $probe is already in use by something else. Choose another port (PORT in an answers file)."; fi
if [ -n "$HEALTH_PORT" ] && ! own_port "$HEALTH_PORT" && port_busy 127.0.0.1 "$HEALTH_PORT"; then die "port $HEALTH_PORT on 127.0.0.1 is already in use; COVE needs one port there for health checks. Set HEALTH_PORT in the answers file."; fi
compose="$(docker compose version --short 2>/dev/null)"; compose="${compose#v}"
if { [ "$NODE" = joined ] || [ -n "$DB_PEER" ]; } && ! pair_compose; then
  die "Docker Compose $compose is too old for a machine that joins; version 2.24.4 or later is needed. Nothing was changed."
fi
if [ "$NODE" != one ]; then
  own="$(addresses)"
  if [ -n "$own" ] && ! grep -qxF "$NODE_ADDRESS" <<< "$own"; then
    [ "$NODE" = joined ] || die "$NODE_ADDRESS is not an address of this machine (it has: $(paste -sd' ' - <<< "$own")). Nothing was changed."
    say "  WARNING: $NODE_ADDRESS is not an address of this machine (it has: $(paste -sd' ' - <<< "$own"))."
  fi
fi
if [ -n "$DB_PEER" ] && [ "$OLD_NODE" = first ] && [ "$NODE_ADDRESS:$DB_LISTEN_PORT" != "${OLD[COVE_NODE_ADDRESS]:-}:${OLD[COVE_DB_LISTEN_PORT]:-}" ]; then
  die "two machines hold the database, and each knows the other's address and port, so they cannot change here. Take the standby out first (./cove node remove, where the main database is), change them, then invite it again. Nothing was changed."
fi
if [ -n "$DB_PEER" ] && [ "$OLD_NODE" = first ]; then
  # Which of the two holds the main database is not in the settings: the database knows.
  role="$("$DIR/cove" db role 2>/dev/null || true)"
  if [ "$role" = down ] || [ -z "$role" ]; then (cd "$DIR" && docker compose up -d db >/dev/null 2>&1) || true; fi
  role="$("$DIR/cove" db role 60 2>/dev/null || true)"
  case "$role" in
    main) [ "$JOINING" = 0 ] || die "this machine holds the main database now, and a join file is for the standby. Nothing was changed." ;;
    standby|closed*) MAIN=0 ;;
    *) die "the database on this machine does not start, so the installer cannot tell whether it is the main one or the standby. See '$DIR/cove logs db'. Nothing was changed." ;;
  esac
fi
[ "$JOINING" = 0 ] || MAIN=0
if [ -n "$DB_PEER" ] && [ "$JOINING" = 0 ]; then
  # With another authority or password the two could not ask each other who is the main one, and the database would stay closed.
  for f in nodes/ca.crt secrets/ca_key secrets/cove_replica_password; do
    [ ! -s "$DIR/$f" ] || continue
    [ "$MAIN" = 1 ] || die "$DIR/$f is missing. Make a new join file on $DB_PEER, './cove node invite --address $NODE_ADDRESS --standby', and use it here: ./install.sh --join FILE. Nothing was changed."
    die "$DIR/$f is missing, and the standby on $DB_PEER needs the same one. Take the standby out first: $DIR/cove node remove --address $DB_PEER. Then run this again, and invite it again with --standby. Nothing was changed."
  done
  if [ "$MAIN" = 1 ]; then
    # The update restarts the database, and it opens again only when the standby answers, or never held a copy.
    closes() { # -> why the database would stay closed. A stopped one is asked in a container of its own.
      cd "$DIR" || return
      docker compose exec -T db /bin/bash /run/cove/dbshare.sh closes </dev/null 2>/dev/null ||
        docker compose run --rm -T --no-deps --entrypoint /bin/bash db /run/cove/dbshare.sh closes </dev/null 2>/dev/null
    }
    for _ in 1 2 3; do
      # If neither runs, the installation is broken, and this script is what repairs it.
      why="$(closes)" || { note "the database here could not be asked whether it opens without $DB_PEER"; why=""; }
      [ -n "$why" ] || break; sleep 3
    done
    [ -z "$why" ] || die "the standby on $DB_PEER does not answer, and without it the database here would stay closed after the restart that this needs. Bring the standby back, or take it out: $DIR/cove node remove --address $DB_PEER. Then run this again. Nothing was changed."
  fi
fi
if [ "$NODE" = first ] && { [ "$OLD_NODE" != first ] || [ "$NODE_ADDRESS:$DB_LISTEN_PORT" != "${OLD[COVE_NODE_ADDRESS]:-}:${OLD[COVE_DB_LISTEN_PORT]:-}" ]; } && port_busy "$NODE_ADDRESS" "$DB_LISTEN_PORT"; then
  die "port $DB_LISTEN_PORT on $NODE_ADDRESS is already in use, and the other machines need it for the database. Choose another one (DATABASE_LISTEN_PORT in an answers file). Nothing was changed."
fi
names_host() { # name or address < certificate
  local check=-checkhost; ! is_address "$1" || check=-checkip
  boxed openssl x509 -noout "$check" "$1" 2>/dev/null | grep 'does match' >/dev/null
}
if [ "$TLS" = site ]; then
  grep -q 'BEGIN CERTIFICATE' "$TLS_CERT" || die "$TLS_CERT is not a PEM certificate (it has no BEGIN CERTIFICATE line)."
  grep -q 'ENCRYPTED' "$TLS_KEY" && die "the private key is protected by a passphrase, and COVE cannot ask for one. Write a copy without it: openssl pkey -in KEY -out NEW-KEY"
  grep -q 'PRIVATE KEY' "$TLS_KEY" || die "$TLS_KEY is not a PEM private key."
  if have openssl; then
    cert_pub="$(openssl x509 -in "$TLS_CERT" -noout -pubkey 2>/dev/null | openssl pkey -pubin -outform DER 2>/dev/null | sha256sum)" || true
    key_pub="$(openssl pkey -in "$TLS_KEY" -pubout -outform DER 2>/dev/null | sha256sum)" || true
    [ -n "$cert_pub" ] && [ "$cert_pub" = "$key_pub" ] || die "the private key does not belong to the certificate."
    if ! openssl x509 -in "$TLS_CERT" -noout -checkend 0 >/dev/null 2>&1; then
      [ "$UPDATE" = 1 ] || die "the certificate has expired."
      say "  WARNING: the certificate has expired. Put a new one in with ./install.sh --reconfigure"
    fi
    names_host "$HOST_NAME" < "$TLS_CERT" || say "  WARNING: the certificate does not name $HOST_NAME. Browsers will warn, and sign-in may fail."
  fi
fi
if [ ${#CA_LIST[@]} -gt 0 ]; then
  for f in "${CA_LIST[@]}"; do
    f="${f#"${f%%[![:space:]]*}"}"; f="${f%"${f##*[![:space:]]}"}"; [ -n "$f" ] || continue
    [ -f "$f" ] || die "certificate authority file not found: $f"
    grep -q 'BEGIN CERTIFICATE' "$f" || die "$f is not a PEM certificate."
  done
fi

ask_database() { # a machine without the main database: is the database there, does it let this machine in, and does it fit this package?
  local ca password said status=0 seen have want hosts="${DB_PEER:-$DB_HOSTS}"   # with a database here, the main one is on the other machine
  step "Asking the main database (${hosts//,/ or })"
  if [ -n "${IN[ADDRESS]:-}" ]; then ca="$(base64 -d <<< "${IN_FILES[nodes/ca.crt]:-}")"; password="$(base64 -d <<< "${IN_FILES[secrets/cove_db_password]:-}")"
  else ca="$(cat "$DIR/nodes/ca.crt")"; password="$(cat "$DIR/secrets/cove_db_password")"; fi
  # The password goes in through standard input, so it is in no command line and in nothing that 'docker inspect' shows.
  # shellcheck disable=SC2016 # expanded in the container
  said="$({ printf '%s\n%s\n' "$password" "$ca"; } | docker run --rm -i --read-only --tmpfs /tmp --user 999:999 --cap-drop ALL --security-opt no-new-privileges --entrypoint /bin/bash "$DB_IMAGE" -c '
    IFS= read -r PGPASSWORD; export PGPASSWORD; cat > /tmp/ca
    # One after the other. Given both, psql stops at one that refuses, and the standby learns of a new machine some seconds later.
    for host in ${1//,/ }; do
      psql -X -A -t -d "host=$host port=$2 dbname=$3 user=$4 sslmode=verify-full sslrootcert=/tmp/ca connect_timeout=10 target_session_attrs=primary" \
        -c "SELECT max(\"MigrationId\") FROM \"__EFMigrationsHistory\"" 2>&1 && exit 0
    done; exit 1' ask "$hosts" "$DB_PORT" "$DB_NAME" "$DB_USER")" || status=$?
  if [ "$status" != 0 ]; then
    case "$said" in
      *"no pg_hba.conf entry"*)
        seen="$(sed -n 's/.*no pg_hba.conf entry for host "\([^"]*\)".*/\1/p' <<< "$said" | head -1)"
        die "the database at $hosts does not accept this machine: ${seen:-$NODE_ADDRESS} was not invited, or was removed. Where the main database is, run: ./cove node invite --address ${seen:-$NODE_ADDRESS}. Then use the new join file here. Nothing was changed." ;;
      *"certificate verify failed"*|*"does not match host name"*|*"server does not support SSL"*)
        die "something answers at $hosts:$DB_PORT, but not with the certificate of the installation this machine joins. Make a new join file if the address of the machine with the main database changed; otherwise find out what answers there. Nothing was changed." ;;
      *"password authentication failed"*)
        die "the database at $hosts does not accept the password this machine has. Make a new join file where the main database is: ./cove node invite --address $NODE_ADDRESS. Nothing was changed." ;;
      *"onnection refused"*|*"session is read-only"*|*"server is in hot standby mode"*|*"timeout expired"*|*"timed out"*|*"o route to host"*|*"unreachable"*)
        die "no answer from the database at $hosts, port $DB_PORT. Check that COVE runs there and that no firewall between the two blocks that port. Nothing was changed." ;;
      *) die "the database at $hosts, port $DB_PORT, cannot be used: $(tail -1 <<< "$said"). Nothing was changed." ;;
    esac
  fi
  have="$(grep -E '^[0-9]{14}_' <<< "$said" | tail -1)" || die "the database at $hosts holds no COVE. Nothing was changed."
  want="$(grep -oE "'[0-9]{14}_[A-Za-z0-9_]+'" "$PKG/migrations/cove-idempotent.sql" | tr -d "'" | LC_ALL=C sort | tail -1)" || die "the package has no list of database versions. Copy the package again."
  if [[ "$have" > "$want" ]]; then die "the database is newer than this package. Install the package that the machine with the main database runs now. Nothing was changed."; fi
  if [[ "$have" < "$want" ]]; then die "the database is older than this package. Update the machine with the main database (${hosts//,/ or }) to COVE $VERSION first, then this one. Nothing was changed."; fi
  note "it answers, lets this machine in, and fits this package"
}

# ---------------------------------------------------------------------------------------------------------------
# Images
# ---------------------------------------------------------------------------------------------------------------
step "Loading the images (a few minutes the first time)"
# A joined machine uses the database image only to ask the main database, and does that before anything else.
if [ "$DATABASE" = bundled ] || [ "$NODE" = joined ]; then load_image postgres "$DB_IMAGE"; fi
if [ "$NODE" = joined ] || [ "$MAIN" = 0 ]; then ask_database; fi
load_image cove-app "$APP_IMAGE"

# ---------------------------------------------------------------------------------------------------------------
# The installation folder
# ---------------------------------------------------------------------------------------------------------------
step "Writing $DIR"
mkdir -p "$DIR" || die "cannot create $DIR. Run as a user who may, or give another --dir."
[ -w "$DIR" ] || die "$DIR cannot be written by this account."
mkdir -p "$DIR/secrets" "$DIR/trusted-ca" "$DIR/connection-keys" "$DIR/nodes" "$DIR/tools/lib" "$DIR/bin" "$DIR/docs"
chmod 700 "$DIR" "$DIR/secrets"; chmod 755 "$DIR/trusted-ca" "$DIR/connection-keys" "$DIR/nodes"
# Containers run as their own users, so the files they read are world-readable inside a folder only the owner can enter.
install -m 644 "$PKG/compose.yaml" "$PKG/compose.database.yaml" "$PKG/compose.external.yaml" "$PKG/compose.builtin.yaml" "$PKG/compose.local.yaml" "$PKG/compose.production.yaml" "$PKG/compose.several.yaml" "$PKG/compose.pair.yaml" "$PKG/compose.joined.yaml" "$PKG/dbsetup.sh" "$PKG/dbshare.sh" "$PKG/VERSION" "$PKG/LICENSE" "$DIR/"
install -m 755 "$PKG/cove" "$DIR/cove"
install -m 755 "$PKG/tools/compose.sh" "$PKG/tools/backup.sh" "$PKG/tools/restore.sh" "$PKG/tools/sample-data.sh" "$DIR/tools/"
install -m 644 "$PKG"/tools/lib/* "$DIR/tools/lib/"
install -m 755 "$PKG/bin/jq" "$DIR/bin/jq"
rm -rf "$DIR/docs" "$DIR/fixtures"; cp -r "$PKG/docs" "$DIR/docs"; cp -r "$PKG/fixtures" "$DIR/fixtures"; install -m 644 "$PKG/INSTALL.md" "$DIR/INSTALL.md"
chmod -R go-rwx "$DIR/docs" "$DIR/fixtures" "$DIR/tools" "$DIR/bin"

gen() { # name : a new random password, unless one exists
  [ -s "$DIR/secrets/$1" ] && return 0
  { head -c 64 /dev/urandom | base64 | tr -dc 'A-Za-z0-9' | head -c 32; printf 'Aa1!'; } > "$DIR/secrets/$1"
  chmod 644 "$DIR/secrets/$1"
}
put() { # file, name : copies a file of yours into ./secrets, unless it is that very file
  [ "$1" -ef "$DIR/secrets/$2" ] || install -m 644 "$1" "$DIR/secrets/$2"
}
put_line() { # the same for a password file: without the line end an editor adds
  local value; value="$(tr -d '\r\n' < "$1")"
  [ "$value" = "$(cat "$DIR/secrets/$2" 2>/dev/null)" ] || printf '%s' "$value" > "$DIR/secrets/$2"
  chmod 644 "$DIR/secrets/$2"
}
if [ "$DATABASE" = bundled ]; then gen postgres_password; gen cove_db_password; gen cove_migrator_password; fi
[ "$NODE" != first ] || gen cove_replica_password
[ "$MODE" != sample ] || gen demo_token_key
for f in "${!IN_FILES[@]}"; do
  case "$f" in secrets/tls_*|secrets/oidc_*) continue ;; esac   # put in place below, like files from an answers file
  base64 -d <<< "${IN_FILES[$f]}" > "$DIR/$f"; chmod "$([ "$f" = secrets/ca_key ] && echo 600 || echo 644)" "$DIR/$f"
done
if [ -n "${IN[ADDRESS]:-}" ]; then
  # What the other machine has no more must not stay in use here. Files whose names a join file cannot carry were copied by hand.
  [ -n "${IN_FILES[secrets/webhook_token]:-}" ] || rm -f "$DIR/secrets/webhook_token"
  for f in "$DIR"/trusted-ca/* "$DIR"/connection-keys/*; do
    f="${f#"$DIR"/}"
    [ -f "$DIR/$f" ] && [[ "${f##*/}" =~ ^[A-Za-z0-9_][A-Za-z0-9._-]*$ ]] && [ -z "${IN_FILES[$f]:-}" ] || continue
    rm -f "$DIR/$f"; note "removed $f, which is not on the machine that made the join file"
  done
fi

self_signed() { # a certificate of this machine's own, unless the present one is still good for this name
  local file="$DIR/secrets/tls_certificate" names n i made
  if [ "$SHARED_TLS" = 1 ]; then put "$(from_join secrets/tls_certificate)" tls_certificate; put "$(from_join secrets/tls_key)" tls_key; fi
  # On several machines one certificate serves all, so it need not name each machine: a new address of this one is what counts.
  if { [ "$OLD_TLS" = self-signed ] || [ "$SHARED_TLS" = 1 ]; } && [ -s "$file" ] && boxed openssl x509 -noout -checkend 2592000 < "$file" >/dev/null 2>&1 && names_host "$HOST_NAME" < "$file" \
    && { [ "$SHARED_TLS" = 1 ] || [ -z "$NODE_ADDRESS" ] || [ "${OLD[COVE_NODE_ADDRESS]:-}" = "$NODE_ADDRESS" ] || names_host "$NODE_ADDRESS" < "$file"; }; then
    note "$([ "$SHARED_TLS" = 1 ] && echo "took the certificate made on the first machine" || echo "kept the certificate COVE made")"; return
  fi
  names="DNS:localhost,IP:127.0.0.1"
  for n in "$HOST_NAME" "$(hostname 2>/dev/null || true)" "$(hostname -f 2>/dev/null || true)" "${LISTEN/#0.0.0.0/}" "$NODE_ADDRESS" $(addresses); do
    v_host "$n" >/dev/null || continue
    if is_address "$n"; then i="IP:$n"; else i="DNS:$n"; fi
    case ",$names," in *",$i,"*) ;; *) names="$names,$i" ;; esac
  done
  # ECDSA P-256, one year. Certificate and key come back together, so a failure leaves the present pair as it is.
  # shellcheck disable=SC2016 # expanded by the inner shell
  made="$(boxed sh -c 'umask 077; d="$(mktemp -d)" && cat > "$d/c" && openssl req -x509 -sha256 -newkey ec -pkeyopt ec_paramgen_curve:P-256 -nodes -days 365 -config "$d/c" -keyout "$d/k" -out "$d/o" 2>/dev/null && cat "$d/o" "$d/k"; s=$?; rm -rf "$d"; exit $s' <<CONF
[req]
prompt = no
distinguished_name = dn
x509_extensions = ext
[dn]
CN = COVE self-signed certificate
[ext]
basicConstraints = critical,CA:FALSE
keyUsage = critical,digitalSignature
extendedKeyUsage = serverAuth
subjectKeyIdentifier = hash
subjectAltName = $names
CONF
)" || die "could not make a certificate. Give one of yours: TLS_CERTIFICATE and TLS_KEY in an answers file."
  sed -n '/BEGIN CERTIFICATE/,/END CERTIFICATE/p' <<< "$made" > "$file"
  sed -n '/BEGIN.*PRIVATE KEY/,/END.*PRIVATE KEY/p' <<< "$made" > "$DIR/secrets/tls_key"
  chmod 644 "$file" "$DIR/secrets/tls_key"
  note "made a certificate for ${names//,/, } (with $(have openssl && echo "this machine's openssl" || echo "the openssl in COVE's image"))"
}

database_certificate() { # the first of several: an authority of this installation's own, and the database's certificate from it
  local authority="$DIR/nodes/ca.crt" key="$DIR/secrets/ca_key" file="$DIR/nodes/database.crt" made
  # Joined machines hold the authority, so it is made once. The database's certificate is made anew two years before it ends.
  if [ ! -s "$authority" ] || [ ! -s "$key" ]; then
    [ "$OLD_NODE" != first ] || NEW_AUTHORITY=1
    # shellcheck disable=SC2016 # expanded by the inner shell
    made="$(boxed sh -c 'umask 077; d="$(mktemp -d)" && cat > "$d/c" && openssl req -x509 -sha256 -newkey ec -pkeyopt ec_paramgen_curve:P-256 -nodes -days 7300 -config "$d/c" -keyout "$d/k" -out "$d/o" 2>/dev/null && cat "$d/o" "$d/k"; s=$?; rm -rf "$d"; exit $s' <<CONF
[req]
prompt = no
distinguished_name = dn
x509_extensions = ext
[dn]
CN = COVE database authority
[ext]
basicConstraints = critical,CA:TRUE,pathlen:0
keyUsage = critical,keyCertSign
subjectKeyIdentifier = hash
CONF
)" || die "could not make the certificate authority for the database."
    sed -n '/BEGIN CERTIFICATE/,/END CERTIFICATE/p' <<< "$made" > "$authority"
    sed -n '/BEGIN.*PRIVATE KEY/,/END.*PRIVATE KEY/p' <<< "$made" > "$key"
    chmod 644 "$authority"; chmod 600 "$key"; rm -f "$file"
  fi
  if [ -s "$file" ] && [ -s "$DIR/secrets/database_tls_key" ] && boxed openssl x509 -noout -checkend 63072000 < "$file" >/dev/null 2>&1 && names_host "$NODE_ADDRESS" < "$file" && names_host db < "$file"; then return; fi
  # The authority's certificate and key go in through standard input, one after the other.
  # shellcheck disable=SC2016 # expanded by the inner shell
  made="$(cat "$authority" "$key" | boxed sh -c 'umask 077; d="$(mktemp -d)" && cat > "$d/a" && printf "basicConstraints=critical,CA:FALSE\nkeyUsage=critical,digitalSignature\nextendedKeyUsage=serverAuth\nsubjectAltName=IP:%s,DNS:db\n" "$1" > "$d/e" &&
    openssl req -new -newkey ec -pkeyopt ec_paramgen_curve:P-256 -nodes -subj "/CN=COVE database" -keyout "$d/k" -out "$d/r" 2>/dev/null &&
    openssl x509 -req -sha256 -in "$d/r" -CA "$d/a" -CAkey "$d/a" -set_serial "0x$(openssl rand -hex 16)" -days 3650 -extfile "$d/e" -out "$d/o" 2>/dev/null && cat "$d/o" "$d/k"; s=$?; rm -rf "$d"; exit $s' make "$NODE_ADDRESS")" \
    || die "could not make the database's certificate."
  sed -n '/BEGIN CERTIFICATE/,/END CERTIFICATE/p' <<< "$made" > "$file"
  sed -n '/BEGIN.*PRIVATE KEY/,/END.*PRIVATE KEY/p' <<< "$made" > "$DIR/secrets/database_tls_key"
  chmod 644 "$file" "$DIR/secrets/database_tls_key"
  note "made a certificate for the database at $NODE_ADDRESS"
  [ "$OLD_NODE" != first ] || [ "${OLD[COVE_NODE_ADDRESS]:-}" = "$NODE_ADDRESS" ] || MOVED=1
}

relabel() { # Docker with SELinux labeling refuses files without the container label. Not tested on such a machine.
  docker info --format '{{.SecurityOptions}}' 2>/dev/null | grep -q 'name=selinux' || return 0
  have chcon || { say "  WARNING: Docker uses SELinux here and chcon was not found. If COVE does not start, see INSTALL.md."; return 0; }
  chcon -R -t container_file_t "$DIR/secrets" "$DIR/trusted-ca" "$DIR/connection-keys" "$DIR/nodes" "$DIR/dbsetup.sh" "$DIR/dbshare.sh" 2>/dev/null \
    || say "  WARNING: could not label COVE's files for SELinux. If COVE does not start, see INSTALL.md."
}

[ ! -f "$DIR/.env" ] || cp -p "$DIR/.env" "$DIR/.env.previous"
if [ "$TLS" = site ]; then put "$TLS_CERT" tls_certificate; put "$TLS_KEY" tls_key; fi
if [ "$TLS" = self-signed ]; then self_signed; fi
MOVED=0 NEW_AUTHORITY=0
[ "$NODE" != first ] || database_certificate
if [ -n "$OIDC_SECRET_FILE" ]; then put_line "$OIDC_SECRET_FILE" oidc_client_secret; else rm -f "$DIR/secrets/oidc_client_secret"; fi
if [ "$DATABASE" = external ]; then
  put_line "$DB_PASSWORD_FILE" cove_db_password; put_line "$DB_MIGRATOR_FILE" cove_migrator_password
  [ -z "$DB_CA_FILE" ] || install -m 644 "$DB_CA_FILE" "$DIR/trusted-ca/database-ca.crt"
fi
n=0
for f in "${CA_LIST[@]}"; do
  f="${f#"${f%%[![:space:]]*}"}"; f="${f%"${f##*[![:space:]]}"}"; [ -n "$f" ] || continue
  n=$((n + 1)); install -m 644 "$f" "$DIR/trusted-ca/site-ca-$n.crt"
done
# Docker does not notice that a file it hands to COVE has new content. This stamp changes with the files, so 'up' then
# makes the containers again. Of the secret files it uses the time of the last change, never the content.
stamp="$(cd "$DIR" && { cat trusted-ca/* 2>/dev/null; if [ "$TLS" != none ]; then cat secrets/tls_certificate; fi
  if [ "$NODE" = joined ] || [ -n "$DB_PEER" ]; then cat nodes/ca.crt; fi
  for f in oidc_client_secret cove_db_password webhook_token; do stat -c '%n %Y' "secrets/$f" 2>/dev/null || true; done; } | sha256sum | cut -c1-16)"

db_stamp="$(cd "$DIR" && { cat nodes/database.crt dbshare.sh 2>/dev/null; stat -c '%n %Y' secrets/cove_replica_password 2>/dev/null || true; } | sha256sum | cut -c1-16)"

write_env() {
case "$NODE:$DATABASE" in joined:*) base=compose.joined.yaml ;; first:*) base=compose.database.yaml:compose.several.yaml${DB_PEER:+:compose.pair.yaml} ;; *:bundled) base=compose.database.yaml ;; *) base=compose.external.yaml ;; esac
if [ "$MODE" = sample ]; then door=compose.builtin.yaml; elif [ "$TLS" = none ]; then door=compose.local.yaml; else door=compose.production.yaml; fi
{
  echo "# Written by install.sh on $(date -u +%Y-%m-%dT%H:%M:%SZ). Change settings with './install.sh --reconfigure'."
  echo "COMPOSE_PROJECT_NAME=$PROJECT"
  echo "COMPOSE_FILE=compose.yaml:$base:$door"
  echo "COVE_VERSION=$VERSION"
  echo "COVE_MODE=$MODE"
  echo "COVE_ENVIRONMENT=$([ "$MODE" = sample ] && echo Demo || echo Production)"
  echo "COVE_APP_IMAGE=$APP_IMAGE"
  echo "COVE_DB_IMAGE=$DB_IMAGE"
  echo "COVE_DATABASE=$DATABASE"
  if [ "$DATABASE" = external ]; then
    echo "COVE_DB_HOST=$DB_HOST"
    echo "COVE_DB_PORT=$DB_PORT"
    echo "COVE_DB_NAME=$DB_NAME"
    echo "COVE_DB_USER=$DB_USER"
    echo "COVE_DB_MIGRATOR_USER=$DB_MIGRATOR"
    echo "COVE_DB_VERIFY=$DB_VERIFY"
    if [ "$DB_VERIFY" = yes ]; then echo "COVE_DB_PARAMETERS=';SSL Mode=VerifyFull'"; else echo "COVE_DB_PARAMETERS=';SSL Mode=Require'"; fi
  fi
  if [ "$NODE" != one ]; then
    echo "COVE_NODE=$NODE"
    echo "COVE_NODE_ADDRESS=$NODE_ADDRESS"
    echo "COVE_EVIDENCE_STORE=Database"
    echo "COVE_KEY_RING=Database"
    echo "COVE_DB_HOSTS=$DB_HOSTS"   # where the other machines find the database; two are separated by a comma
    if [ "$NODE" = first ]; then
      echo "COVE_DB_LISTEN_PORT=$DB_LISTEN_PORT"; echo "COVE_DB_FILES=$db_stamp"; echo "COVE_APP_REPLICAS=$APPS"
      [ -z "$DB_PEER" ] || echo "COVE_DB_PEER=$DB_PEER"   # the other machine with a database. Which of the two is the main one is not a setting
    else
      echo "COVE_DB_PORT=$DB_PORT"; echo "COVE_DB_NAME=$DB_NAME"; echo "COVE_DB_USER=$DB_USER"
      echo "COVE_DB_PARAMETERS='$(db_parameters "$DB_HOSTS")'"
    fi
  fi
  echo "COVE_HOST_NAME=$HOST_NAME"
  echo "COVE_LISTEN=$LISTEN"
  echo "COVE_TLS=$TLS"
  if [ "$TLS" = none ]; then echo "COVE_HTTP_PORT=$PORT"
  else echo "COVE_HTTPS_PORT=$PORT"; echo "COVE_HEALTH_PORT=$HEALTH_PORT"; fi
  echo "COVE_FILES=$stamp"
  if [ -n "$OIDC_AUTHORITY" ]; then
    echo "COVE_OIDC_AUTHORITY=$OIDC_AUTHORITY"
    echo "COVE_OIDC_CLIENT_ID=$OIDC_CLIENT_ID"
    echo "COVE_OIDC_AUDIENCE=$OIDC_AUDIENCE"
    [ -z "$OIDC_SECRET_FILE" ] || echo "COVE_OIDC_CLIENT_SECRET=./secrets/oidc_client_secret"
  fi
  # Settings that people add by hand, as the guides say, stay.
  for key in $(printf '%s\n' "${!OLD[@]}" | LC_ALL=C sort); do
    case "$key" in
      COMPOSE_PROJECT_NAME|COMPOSE_FILE|COVE_VERSION|COVE_MODE|COVE_ENVIRONMENT|COVE_APP_IMAGE|COVE_DB_IMAGE|COVE_DATABASE) ;;
      COVE_DB_HOST|COVE_DB_PORT|COVE_DB_NAME|COVE_DB_USER|COVE_DB_MIGRATOR_USER|COVE_DB_VERIFY|COVE_DB_PARAMETERS) ;;
      COVE_NODE|COVE_NODE_ADDRESS|COVE_EVIDENCE_STORE|COVE_KEY_RING|COVE_DB_HOSTS|COVE_DB_LISTEN_PORT|COVE_DB_FILES|COVE_DB_PEER|COVE_APP_REPLICAS) ;;
      COVE_HOST_NAME|COVE_LISTEN|COVE_TLS|COVE_FILES|COVE_HTTP_PORT|COVE_HTTPS_PORT|COVE_HEALTH_PORT|COVE_OIDC_*|COVE_SAMPLE_DATA|COVE_SEED|COVE_SITE_NAME) ;;
      *) echo "$key='${OLD[$key]}'" ;;
    esac
  done
} > "$DIR/.env.new"
chmod 600 "$DIR/.env.new"; mv "$DIR/.env.new" "$DIR/.env"
}
# An installation of one machine that becomes the first of several first runs once more as it was, to move its files.
MOVE=0; if [ "$EXISTING" = 1 ] && [ "$NODE" = first ] && [ "$OLD_NODE" = one ]; then MOVE=1 NODE=one; fi
write_env

# ---------------------------------------------------------------------------------------------------------------
# Start
# ---------------------------------------------------------------------------------------------------------------
relabel
step "Starting COVE (the first start takes a minute or two)"
cd "$DIR"
LOG="$DIR/install.log"; : > "$LOG"; chmod 600 "$LOG"
failed() {
  local s id state code
  say ""
  say "COVE did not start. What the containers said last:"
  for s in db dbsetup migrate seed api worker; do
    id="$(docker compose ps -aq "$s" 2>/dev/null | head -1)"; [ -n "$id" ] || continue
    read -r state code < <(docker inspect -f '{{.State.Status}} {{.State.ExitCode}}' "$id" 2>/dev/null) || continue
    case "$state" in running) continue ;; exited) [ "$code" != 0 ] || continue ;; esac
    say "--- $s ($state, exit code $code)"; docker compose logs --no-log-prefix --tail 12 "$s" 2>&1 | sed 's/^/    /'
  done
  say ""
  if [ -n "$DB_PEER" ]; then say "The database:"; "$DIR/cove" db status 2>&1 | sed 's/^/    /' || true; say ""; fi
  say "The full output is in $LOG. '$DIR/cove status' and '$DIR/cove logs' show more."
  say "INSTALL.md has a section 'When it does not start'."
  exit 1
}
move_files() ( # reports, waiting uploads and the key ring go into the database; nothing is deleted where they were
  docker compose stop api worker >> "$LOG" 2>&1 && docker compose run --rm -T migrate </dev/null >> "$LOG" 2>&1 || exit 1
  said="$(docker compose run --rm -T --no-deps api files-to-database "$@" </dev/null 2>&1)" && status=0 || status=$?
  printf '%s\n' "$said" >> "$LOG"; printf '%s\n' "$said" > "$WORK/moved"
  printf '%s\n' "$said" | grep -vE '^ *Container |: next, set |with --accept-missing' | sed 's/^files-to-database: //; s/^/  /' || true
  exit "$status"
)
if [ "$MOVE" = 1 ]; then
  step "Moving reports, uploads and the key ring into the database"
  moved=0 hint=""; move_files || moved=$?
  if [ "$moved" = 65 ]; then
    reply=no
    if grep -qE 'Without the key ring|key ring: .*DAMAGED' "$WORK/moved"; then
      # Only a person at the screen may decide this, with words of its own: the keys open more than files.
      keys="Without the keys, everyone has to sign in again, and secrets that COVE stores, such as two-step sign-in and pasted keys, can never be read again."
      if [ "$INTERACTIVE" = 1 ]; then
        say "  $keys Put the key ring back first, if you have it anywhere, for example in a backup."
        printf 'To go on without it, type without keys. Anything else stops here: ' > /dev/tty; IFS= read -r reply < /dev/tty || reply=no
        [ "$reply" = "without keys" ] && reply=yes || reply=no
      fi
      hint=" $keys Put the key ring back, for example from a backup."
    else
      hint=" To go on without the missing files, unattended: ACCEPT_MISSING_FILES=yes."
      reply="${CFG[ACCEPT_MISSING_FILES]:-no}"
      if [ "$INTERACTIVE" = 1 ]; then
        say "  Going on means that these reports and uploads are gone for people. If the files may be somewhere else, for example in a backup, put them back first."
        printf 'Go on without them? (yes or no): ' > /dev/tty; IFS= read -r reply < /dev/tty || reply=no
      fi
    fi
    case "${reply,,}" in y|yes) moved=0; move_files --accept-missing || moved=$? ;; esac
  fi
  if [ "$moved" != 0 ]; then
    docker compose up -d --remove-orphans >> "$LOG" 2>&1 || failed
    die "the files could not be moved into the database (see above and $LOG). COVE runs on this machine alone, as before, and nothing was deleted. When the reason is gone, run ./install.sh --reconfigure again.$([ "$moved" != 65 ] || echo "$hint")"
  fi
  NODE=first; write_env
fi
if [ "$JOINING" = 1 ]; then
  step "Copying the database from $DB_PEER (this takes as long as the network needs for all of it)"
  said="$(docker compose run --rm -T --no-deps --entrypoint /bin/bash db /run/cove/dbshare.sh copy </dev/null 2>> "$LOG")" \
    || { tail -3 "$LOG" | sed 's/^/    /'; die "the database could not be copied (see above and $LOG). Nothing runs on this machine yet. Run the same command again when the reason is gone, or remove what is here: $DIR/cove uninstall --delete-data. The records on $DB_PEER are not touched by that."; }
  note "$(tail -1 <<< "$said")"
elif [ -n "$DB_PEER" ] && [ "$MAIN" = 1 ]; then
  # With two databases, nothing updates one just because COVE starts.
  docker compose up -d db >> "$LOG" 2>&1 && docker compose run --rm -T migrate </dev/null >> "$LOG" 2>&1 || failed
fi
docker compose up -d --remove-orphans >> "$LOG" 2>&1 || failed
health="127.0.0.1:${HEALTH_PORT:-$PORT}"
ready() ( # host:port -> 0 when /health/ready answers 200. Bash's own network access: curl may not be installed.
  exec 3<>"/dev/tcp/${1%%:*}/${1##*:}" || exit 1
  printf 'GET /health/ready HTTP/1.0\r\nHost: localhost\r\n\r\n' >&3
  IFS= read -r -t 5 line <&3 || exit 1
  [[ "$line" == *" 200"* ]]
)
provider() ( # host:port of the health port -> "ok", or the reason code COVE gives when it cannot use the identity provider
  exec 3<>"/dev/tcp/${1%%:*}/${1##*:}" || exit 1
  printf 'GET /health/sign-in HTTP/1.0\r\nHost: localhost\r\n\r\n' >&3
  answer="$(timeout 90 cat <&3 | tr -d '\r')"
  # The one from the settings only: {"status":..., "providers":[{"code":"settings","status":"ok","reason":null}, ...]}
  case "${answer#*\"code\":\"settings\",}" in
    "$answer") echo unknown ;;
    '"status":"ok"'*) echo ok ;;
    '"status":"failed","reason":"'*) answer="${answer#*\"code\":\"settings\",\"status\":\"failed\",\"reason\":\"}"; echo "${answer%%\"*}" ;;
    *) echo unknown ;;
  esac
)
provider_says() { # reason code, issuer address -> what to do, in plain words
  case "$1" in
    ok) echo "your identity provider answers" ;;
    certificate) echo "COVE does not trust the certificate of $2. Put your certificate authority's file (PEM) into $DIR/trusted-ca, then: $DIR/cove restart" ;;
    unreachable) echo "COVE cannot reach $2 from inside Docker. Check the name (it must resolve through DNS; a line in /etc/hosts is not enough), the port and the network" ;;
    settings) echo "there are no usable sign-in settings at $2. Check the whole issuer address, its path included" ;;
    *) echo "COVE could not check your identity provider. Look for 'Sign-in at' in: ./cove logs api" ;;
  esac
}
if [ "$DB_PEER" ] && [ "$MAIN" = 0 ]; then
  role="$(./cove db role 120)"
  [ "$role" = standby ] || [ "$JOINING" = 0 ] || failed
  if [ "$role" = standby ]; then note "the standby database runs"; else ./cove db status | sed 's/^/  /' || true; fi
fi
for i in $(seq 1 180); do
  [ "$APPS" != 0 ] || break
  if ready "$health" 2>/dev/null; then break; fi
  [ "$i" -lt 180 ] || failed
  # A one-time container that failed will not recover by waiting.
  for s in dbsetup migrate seed; do
    id="$(docker compose ps -aq "$s" 2>/dev/null | head -1)"; [ -n "$id" ] || continue
    [ "$(docker inspect -f '{{.State.Status}}{{.State.ExitCode}}' "$id" 2>/dev/null)" = "exited0" ] || [ "$(docker inspect -f '{{.State.Status}}' "$id" 2>/dev/null)" != exited ] || failed
  done
  sleep 2
done
[ "$APPS" = 0 ] || note "COVE answers"
if [ "$JOINING" = 1 ]; then
  said="$(./cove db asked 60)" || die "the standby has its copy and follows, but it is not ready to take over. $said"
  note "$DB_PEER can ask this machine, so it notices a take-over"
fi

if [ "$MODE" = sample ] && [ "$UPDATE" = 0 ]; then
  step "Loading the made-up sample data (about a minute)"
  if ! have curl; then
    say "  curl was not found, so the sample data was not loaded. COVE runs, but its pages are empty."
    say "  Install curl, then run: $DIR/cove sample-data"
  elif COVE_URL="http://$health" tools/sample-data.sh >> "$LOG" 2>&1; then note "loaded"
  else say "  The sample data did not load completely (see $LOG). Try again with: $DIR/cove sample-data"; fi
fi

if [ -n "$ADMIN_GROUP$ADMIN_USER" ]; then
  step "Letting the first administrator in"
  who=(--group "$ADMIN_GROUP"); [ -n "$ADMIN_GROUP" ] || who=(--user "$ADMIN_USER")
  if docker compose exec -T api dotnet /app/api/Cove.Api.dll grant --site "$SITE_CODE" --site-name "$SITE_NAME" "${who[@]}" --role platformAdministrator --name "COVE administrators" >> "$LOG" 2>&1; then
    note "${who[1]} is platform administrator of site '$SITE_CODE'"
  else
    say "  The grant did not work (see $LOG). COVE runs, but they cannot open anything until this succeeds:"
    say "    $DIR/cove grant --site $SITE_CODE --site-name \"$SITE_NAME\" ${who[*]} --role platformAdministrator"
  fi
fi

PROVIDER=ok
if [ -n "$OIDC_AUTHORITY" ]; then
  step "Asking your identity provider"
  authority="$OIDC_AUTHORITY"
  PROVIDER="$(provider "$health" 2>/dev/null || echo unknown)"
  if [ "$PROVIDER" = ok ]; then note "$(provider_says ok "$authority")"
  else say "  NOT WORKING YET: $(provider_says "$PROVIDER" "$authority")."; say "  COVE runs, but nobody can sign in through it until this is fixed. Check again with: $DIR/cove status"; fi
fi

# ---------------------------------------------------------------------------------------------------------------
# What to do next
# ---------------------------------------------------------------------------------------------------------------
# The setup code goes to the screen only: never into install.log or another file. 3 = COVE is set up already.
SETUP_CODE="" setup=3
if [ "$MODE" = install ] && [ "$NODE" != joined ] && [ "$MAIN$APPS" = 11 ]; then
  setup=0; SETUP_CODE="$(docker compose exec -T api dotnet /app/api/Cove.Api.dll setup-code </dev/null 2>/dev/null)" || setup=$?
  [ "$setup" != 0 ] || [ -n "$SETUP_CODE" ] || setup=1
fi
say ""
if [ "$APPS" = 0 ]; then
  say "This machine holds a database of COVE $VERSION and does not run COVE itself."
  [ "$NEW_AUTHORITY" = 0 ] || say "  The database has a new certificate authority. Every other machine needs a new join file, and does not reach the database until then."
  say "  Manage     $DIR/cove db status | db promote | db rejoin, and status | stop | start | logs | uninstall"
  say "  Guide      $DIR/docs/operations/several-machines.md"
  exit 0
fi
if [ "$PROVIDER" = ok ]; then say "COVE $VERSION is running."; else say "COVE $VERSION is running, but sign-in at your identity provider does not work yet (see above)."; fi
say "  Open       $(url)"
if [ "$NODE" != one ]; then
  say "  Balancer   send $HOST_NAME to $NODE_ADDRESS, port $PORT, as plain TCP (COVE ends the encryption itself)."
  say "             Health check: GET https://$NODE_ADDRESS:$PORT/health/ready expects 200"
fi
if [ -n "$DB_PEER" ] && [ "$MAIN" = 0 ]; then
  say "  Database   the main one is on $DB_PEER, and this machine holds the standby. See: $DIR/cove db status"
  say "             If $DB_PEER is lost: $DIR/cove db promote"
elif [ "$NODE" = first ]; then
  say "  Machines   to let another one join: $DIR/cove node invite --address ITS-ADDRESS"
  [ "$MOVED" = 0 ] || say "             This machine's address changed. The machines that joined need a new join file each."
fi
[ "$NEW_AUTHORITY" = 0 ] || say "             The database has a new certificate authority. Every other machine needs a new join file, and does not reach the database until then."
if [ "$TLS" = none ]; then
  say "             From another computer: ssh -L $PORT:127.0.0.1:$PORT USER@THIS-MACHINE, then open http://127.0.0.1:$PORT there"
fi
if [ "$MODE" = sample ]; then say "  Sign in    choose 'Full access (demo)' on the sign-in page. Everything in it is made up."
elif [ "$setup" = 0 ]; then
  say "  Setup code $SETUP_CODE"
  say "             Open the address, type this code and create the administrator. It works once."
  say "             For a code later: $DIR/cove setup-code"
elif [ "$setup" = 3 ]; then say "  Sign in    with your account"
else say "  Setup code COVE did not give one. Try: $DIR/cove setup-code"; fi
# A certificate that was chosen in the console wins over the file, so do not describe the file then.
chosen() ( exec 3<>"/dev/tcp/${health%%:*}/${health##*:}" && printf 'GET /health/certificate HTTP/1.0\r\nHost: localhost\r\n\r\n' >&3 && [[ "$(timeout 20 cat <&3)" == *'"source":"console"'* ]] )
if [ "$TLS" != none ] && chosen 2>/dev/null; then
  say "  Browsers   get the certificate that was chosen in the console, not the installer's file."
  say "             To use the file: $DIR/cove tls-reset"
elif [ "$TLS" = self-signed ]; then
  say "  Browsers   will warn, because COVE made its certificate itself. Compare this before you go on (SHA-256):"
  say "             $(boxed openssl x509 -noout -fingerprint -sha256 < "$DIR/secrets/tls_certificate" 2>/dev/null | sed 's/.*=//')"
  say "             To use your own: in the console, Admin -> Server certificate. Or: ./install.sh --reconfigure"
  [ "$NODE" = one ] || say "             Machines that join get the same one. A certificate chosen in the console reaches all of them at once."
fi
if [ "$NODE" = joined ]; then say "  Manage     $DIR/cove status | stop | start | logs | uninstall   (backups and invitations: where the main database is)"
else say "  Manage     $DIR/cove status | stop | start | logs | backup | restore | uninstall"; fi
say "  Guide      $DIR/INSTALL.md"
