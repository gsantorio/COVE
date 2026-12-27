#!/bin/sh
# COVE diver: scan of @RANGE@ for TLS and SSH. Made for one diver (@CODE@); the token in it works once and expires.
#
# What it does: finds hosts in @RANGE@ that answer on common TLS ports, completes TLS handshakes offering one
# key-exchange group at a time, reads public certificate details and the kind of signature the server proves itself
# with, and sends the result to COVE. On mail, directory
# and database ports it first asks the service to switch to TLS (STARTTLS), which every client of that service does.
# It also finds SSH servers: it reads the line an SSH server sends to every caller, which names its software and
# often its operating system, and the lists of methods the server offers: key exchange, host keys, ciphers and MACs.
# Both arrive before any login, and the diver hangs up without starting one.
# Public names: before every scan it asks COVE for the host names a person listed for this diver, and tests each one
# by TLS on port 443 only, sending the name as a browser would. It tests no name that is not on that answer.
# What it does not do: log in to anything, send application data, try passwords, or scan outside @RANGE@ and
# those listed names.
# Besides @RANGE@, the listed names and COVE it asks this host's DNS resolver, and the default gateway, for the
# names of the addresses it found and the addresses of the listed names.
# It repeats the scan every 6 hours from the installing user's crontab, so new and changed servers are found without
# anyone asking. Set COVE_SCAN_EVERY_HOURS to another number of hours (1 to 23), or to 0 for no schedule.
# Settings given with the install command are saved in the diver's folder, so every later scan is the same scan:
#   COVE_SCAN_PORTS      TLS ports, for example "443 8443". Default: a list of common ones.
#   COVE_SCAN_STARTTLS   ports that need a STARTTLS step, as port:protocol. Empty for none.
#   COVE_SCAN_SSH_PORTS  SSH ports. Default "22 2222". Empty for no SSH.
#   COVE_SCAN_EXCLUDE    addresses the scan must never touch, for example fragile devices.
#   COVE_SCAN_PARALLEL   how many addresses are tried at once. Default 32.
# It installs no service. To scan at any time, run:  sh ~/.cove-diver/@CODE@/scan.sh
set -eu
COVE="${COVE_URL:?Set COVE_URL to the address of COVE, as shown with the install command}"
DIR="${COVE_DIVER_HOME:-$HOME/.cove-diver}/@CODE@"
for tool in curl openssl awk sed nc timeout od grep sort find; do
  command -v "$tool" >/dev/null 2>&1 || { echo "COVE diver: $tool is required and was not found. On macOS, 'timeout' comes with the coreutils package." >&2; exit 1; }
done
umask 077
mkdir -p "$DIR"
printf '%s' "$COVE" > "$DIR/cove"

# One line per setting. A setting given now replaces the saved one; one not given keeps what an earlier install saved.
saved() { sed -n "s/^$1=//p" "$DIR/settings" 2>/dev/null | head -1; }
# keep <name> <value, or "unset"> <characters a value may hold>
keep() {
  if [ "$2" != unset ]; then echo "$1=$(printf '%s' "$2" | tr -c "$3 " ' ' | tr -s ' ' | sed 's/^ //; s/ $//')"
  elif grep -q "^$1=" "$DIR/settings" 2>/dev/null; then echo "$1=$(saved "$1")"; fi
}
{
  keep ports "${COVE_SCAN_PORTS-unset}" '0-9'
  keep starttls "${COVE_SCAN_STARTTLS-unset}" '0-9a-z:'
  keep sshports "${COVE_SCAN_SSH_PORTS-unset}" '0-9'
  keep exclude "${COVE_SCAN_EXCLUDE-unset}" '0-9.'
  keep parallel "${COVE_SCAN_PARALLEL-unset}" '0-9'
  # The TLS library and search path of the installing shell, so a scan started by cron uses the same OpenSSL.
  echo "openssl=$(command -v openssl)"
  echo "path=$PATH"
} > "$DIR/settings.new"
mv "$DIR/settings.new" "$DIR/settings"

if [ ! -s "$DIR/key" ]; then
  echo "COVE diver: enrolling @CODE@ with $COVE"
  host=$(hostname 2>/dev/null | tr -cd 'A-Za-z0-9._-' | cut -c1-200)
  # The token goes in through standard input, so it does not show in the list of running programs.
  reply=$(printf '{"token":"@TOKEN@","hostname":"%s","version":"tls-scan 5"}' "$host" | curl -fsS -X POST "$COVE/divers/enrol" -H 'Content-Type: application/json' -d @-)
  key=$(printf '%s' "$reply" | sed -n 's/.*"key":"\([^"]*\)".*/\1/p')
  [ -n "$key" ] || { echo "COVE diver: enrollment was refused" >&2; exit 1; }
  printf '%s' "$key" > "$DIR/key"
