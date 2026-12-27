#!/usr/bin/env bash
# Installs COVE on this machine from the offline package. Nothing is downloaded: every image is in the package.
#
#   ./install.sh                       asks a few questions, then installs
#   ./install.sh --config answers.env  installs without asking (see answers.example.env)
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
ACTION=install CONFIG="" DIR="" NAME="" RECONFIGURE=0 SKIP_VERIFY=0 PUBLIC_KEY=""
while [ $# -gt 0 ]; do
  case "$1" in
    check|verify) ACTION="$1"; shift ;;
    --config) CONFIG="${2:-}"; [ -n "$CONFIG" ] || die "--config needs a file."; shift 2 ;;
    --dir) DIR="${2:-}"; [ -n "$DIR" ] || die "--dir needs a folder."; shift 2 ;;
    --project) NAME="${2:-}"; [ -n "$NAME" ] || die "--project needs a name."; shift 2 ;;
    --public-key) PUBLIC_KEY="${2:-}"; [ -n "$PUBLIC_KEY" ] || die "--public-key needs a file."; shift 2 ;;
    --reconfigure) RECONFIGURE=1; shift ;;
    --skip-verify) SKIP_VERIFY=1; shift ;;
    -h|--help|help) sed -n '2,13p' "${BASH_SOURCE[0]}" | sed 's/^# \{0,1\}//'; exit 0 ;;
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
MISSING_FILE="$(mktemp)"; trap 'rm -f "$MISSING_FILE"' EXIT

# Validators print the reason and fail.
mode_of() { case "$1" in 1|sample) echo sample ;; 2|install|empty|production) echo install ;; esac; }   # 'empty' and 'production' are the names of 0.2.0
v_mode() { [ -n "$(mode_of "$1")" ] || { echo "Choose 1 or 2 (or sample, install)."; return 1; }; }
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
CA_LIST=()
ask_all() {
  local name listen port certificate="" hint
  MODE="$(mode_of "$OLD_MODE")"
  if [ -z "$MODE" ] || [ -n "${CFG[MODE]+x}" ]; then
    qstep "How COVE should run"
    if [ "$INTERACTIVE" = 1 ]; then
      say "  1  sample   A look at COVE with made-up data and built-in accounts. Nothing of yours is in it."
      say "  2  install  COVE for your own use, starting empty. You create the administrator in the browser."
    fi
    MODE="$(answer MODE "Which one? (1 or 2)" "$MODE" v_mode)"; MODE="$(mode_of "$MODE")"
  fi
  PROJECT="$(setting PROJECT "$(was COMPOSE_PROJECT_NAME cove)" v_project)"

  # COVE brings its own PostgreSQL and asks nothing about it. A site's own PostgreSQL is named in an answers file.
  DATABASE="$(setting DATABASE "$(was COVE_DATABASE bundled)" v_database)"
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
    if [ "$INTERACTIVE" = 1 ]; then
      say "What will people type to reach COVE? 127.0.0.1 keeps COVE to this machine. To let other computers in,"
      say "give this machine's name, for example cove.example.test, or its address ($(machine_name))."
    fi
    HOST_NAME="$(answer HOST_NAME "Name or address" "$name" v_host)"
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
    port="$(was COVE_HTTPS_PORT "")"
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
  if [ -n "$CONFIG" ]; then die "the answers file lacks: $(tr '\n' ' ' < "$MISSING_FILE"). See answers.example.env."; fi
  die "there is no terminal to ask on. Give the answers in a file: ./install.sh --config answers.env (see answers.example.env)."
fi
if [ "$INTERACTIVE" = 0 ]; then
  step "Settings${CONFIG:+ from $CONFIG}"
  if [ "$DATABASE" = external ]; then note "$MODE, your PostgreSQL at $DB_HOST:$DB_PORT, database $DB_NAME"
  else note "$MODE, with its own PostgreSQL"; fi
  case "$TLS" in none) note "$(url), this machine only" ;; site) note "$(url), your certificate" ;; *) note "$(url), a certificate made on this machine" ;; esac
  [ -z "$OIDC_AUTHORITY" ] || note "sign-in also at $OIDC_AUTHORITY (redirect address there: $(url)/auth/callback)"
  note "folder $DIR"
fi
if [ "$EXISTING" = 1 ]; then
  [ "${OLD[COVE_DATABASE]:-bundled}" = "$DATABASE" ] || die "this installation uses the '${OLD[COVE_DATABASE]:-bundled}' database, and its records would not move to the other one. Install next to it with another --dir and --project."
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
boxed() { # runs a program of this machine, or the one in COVE's image when this machine has no openssl
  if have openssl; then "$@"
  else docker run --rm -i --network none --read-only --tmpfs /tmp --cap-drop ALL --security-opt no-new-privileges --entrypoint "$1" "$APP_IMAGE" "${@:2}"; fi
}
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

# ---------------------------------------------------------------------------------------------------------------
# Images
# ---------------------------------------------------------------------------------------------------------------
step "Loading the images (a few minutes the first time)"
for pair in "cove-app|$APP_IMAGE" "postgres|$DB_IMAGE"; do
  file="$PKG/images/${pair%%|*}.tar.gz"; ref="${pair#*|}"
  [ "$ref" != "$DB_IMAGE" ] || [ "$DATABASE" = bundled ] || continue
  [ -f "$file" ] || die "the package has no $(basename "$file"). Copy the package again."
  docker load -q -i "$file" >/dev/null || die "Docker could not load $(basename "$file")."
  docker image inspect "$ref" >/dev/null 2>&1 || die "$(basename "$file") was loaded, but it does not hold $ref. The package is inconsistent."
  note "loaded $ref"
