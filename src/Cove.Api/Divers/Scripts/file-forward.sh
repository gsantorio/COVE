#!/bin/sh
# COVE diver @CODE@ (@NAME@). Made for one diver; the token in it works once and expires.
#
# What it does: reads files this host already has and sends them to COVE on a schedule, so nobody has to upload them.
#   zeek-forward         the TLS logs a Zeek sensor writes (ssl and x509), every hour. Where Zeek rotates its logs,
#                        each finished file is sent once, so COVE is up to two hours behind the sensor. Where it
#                        does not, the one log is sent again when it has grown, and COVE recognises what it has.
#   certificate-forward  the public certificates in a folder, once a day. Only certificate blocks leave this host:
#                        a file that also holds a private key gives its certificates and nothing else, and a file
#                        that is not a certificate is skipped.
# What it does not do: capture traffic, read any other file, change anything it reads, or open a port.
# It installs no service: one line in the installing user's crontab runs it. That user must be able to read the files.
# Settings, put before sh in the install command and saved in the diver's folder:
#   COVE_ZEEK_LOGS   the folder that holds Zeek's logs (the one with "current" in it). Found by itself in the usual places.
#   COVE_CERT_DIR    the folder of certificates to send. Required for certificate-forward.
set -eu
MODE="@KIND@"
COVE="${COVE_URL:?Set COVE_URL to the address of COVE, as shown with the install command}"
DIR="${COVE_DIVER_HOME:-$HOME/.cove-diver}/@CODE@"
need="curl awk sed find sort grep tail od"
if [ "$MODE" = zeek-forward ]; then need="$need gzip"; else need="$need openssl"; fi
for tool in $need; do
  command -v "$tool" >/dev/null 2>&1 || { echo "COVE diver: $tool is required and was not found" >&2; exit 1; }
done
umask 077
mkdir -p "$DIR"
printf '%s' "$COVE" > "$DIR/cove"

FROM=$(sed -n 's/^from=//p' "$DIR/settings" 2>/dev/null | head -1)
if [ "$MODE" = zeek-forward ]; then
  FROM="${COVE_ZEEK_LOGS:-$FROM}"
  if [ -z "$FROM" ]; then
    for d in /opt/zeek/logs /usr/local/zeek/logs /nsm/zeek/logs /var/log/zeek; do if [ -d "$d" ]; then FROM="$d"; break; fi; done
  fi
  [ -n "$FROM" ] || { echo "COVE diver: Zeek's logs were not found. Set COVE_ZEEK_LOGS to the folder that holds them (the one with 'current' in it)." >&2; exit 1; }
else
  FROM="${COVE_CERT_DIR:-$FROM}"
  [ -n "$FROM" ] || { echo "COVE diver: set COVE_CERT_DIR to the folder of certificates to send." >&2; exit 1; }
fi
[ -d "$FROM" ] && [ -r "$FROM" ] || { echo "COVE diver: $FROM is not a folder this user can read." >&2; exit 1; }
case "$FROM" in *'
'*) echo "COVE diver: the folder name must be one line." >&2; exit 1 ;; esac
printf 'from=%s\n' "$FROM" > "$DIR/settings"

if [ ! -s "$DIR/key" ]; then
  echo "COVE diver: enrolling @CODE@ with $COVE"
  host=$(hostname 2>/dev/null | tr -cd 'A-Za-z0-9._-' | cut -c1-200)
  # The token goes in through standard input, so it does not show in the list of running programs.
  reply=$(printf '{"token":"@TOKEN@","hostname":"%s","version":"@KIND@ 1"}' "$host" | curl -fsS -X POST "$COVE/divers/enrol" -H 'Content-Type: application/json' -d @-)
  key=$(printf '%s' "$reply" | sed -n 's/.*"key":"\([^"]*\)".*/\1/p')
  [ -n "$key" ] || { echo "COVE diver: enrollment was refused" >&2; exit 1; }
  printf '%s' "$key" > "$DIR/key"
fi

cat > "$DIR/send.sh" <<'COVE_SEND'
#!/bin/sh
# COVE diver @CODE@ (@NAME@): sends what is new in the folder named in the settings file beside this script.
set -eu
MODE="@KIND@"
DIR=$(cd "$(dirname "$0")" && pwd)
COVE=$(cat "$DIR/cove")
FROM=$(sed -n 's/^from=//p' "$DIR/settings" | head -1)
now() { date -u +%Y-%m-%dT%H:%M:%SZ; }
# One run at a time. A run that died leaves its marker behind; one older than six hours is not a running one.
if ! mkdir "$DIR/running" 2>/dev/null; then
  if [ -n "$(find "$DIR/running" -maxdepth 0 -mmin +360 2>/dev/null)" ]; then rmdir "$DIR/running" 2>/dev/null || true; mkdir "$DIR/running" 2>/dev/null || exit 0
  else echo "COVE diver: an earlier run is still going. This one was not started."; exit 0; fi