fi

cat > "$DIR/scan.sh" <<'COVE_SCAN'
#!/bin/sh
# COVE scan of @RANGE@ for diver @CODE@. TLS handshakes and SSH greetings only, never a login. Outside the range it
# contacts COVE, this host's DNS resolver and default gateway to ask for names, and port 443 of the public names a
# person listed for this diver in COVE.
set -eu
DIR=$(cd "$(dirname "$0")" && pwd)
COVE=$(cat "$DIR/cove")
RANGE="@RANGE@"
VERSION="tls-scan 5"
has() { grep -q "^$1=" "$DIR/settings" 2>/dev/null; }
setting() { sed -n "s/^$1=//p" "$DIR/settings" 2>/dev/null | head -1; }
# A value given for this run wins, then the saved setting, then the default. An empty value means "none".
choose() { if [ "$2" != unset ]; then printf '%s' "$2"; elif has "$1"; then setting "$1"; else printf '%s' "$3"; fi; }
if has path; then PATH=$(setting path); export PATH; fi
OPENSSL=$(setting openssl); [ -n "$OPENSSL" ] && [ -x "$OPENSSL" ] || OPENSSL=openssl
PORTS=$(choose ports "${COVE_SCAN_PORTS-unset}" "443 8443 4443 10443 8006 9443 6443 2376 5001 636 3269 993 995 465 853 8883 5671 9093 6380 6514 2083 5986 10250")
STARTTLS=$(choose starttls "${COVE_SCAN_STARTTLS-unset}" "25:smtp 587:smtp 143:imap 110:pop3 389:ldap 5432:postgres 3306:mysql 21:ftp")
SSH_PORTS=$(choose sshports "${COVE_SCAN_SSH_PORTS-unset}" "22 2222")
EXCLUDE=$(choose exclude "${COVE_SCAN_EXCLUDE-unset}" "")
PARALLEL=$(choose parallel "${COVE_SCAN_PARALLEL-unset}" "32")
case "$PARALLEL" in ''|*[!0-9]*|0) PARALLEL=32 ;; esac
now() { date -u +%Y-%m-%dT%H:%M:%SZ; }

# One scan at a time. A scan that died leaves its marker behind; one older than six hours is not a running scan.
if ! mkdir "$DIR/running" 2>/dev/null; then
  if [ -n "$(find "$DIR/running" -maxdepth 0 -mmin +360 2>/dev/null)" ]; then rmdir "$DIR/running" 2>/dev/null || true; mkdir "$DIR/running" 2>/dev/null || exit 0
  else echo "COVE diver: an earlier scan is still running. This one was not started."; exit 0; fi
fi
WORK=$(mktemp -d)
trap 'rm -rf "$WORK"; rmdir "$DIR/running" 2>/dev/null || true' EXIT
# The log keeps the last scans, not only the newest, so an earlier error can still be read.
if [ -f "$DIR/scan.log" ]; then tail -n 400 "$DIR/scan.log" > "$WORK/log" 2>/dev/null && cat "$WORK/log" > "$DIR/scan.log" || true; fi
echo "COVE diver: scan started $(now)"

clean() { printf '%s' "$1" | tr -d '"\\' | tr -d '\000-\037' | cut -c1-200; }
text() { if [ -n "$1" ]; then printf '"%s"' "$(clean "$1")"; else printf 'null'; fi; }

TLSLIB=$("$OPENSSL" version | cut -d' ' -f1-2)
CLASSICAL="X25519 secp256r1 secp384r1"
PQ=""
for g in X25519MLKEM768 SecP256r1MLKEM768 SecP384r1MLKEM1024 MLKEM768 MLKEM1024; do
  # A group this TLS library does not know cannot be offered, so it is left out rather than reported as refused.
  if "$OPENSSL" list -tls-groups 2>/dev/null | tr ':' '\n' | grep -qix "$g"; then PQ="$PQ $g"; fi
done
if [ -z "$PQ" ]; then
  echo "COVE diver: $TLSLIB cannot offer ML-KEM groups. Endpoints will be recorded as not tested for post-quantum key exchange. Use OpenSSL 3.5 or newer for a full result." >&2
  VERSION="$VERSION ($TLSLIB, cannot test ML-KEM)"