done

# ---------------------------------------------------------------------------------------------------------------
# The installation folder
# ---------------------------------------------------------------------------------------------------------------
step "Writing $DIR"
mkdir -p "$DIR" || die "cannot create $DIR. Run as a user who may, or give another --dir."
[ -w "$DIR" ] || die "$DIR cannot be written by this account."
mkdir -p "$DIR/secrets" "$DIR/trusted-ca" "$DIR/connection-keys" "$DIR/tools/lib" "$DIR/bin" "$DIR/docs"
chmod 700 "$DIR" "$DIR/secrets"; chmod 755 "$DIR/trusted-ca" "$DIR/connection-keys"
# Containers run as their own users, so the files they read are world-readable inside a folder only the owner can enter.
install -m 644 "$PKG/compose.yaml" "$PKG/compose.database.yaml" "$PKG/compose.external.yaml" "$PKG/compose.builtin.yaml" "$PKG/compose.local.yaml" "$PKG/compose.production.yaml" "$PKG/dbsetup.sh" "$PKG/VERSION" "$PKG/LICENSE" "$DIR/"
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
[ "$MODE" != sample ] || gen demo_token_key

self_signed() { # a certificate of this machine's own, unless the present one is still good for this name
  local file="$DIR/secrets/tls_certificate" names n i made
  if [ "$OLD_TLS" = self-signed ] && [ -s "$file" ] && boxed openssl x509 -noout -checkend 2592000 < "$file" >/dev/null 2>&1 && names_host "$HOST_NAME" < "$file"; then
    note "kept the certificate made on this machine"; return
  fi
  names="DNS:localhost,IP:127.0.0.1"
  for n in "$HOST_NAME" "$(hostname 2>/dev/null || true)" "$(hostname -f 2>/dev/null || true)" "${LISTEN/#0.0.0.0/}" $(addresses); do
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

relabel() { # Docker with SELinux labeling refuses files without the container label. Not tested on such a machine.
  docker info --format '{{.SecurityOptions}}' 2>/dev/null | grep -q 'name=selinux' || return 0
  have chcon || { say "  WARNING: Docker uses SELinux here and chcon was not found. If COVE does not start, see INSTALL.md."; return 0; }
  chcon -R -t container_file_t "$DIR/secrets" "$DIR/trusted-ca" "$DIR/connection-keys" "$DIR/dbsetup.sh" 2>/dev/null \
    || say "  WARNING: could not label COVE's files for SELinux. If COVE does not start, see INSTALL.md."
}

[ ! -f "$DIR/.env" ] || cp -p "$DIR/.env" "$DIR/.env.previous"
if [ "$TLS" = site ]; then put "$TLS_CERT" tls_certificate; put "$TLS_KEY" tls_key; fi
if [ "$TLS" = self-signed ]; then self_signed; fi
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
  for f in oidc_client_secret cove_db_password; do stat -c '%n %Y' "secrets/$f" 2>/dev/null || true; done; } | sha256sum | cut -c1-16)"

base=compose.database.yaml; [ "$DATABASE" = bundled ] || base=compose.external.yaml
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
      COVE_HOST_NAME|COVE_LISTEN|COVE_TLS|COVE_FILES|COVE_HTTP_PORT|COVE_HTTPS_PORT|COVE_HEALTH_PORT|COVE_OIDC_*|COVE_SAMPLE_DATA|COVE_SEED|COVE_SITE_NAME) ;;
      *) echo "$key='${OLD[$key]}'" ;;
    esac
  done
} > "$DIR/.env.new"
chmod 600 "$DIR/.env.new"; mv "$DIR/.env.new" "$DIR/.env"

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
  say "The full output is in $LOG. '$DIR/cove status' and '$DIR/cove logs' show more."
  say "INSTALL.md has a section 'When it does not start'."
  exit 1
}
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
for i in $(seq 1 180); do
  if ready "$health" 2>/dev/null; then break; fi
  [ "$i" -lt 180 ] || failed
  # A one-time container that failed will not recover by waiting.
  for s in dbsetup migrate seed; do
    id="$(docker compose ps -aq "$s" 2>/dev/null | head -1)"; [ -n "$id" ] || continue
    [ "$(docker inspect -f '{{.State.Status}}{{.State.ExitCode}}' "$id" 2>/dev/null)" = "exited0" ] || [ "$(docker inspect -f '{{.State.Status}}' "$id" 2>/dev/null)" != exited ] || failed
  done
  sleep 2
done
note "COVE answers"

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
if [ "$MODE" = install ]; then
  setup=0; SETUP_CODE="$(docker compose exec -T api dotnet /app/api/Cove.Api.dll setup-code </dev/null 2>/dev/null)" || setup=$?
  [ "$setup" != 0 ] || [ -n "$SETUP_CODE" ] || setup=1
fi
say ""
if [ "$PROVIDER" = ok ]; then say "COVE $VERSION is running."; else say "COVE $VERSION is running, but sign-in at your identity provider does not work yet (see above)."; fi
say "  Open       $(url)"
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
fi
say "  Manage     $DIR/cove status | stop | start | logs | backup | restore | uninstall"
say "  Guide      $DIR/INSTALL.md"