fi
WORK=$(mktemp -d)
trap 'rm -rf "$WORK"; rmdir "$DIR/running" 2>/dev/null || true' EXIT
if [ -f "$DIR/send.log" ]; then tail -n 400 "$DIR/send.log" > "$WORK/log" 2>/dev/null && cat "$WORK/log" > "$DIR/send.log" || true; fi
# The key goes in through a file, so it does not show in the list of running programs.
printf 'Authorization: Diver %s\nX-Cove-Diver-Version: @KIND@ 1\n' "$(cat "$DIR/key")" > "$WORK/headers"
deliver() { curl -fsS --retry 3 --retry-delay 10 --connect-timeout 15 --max-time 300 -X POST "$COVE/divers/deliveries" -H @"$WORK/headers" -H "Content-Type: $2" --data-binary "@$1" >/dev/null; }
# Files changed since the last run that was delivered in full. The first run looks back one day for logs, and takes
# every certificate. The mark for the next run is set before looking, so a file that changes meanwhile is sent again
# next time rather than missed; COVE recognises what it already has.
: > "$DIR/next"
sleep 1
changed() { if [ -f "$DIR/last" ]; then find -L "$FROM" -type f "$@" -newer "$DIR/last" 2>/dev/null; else find -L "$FROM" -type f "$@" 2>/dev/null; fi | sort; }
sent=0

if [ "$MODE" = zeek-forward ]; then
  first=""
  [ -f "$DIR/last" ] || first="-mtime -1"
  for log in x509 ssl; do
    # A sensor that rotates its logs gives finished files, and only those are sent: the log still being written
    # would be sent a second time when it is rotated. A sensor that never rotates has only that one log.
    if [ -n "$(find -L "$FROM" -type f \( -name "$log.*.log" -o -name "$log.*.log.gz" \) 2>/dev/null | head -1)" ]; then
      changed \( -name "$log.*.log" -o -name "$log.*.log.gz" \) $first > "$WORK/files"
    else
      changed -name "$log.log" > "$WORK/files"
    fi
    while IFS= read -r f; do
      rm -f "$WORK"/part.*
      case "$f" in *.gz) gzip -t "$f" 2>/dev/null || { echo "COVE diver: $f is not a finished gzip file and was skipped. It is sent once it changes."; continue; } ;; esac
      # A log COVE takes holds at most 100,000 entries, so a busier one goes in pieces, each with the log's own header
      # lines. A last line that Zeek has not finished writing is left for the next run.
      { case "$f" in
          *.gz) gzip -dc "$f" ;;
          *) if [ "$(tail -c 1 "$f" | od -An -c | tr -d ' ')" = '\n' ]; then cat "$f"; else sed '$d' "$f"; fi ;;
        esac 2>/dev/null || true; } | awk -v out="$WORK/part" -v max=50000 '
        /^#/ { if (!started) header = header $0 "\n"; next }
        { started = 1
          if (count % max == 0) { if (file != "") close(file); file = out "." (++n); printf "%s", header > file }
          print > file; count++ }'
      for part in "$WORK"/part.*; do
        [ -f "$part" ] || continue
        deliver "$part" text/plain
        sent=$((sent + 1))
      done
    done < "$WORK/files"
  done
  echo "COVE diver: sent $sent log files or pieces from $FROM at $(now)"
else
  : > "$WORK/bundle"
  held=0
  changed -size -2048k | head -5000 > "$WORK/files"
  flush() {
    [ "$held" -gt 0 ] || return 0
    deliver "$WORK/bundle" application/x-pem-file
    sent=$((sent + held)); held=0; : > "$WORK/bundle"
  }
  while IFS= read -r f; do
    # Only certificate blocks are taken. Whatever else a file holds, a private key included, stays here.
    if grep -q -- '-----BEGIN CERTIFICATE-----' "$f" 2>/dev/null; then
      awk '/-----BEGIN CERTIFICATE-----/ { on = 1 } on { print } /-----END CERTIFICATE-----/ { on = 0 }' "$f" > "$WORK/one"
    elif ! openssl x509 -inform DER -in "$f" -outform PEM -out "$WORK/one" 2>/dev/null; then
      continue
    fi
    cat "$WORK/one" >> "$WORK/bundle"
    held=$((held + $(grep -c -- '-----BEGIN CERTIFICATE-----' "$WORK/one" || true)))
    [ "$held" -lt 200 ] || flush
  done < "$WORK/files"
  flush
  echo "COVE diver: sent $sent certificates from $FROM at $(now)"
fi
# Says "still here" even when there was nothing new, so COVE can tell a quiet folder from a diver that stopped.
[ "$sent" -gt 0 ] || curl -fsS --connect-timeout 15 --max-time 60 -X POST "$COVE/divers/hello" -H @"$WORK/headers" >/dev/null
mv "$DIR/next" "$DIR/last"
COVE_SEND
chmod 700 "$DIR/send.sh"

# The schedule: one line in this user's crontab, replaced if this installer runs again. It is set before the first
# run, so a first run that cannot reach COVE is tried again by itself. Each diver gets its own minute.
if command -v crontab >/dev/null 2>&1; then
  sum=$(printf '%s' "@CODE@" | cksum | awk '{ print $1 }')
  if [ "$MODE" = zeek-forward ]; then when="$((sum % 60)) * * * *"; every="hour"; else when="$((sum % 60)) $((sum / 60 % 24)) * * *"; every="day"; fi
  { crontab -l 2>/dev/null | grep -vF "# COVE diver @CODE@" || true
    echo "$when sh $DIR/send.sh >> $DIR/send.log 2>&1 # COVE diver @CODE@"; } | crontab -
  echo "COVE diver: this now runs every $every. To stop it, remove the line marked 'COVE diver @CODE@' with: crontab -e"
else
  echo "COVE diver: crontab was not found, so no schedule was set. Run it yourself with: sh $DIR/send.sh"
fi

if ! sh "$DIR/send.sh"; then
  echo "COVE diver: the first run did not finish or could not be delivered. The diver is installed; run 'sh $DIR/send.sh' to try again." >&2
  exit 1
fi