else
  VERSION="$VERSION ($TLSLIB)"
fi

awk -v cidr="$RANGE" 'BEGIN {
  split(cidr, p, "/"); split(p[1], o, ".")
  base = o[1] * 16777216 + o[2] * 65536 + o[3] * 256 + o[4]
  n = 2 ^ (32 - p[2]); base = base - (base % n)
  lo = (n > 2) ? 1 : 0; hi = (n > 2) ? n - 2 : n - 1
  for (i = lo; i <= hi; i++) { a = base + i; printf "%d.%d.%d.%d\n", int(a / 16777216), int(a / 65536) % 256, int(a / 256) % 256, a % 256 }
}' > "$WORK/all"
printf '%s\n' $EXCLUDE > "$WORK/exclude"
grep -vxF -f "$WORK/exclude" "$WORK/all" > "$WORK/addresses" || true
total=$(wc -l < "$WORK/addresses" | tr -d ' ')
left_out=$(( $(wc -l < "$WORK/all" | tr -d ' ') - total ))
echo "COVE diver: looking for TLS and SSH services on $total addresses in $RANGE ($left_out left out on request)"

# Which protocol a port needs before TLS starts, or nothing for a port that speaks TLS at once.
starttls_of() { for pair in $STARTTLS; do if [ "${pair%%:*}" = "$1" ]; then printf '%s' "${pair#*:}"; return; fi; done; }
TLS_PORTS="$PORTS"
for pair in $STARTTLS; do TLS_PORTS="$TLS_PORTS ${pair%%:*}"; done
TLS_PORTS=$(printf '%s\n' $TLS_PORTS | sort -un | tr '\n' ' ')

mkdir -p "$WORK/open" "$WORK/ssh"
answers() { nc -z -w "$3" "$1" "$2" 2>/dev/null; }
running=0
while read -r a; do
  ( for p in $TLS_PORTS; do if answers "$a" "$p" 1; then echo "$p" >> "$WORK/open/$a"; fi; done
    # A host with only SSH still gets a file here, so the loop below visits it.
    for p in $SSH_PORTS; do if answers "$a" "$p" 1; then echo "$p" >> "$WORK/ssh/$a"; : >> "$WORK/open/$a"; fi; done
    # One lost packet should not hide a service. On a host that answered somewhere, the ports that looked closed are
    # tried once more with a longer wait. Addresses that answered nowhere are left alone.
    if [ -f "$WORK/open/$a" ]; then
      for p in $TLS_PORTS; do grep -qx "$p" "$WORK/open/$a" || { if answers "$a" "$p" 2; then echo "$p" >> "$WORK/open/$a"; fi; }; done
      for p in $SSH_PORTS; do grep -qx "$p" "$WORK/ssh/$a" 2>/dev/null || { if answers "$a" "$p" 2; then echo "$p" >> "$WORK/ssh/$a"; fi; }; done
    fi ) &
  running=$((running + 1))
  if [ "$running" -ge "$PARALLEL" ]; then wait; running=0; fi
done < "$WORK/addresses"
wait

# Public names. A person lists them for this diver in COVE and states that the organization owns each one or may
# test it. The list is asked for before every scan, so a name taken off it is not tested again. A name is tested by
# TLS on port 443 only: no other port, no SSH, no page is asked for. Nothing is tested that is not on the answer.
mkdir -p "$WORK/public" "$WORK/publicaddr" "$WORK/state"
printf 'Authorization: Diver %s\nX-Cove-Diver-Version: %s\n' "$(cat "$DIR/key")" "$(clean "$VERSION" | cut -c1-64)" > "$WORK/headers"
listed_names=0
if curl -fsS --connect-timeout 15 --max-time 60 "$COVE/divers/names" -H @"$WORK/headers" > "$WORK/names" 2>/dev/null; then
  for n in $(tr -d '\r' < "$WORK/names" | grep -E '^[a-z0-9]([a-z0-9-]*[a-z0-9])?(\.[a-z0-9]([a-z0-9-]*[a-z0-9])?)*\.[a-z]{2,63}$' | head -50 || true); do
    listed_names=$((listed_names + 1))
    # The address the name has now. Every handshake of this scan goes to that one address, with the name sent.
    to=$(nslookup "$n" 2>/dev/null | sed '1,/^$/d' | sed -n 's/^Address[es]*:[[:space:]]*\([0-9][0-9]*\.[0-9][0-9]*\.[0-9][0-9]*\.[0-9][0-9]*\)$/\1/p' | head -1)
    if [ -z "$to" ]; then echo notResolved > "$WORK/state/$n"; continue; fi
    # An address the scan was told never to touch stays untouched, also when a listed name leads to it.
    if grep -qxF "$to" "$WORK/exclude"; then echo "COVE diver: $n leads to $to, which is left out on request. It is not tested."; echo noAnswer > "$WORK/state/$n"; continue; fi
    if answers "$to" 443 3 || answers "$to" 443 5; then echo 443 > "$WORK/public/$n"; echo "$to" > "$WORK/publicaddr/$n"; echo noTls > "$WORK/state/$n"
    else echo noAnswer > "$WORK/state/$n"; fi
  done
  [ "$listed_names" = 0 ] || echo "COVE diver: $listed_names public names are listed for this diver in COVE. Each is tested on port 443 only."
else
  echo "COVE diver: COVE gave no list of public names, so none is tested in this scan."
fi

handshake() { timeout 10 "$OPENSSL" s_client -connect "$1:$2" $3 </dev/null 2>/dev/null || true; }
# The cipher of a completed handshake; nothing when no handshake completed.
cipher() { printf '%s\n' "$1" | sed -n 's/^New, [A-Za-z0-9./]*, Cipher is \([A-Za-z0-9_-]*\)$/\1/p' | head -1; }
# The TLS version in use. The session block states it. The "New," line names the version a cipher belongs to, which
# for an older cipher is not the version spoken, so it is used only when there is no session block.
version() {
  v=$(printf '%s\n' "$1" | sed -n 's/^ *Protocol *: *\([A-Za-z]*v[0-9.]*\) *$/\1/p' | head -1)
  [ -n "$v" ] || v=$(printf '%s\n' "$1" | sed -n 's/^New, \([A-Za-z]*v[0-9.]*\), Cipher is [^(].*/\1/p' | head -1)
  printf '%s' "$v"
}
# The key-exchange group the two sides settled on, under the name COVE uses; nothing when no group was used, as
# with RSA key transport.
group() {
  g=$(printf '%s\n' "$1" | sed -n 's/^Negotiated TLS1\.3 group: *\([A-Za-z0-9_-]*\).*/\1/p' | head -1)
  if [ -z "$g" ]; then
    # Older TLS libraries call it the server's temporary key, newer ones the peer's.
    k=$(printf '%s\n' "$1" | sed -n -e 's/^Server Temp Key: *//p' -e 's/^Peer Temp Key: *//p' | head -1)
    case "$k" in
      # Only the size is known here, not which group: ffdhe2048 is the name of one exact group.
      DH,*) g="DH-$(printf '%s' "$k" | sed -n 's/^DH, *\([0-9]*\) bits.*/\1/p')" ;;
      ECDH,*) g=$(printf '%s' "$k" | sed -n 's/^ECDH, *\([A-Za-z0-9-]*\),.*/\1/p') ;;
      *,*) g=${k%%,*} ;;
    esac
  fi
  case "$g" in prime256v1|P-256) g=secp256r1 ;; P-384) g=secp384r1 ;; P-521) g=secp521r1 ;; esac
  printf '%s' "$g" | tr -cd 'A-Za-z0-9_-' | cut -c1-64
}
# What the server signed the handshake with, to prove that the certificate is its own. A new TLS library prints the
# name of the TLS standard (rsa_pss_rsae_sha256, mldsa65); an older one a kind and a hash, written here as
# RSA-PSS+SHA256. Nothing when the server signed nothing, as with RSA key transport.
signature_of() {
  s=$(printf '%s\n' "$1" | sed -n 's/^Peer signature type: *//p' | head -1 | tr -cd 'A-Za-z0-9_-' | cut -c1-48)
  h=$(printf '%s\n' "$1" | sed -n 's/^Peer signing digest: *//p' | head -1 | tr -cd 'A-Za-z0-9-' | cut -c1-12)
  case "$s" in ''|*_*|mldsa*|ed25519|ed448|Ed25519|Ed448) h="" ;; esac
  case "$h" in ''|UNDEF|undef) printf '%s' "$s" ;; *) printf '%s+%s' "$s" "$h" ;; esac
}
# Whether a handshake that offered only group $2 really used it. A quantum-safe group is offered under TLS 1.3 only,
# the one version that can carry it. A classical group counts when TLS 1.3 was spoken or when the server answered with
# an elliptic-curve key of its own; a TLS 1.2 server that fell back to RSA or plain Diffie-Hellman used no such group.
used() {
  [ -n "$(cipher "$1")" ] || return 1
  got=$(group "$1")
  if [ -n "$got" ]; then [ "$(printf '%s' "$got" | tr 'A-Z' 'a-z')" = "$(printf '%s' "$2" | tr 'A-Z' 'a-z')" ]; return; fi
  [ "$(version "$1")" = TLSv1.3 ]
}

# What an SSH server says to anyone who connects, before any login: its identification line, then its key exchange
# offer. The diver sends only its own identification line, reads those two, and hangs up. Prints up to seven lines:
# "banner ...", "kex a,b,c", "hostkeys a,b,c", then "ciphers a,b,c" and "macs a,b,c" for each direction.
ssh_greeting() {
  { printf 'SSH-2.0-COVE_scan\r\n'; sleep 2; } | timeout 6 nc -w 4 "$1" "$2" 2>/dev/null | head -c 16384 | od -An -v -tx1 | tr '\n' ' ' | LC_ALL=C awk '
    function hex(s,  i, n) { n = 0; for (i = 1; i <= length(s); i++) n = n * 16 + index("0123456789abcdef", substr(s, i, 1)) - 1; return n }
    function word(at) { return b[at] * 16777216 + b[at + 1] * 65536 + b[at + 2] * 256 + b[at + 3] }
    { for (i = 1; i <= NF; i++) b[++n] = hex($i) }
    END {
      p = 1; banner = ""
      # A server may send other lines before its identification; the identification starts with SSH-.
      while (p <= n && p < 4000) {
        line = ""
        while (p <= n && b[p] != 10) { if (b[p] >= 32 && b[p] < 127) line = line sprintf("%c", b[p]); p++ }
        p++
        if (substr(line, 1, 4) == "SSH-") { banner = line; break }
      }
      if (banner == "") exit
      print "banner " banner
      # The first packet after it is the key exchange offer (type 20): 16 random bytes, then lists of names.
      if (p + 22 > n || b[p + 5] != 20) exit
      q = p + 22
      for (k = 1; k <= 6; k++) {
        l = word(q); q += 4
        if (l > 8000 || q + l - 1 > n) exit
        s = ""; for (j = 0; j < l; j++) if (b[q + j] > 32 && b[q + j] < 127) s = s sprintf("%c", b[q + j])
        q += l
        print (k == 1 ? "kex " : k == 2 ? "hostkeys " : k <= 4 ? "ciphers " : "macs ") s
      }
    }'
}
# One list of an SSH greeting. Ciphers and MACs come once for each direction, nearly always the same: each name counts once.
ssh_list() { printf '%s\n' "$1" | sed -n "s/^$2 //p" | tr ',' '\n' | awk 'NF && !seen[$0]++' | tr '\n' ','; }
# A comma-separated list of method names as a JSON list: at most 64 names, each of plain characters only.
names_json() {
  printf '%s' "$1" | tr ',' '\n' | grep -E '^[A-Za-z0-9@._+-]{1,64}$' | head -128 | sed 's/.*/"&"/' | tr '\n' ',' | sed 's/,$//'
}

GATEWAY=$(ip route 2>/dev/null | awk '/^default/ { print $3; exit }')
hostname_ok() { printf '%s' "$1" | grep -Eq '^[A-Za-z0-9]([A-Za-z0-9-]*[A-Za-z0-9])?(\.[A-Za-z0-9]([A-Za-z0-9-]*[A-Za-z0-9])?)*$'; }
# The name the network gives an address: reverse DNS from this host's resolver, then from the default gateway,
# which on a small network is usually the DHCP server that knows the local names.
reverse() {
  for server in "" "$GATEWAY"; do
    n=$(nslookup "$1" $server 2>/dev/null | sed -n 's/.*name = \(.*\)$/\1/p' | head -1 | sed 's/\.$//' | cut -c1-200)
    if [ -n "$n" ] && hostname_ok "$n"; then printf '%s' "$n"; return; fi
  done
}

# Public details of one certificate, as the inside of a JSON object. Fields are read from lines that begin the way
# OpenSSL writes them, never from text inside a name, and a key size must be a plain number.
x() { printf '%s\n' "$PEM" | "$OPENSSL" x509 -noout "$@" 2>/dev/null || true; }
when() {
  d=$(x "$1" -dateopt iso_8601 | sed 's/.*=//; s/ /T/')
  # An older TLS library has no ISO option and writes "Dec 24 05:07:44 2044 GMT".
  [ -n "$d" ] || d=$(x "$1" | sed 's/.*=//' | awk '{ m = (index("JanFebMarAprMayJunJulAugSepOctNovDec", $1) + 2) / 3; if (m >= 1 && m == int(m) && NF >= 4) printf "%04d-%02d-%02dT%sZ", $4, m, $2, $3 }')
  printf '%s' "$d"
}
certificate_fields() {
  sha=$(x -fingerprint -sha256 | sed 's/.*=//; s/://g' | tr 'A-F' 'a-f')
  [ ${#sha} -eq 64 ] || return 1
  subject=$(x -subject -nameopt RFC2253 | sed -n 's/.*CN=\([^,]*\).*/\1/p')
  issuer=$(x -issuer -nameopt RFC2253 | sed -n 's/.*CN=\([^,]*\).*/\1/p')
  serial=$(x -serial | sed 's/.*=//')
  details=$(x -text)
  key_algorithm=$(printf '%s\n' "$details" | sed -n 's/^ *Public Key Algorithm: *//p' | head -1)
  key_bits=$(printf '%s\n' "$details" | sed -n 's/^ *\(RSA \)\{0,1\}Public-Key: (\([1-9][0-9]\{0,5\}\) bit.*/\2/p' | head -1)
  signature=$(printf '%s\n' "$details" | sed -n 's/^ *Signature Algorithm: *//p' | head -1)
  printf '"sha256":"%s","subject":%s,"issuer":%s,"notBefore":%s,"notAfter":%s,"serial":%s,"keyAlgorithm":%s,"keyBits":%s,"signatureAlgorithm":%s' \
    "$sha" "$(text "$subject")" "$(text "$issuer")" "$(text "$(when -startdate)")" "$(text "$(when -enddate)")" "$(text "$serial")" "$(text "$key_algorithm")" "${key_bits:-null}" "$(text "$signature")"
}

hosts=0
endpoints=0
sshservers=0
unread=0
first_host=1
STARTED=$(now)
printf '{"schema":"cove.tls-scan/1","scanId":"@CODE@-%s","scanner":"COVE scan diver 5","tls":"%s","range":"%s","startedAt":"%s","addressesTried":%s,"hosts":[' \
  "$(date -u +%Y%m%dT%H%M%SZ)" "$(clean "$TLSLIB")" "$RANGE" "$STARTED" "$total" > "$WORK/doc"
for file in "$WORK"/open/* "$WORK"/public/*; do
  [ -f "$file" ] || continue
  a=$(basename "$file")
  listed=""
  case "$file" in "$WORK"/public/*) listed=1 ;; esac
  if [ -n "$listed" ]; then name="$a"; a=$(cat "$WORK/publicaddr/$name"); else name=$(reverse "$a"); fi
  fragments=""
  silent=""
  certname=""
  for p in $(sort -n "$file"); do
    start=$(starttls_of "$p")
    opts=""
    [ -z "$start" ] || opts="-starttls $start"
    # A client sends the name it wants; many servers pick their certificate, or refuse, by it. So the name the
    # network gives this address is sent when there is one, and the handshake is tried without it when that fails.
    sni=""
    out=""
    if [ -n "$listed" ]; then
      # A public name is asked for by name every time. Without it, an address shared by many sites answers for
      # another one, and that answer would be recorded under this name.
      opts="$opts -servername $name"
      out=$(handshake "$a" "$p" "$opts -showcerts")
    else
      if [ -n "$name" ]; then out=$(handshake "$a" "$p" "$opts -showcerts -servername $name"); [ -z "$(cipher "$out")" ] || sni="$name"; fi
      [ -n "$(cipher "$out")" ] || out=$(handshake "$a" "$p" "$opts -showcerts")
    fi
    # Last, the oldest protocol versions and ciphers, which a current TLS library leaves off by default. A server
    # that answers only to these is worth knowing about.
    old=""
    if [ -z "$(cipher "$out")" ]; then
      out=$(handshake "$a" "$p" "$opts -showcerts -cipher ALL:@SECLEVEL=0")
      [ -z "$(cipher "$out")" ] || old="-cipher ALL:@SECLEVEL=0"
    fi
    suite=$(cipher "$out")
    if [ -z "$suite" ]; then
      # The port is open and no TLS handshake completed. It is named, so it does not pass for "nothing there".
      silent="$silent,\"$p\""
      unread=$((unread + 1))
      continue
    fi
    [ -z "$sni" ] || opts="$opts -servername $sni"
    if [ -n "$listed" ]; then sni="$name"; echo tested > "$WORK/state/$name"; fi
    opts="$opts $old"
    protocol=$(version "$out")
    chosen=$(group "$out")
    signed=$(signature_of "$out")
    at=$(now)
    accepted=""; refused=""; again=""
    if [ "$protocol" = TLSv1.3 ]; then try="$PQ $CLASSICAL"; else try="$CLASSICAL"; fi
    for g in $try; do
      extra=""
      case " $PQ " in *" $g "*) extra="-tls1_3" ;; esac
      if used "$(handshake "$a" "$p" "$opts $extra -groups $g")" "$g"; then accepted="$accepted,\"$g\""; else again="$again $g"; fi
    done
    # A failed handshake is a refusal only if it fails twice while the server still answers a plain one.
    # Anything else is a slow or dropped reply: the group is left out, which COVE reads as not tested.
    failed=""
    for g in $again; do
      extra=""
      case " $PQ " in *" $g "*) extra="-tls1_3" ;; esac
      if used "$(handshake "$a" "$p" "$opts $extra -groups $g")" "$g"; then accepted="$accepted,\"$g\""; else failed="$failed $g"; fi
    done
    if [ -n "$failed" ] && [ -n "$(cipher "$(handshake "$a" "$p" "$opts")")" ]; then
      for g in $failed; do refused="$refused,\"$g\""; done
    fi
    # A server that speaks only an older TLS version cannot accept a quantum-safe group at all. That is a result,
    # not a gap, so those groups are recorded as refused without knocking again for each.
    if [ "$protocol" != TLSv1.3 ]; then for g in $PQ; do refused="$refused,\"$g\""; done; fi

    certificate=""; chain=""
    printf '%s\n' "$out" | awk -v dir="$WORK" '/-----BEGIN CERTIFICATE-----/ { n++; on = 1 } on { print > (dir "/cert" n) } /-----END CERTIFICATE-----/ { on = 0; close(dir "/cert" n) }'
    position=0
    for pemfile in "$WORK"/cert1 "$WORK"/cert2 "$WORK"/cert3 "$WORK"/cert4 "$WORK"/cert5; do
      [ -f "$pemfile" ] || continue
      PEM=$(cat "$pemfile")
      position=$((position + 1))
      fields=$(certificate_fields) || continue
      if [ "$position" = 1 ]; then
        subject=$(x -subject -nameopt RFC2253 | sed -n 's/.*CN=\([^,]*\).*/\1/p')
        # DNS names the certificate was issued for (never wildcards), as a JSON list.
        sans=$(x -ext subjectAltName | tr ',' '\n' | sed -n 's/^ *DNS:\(.*\)$/\1/p' | grep -v '\*' | head -20 || true)
        names=""
        for n in $sans; do if hostname_ok "$n"; then names="$names,\"$n\""; fi; done
        if [ -z "$name" ] && [ -z "$certname" ]; then
          for n in $sans "$subject"; do
            # A name on a certificate is only a claim (devices ship with vendor names), so it is taken as the host's
            # name only when DNS resolves it to this very address.
            case "$n" in *.*) if hostname_ok "$n" && nslookup "$n" 2>/dev/null | sed '1,/^$/d' | grep -Eq "Address(es)?: *$a\$"; then certname="$n"; break; fi ;; esac
          done
        fi
        certificate=$(printf ',"certificate":{%s,"names":[%s]}' "$fields" "${names#,}")
      else
        chain="$chain,{$fields}"
      fi
    done
    rm -f "$WORK"/cert[0-9]*
    fragments="$fragments,$(printf '{"port":%s,"observedAt":"%s","protocol":%s,"cipher":%s,"group":%s,"signature":%s,"starttls":%s,"sni":%s,"groupsAccepted":[%s],"groupsRefused":[%s]%s,"chain":[%s]}' \
      "$p" "$at" "$(text "$protocol")" "$(text "$suite")" "$(text "$chosen")" "$(text "$signed")" "$(text "$start")" "$(text "$sni")" "${accepted#,}" "${refused#,}" "$certificate" "${chain#,}")"
    endpoints=$((endpoints + 1))
  done
  ssh=""
  if [ -z "$listed" ] && [ -f "$WORK/ssh/$a" ]; then
    for p in $(sort -n "$WORK/ssh/$a"); do
      greeting=$(ssh_greeting "$a" "$p")
      banner=$(printf '%s\n' "$greeting" | sed -n 's/^banner //p' | head -1)
      [ -n "$banner" ] || continue
      kex=$(names_json "$(ssh_list "$greeting" kex)")
      hostkeys=$(names_json "$(ssh_list "$greeting" hostkeys)")
      ciphers=$(names_json "$(ssh_list "$greeting" ciphers)")
      macs=$(names_json "$(ssh_list "$greeting" macs)")
      ssh="$ssh,$(printf '{"port":%s,"observedAt":"%s","banner":%s,"kex":[%s],"hostKeys":[%s],"ciphers":[%s],"macs":[%s]}' "$p" "$(now)" "$(text "$banner")" "$kex" "$hostkeys" "$ciphers" "$macs")"
      sshservers=$((sshservers + 1))
    done
  fi
  [ -n "$fragments" ] || [ -n "$ssh" ] || continue
  source=dns
  if [ -z "$name" ] && [ -n "$certname" ]; then name="$certname"; source=certificate; fi
  [ -n "$name" ] || source=""
  mark=""
  if [ -n "$listed" ]; then source=listed; mark='"public":true,'; fi
  [ "$first_host" = 1 ] || printf ',' >> "$WORK/doc"
  first_host=0
  printf '{%s"address":"%s","hostname":%s,"hostnameSource":%s,"openUnread":[%s],"endpoints":[%s],"ssh":[%s]}' "$mark" "$a" "$(text "$name")" "$(text "$source")" "${silent#,}" "${fragments#,}" "${ssh#,}" >> "$WORK/doc"
  hosts=$((hosts + 1))
done
# What became of each listed name, so COVE can say "did not answer" instead of saying nothing.
states=""
tested_names=0
for file in "$WORK"/state/*; do
  [ -f "$file" ] || continue
  state=$(cat "$file")
  [ "$state" != tested ] || tested_names=$((tested_names + 1))
  states="$states,{\"name\":\"$(basename "$file")\",\"state\":\"$state\"}"
done
printf '],"publicNames":[%s]}' "${states#,}" >> "$WORK/doc"

echo "COVE diver: found $endpoints TLS endpoints and $sshservers SSH servers on $hosts hosts. $unread open ports completed no TLS handshake. Sending to COVE."
[ "$listed_names" = 0 ] || echo "COVE diver: $tested_names of $listed_names listed public names completed a TLS handshake."
curl -fsS --retry 3 --retry-delay 10 --connect-timeout 15 --max-time 180 -X POST "$COVE/divers/deliveries" -H @"$WORK/headers" -H 'Content-Type: application/json' \
  --data-binary "@$WORK/doc" >/dev/null
echo "COVE diver: delivered $(now). Scan again any time with: sh $DIR/scan.sh"
COVE_SCAN
chmod 700 "$DIR/scan.sh"

# The schedule: one line in this user's crontab, replaced if this installer runs again. It is set before the first
# scan, so a first scan that cannot reach COVE is tried again by itself.
every="${COVE_SCAN_EVERY_HOURS:-6}"
case "$every" in ''|*[!0-9]*) every=6 ;; esac
if [ "$every" -ge 1 ] && [ "$every" -le 23 ] && command -v crontab >/dev/null 2>&1; then
  # Each diver starts at its own minute of the hour, so several divers do not all scan at once.
  minute=$(printf '%s' "@CODE@" | cksum | awk '{ print $1 % 60 }')
  { crontab -l 2>/dev/null | grep -vF "# COVE diver @CODE@" || true
    echo "$minute */$every * * * sh $DIR/scan.sh >> $DIR/scan.log 2>&1 # COVE diver @CODE@"; } | crontab -
  echo "COVE diver: this scan now repeats every $every hours. To stop it, remove the line marked 'COVE diver @CODE@' with: crontab -e"
else
  echo "COVE diver: no schedule was set. Scan again any time with: sh $DIR/scan.sh"
fi

if ! sh "$DIR/scan.sh"; then
  echo "COVE diver: the first scan did not finish or could not be delivered. The diver is installed; run 'sh $DIR/scan.sh' to try again." >&2
  exit 1
fi
