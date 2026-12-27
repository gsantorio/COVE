#!/usr/bin/env bash
# Runs the scan diver's installer for real against TLS and SSH servers it starts itself, and checks what it would send
# to COVE. The script reads OpenSSL's text output, so this is what fails when a new OpenSSL words that output differently.
# Runs in the image the diver is documented for (OpenSSL 3.5); curl is replaced so nothing leaves the container.
set -euo pipefail
cd "$(dirname "$0")/.."
work="$(mktemp -d)"; trap 'rm -rf "$work"' EXIT
sed 's#@RANGE@#127.0.0.1/32#g; s#@CODE@#diver-test#g; s#@TOKEN@#east.test-token#g' src/Cove.Api/Divers/Scripts/tls-scan.sh > "$work/install.sh"
cat > "$work/run.sh" <<'RUN'
set -eu
apk add --no-cache openssl iproute2 openssh-server >/dev/null
mkdir -p /fake
# Stands in for curl: answers the enrollment, keeps the document and the headers a delivery would send, and fails the
# delivery when told to.
cat > /fake/curl <<'CURL'
#!/bin/sh
prev=""
for a in "$@"; do
  case "$a" in */divers/enrol) cat >/dev/null; printf '{"key":"east.0.test-key"}'; exit 0 ;; esac
  # The list of public names COVE would give: three real entries and lines the diver must never act on.
  case "$a" in */divers/names) [ -z "${NO_NAMES:-}" ] || exit 22; printf 'listed.example\nclosed.example\nunresolved.example\n1.2.3.4\nBAD NAME; touch /work/injected\nUPPER.example\n*.example\n'; exit 0 ;; esac
  case "$prev $a" in "--data-binary @"*) cp "${a#@}" "/work/${DOC:-doc}" ;; "-H @"*) cp "${a#@}" /work/headers ;; esac
  prev="$a"
done
[ -z "${FAIL_DELIVERY:-}" ] || exit 22
CURL
chmod +x /fake/curl
# Stands in for DNS for the test's own names, so no question about them leaves the container. Anything else goes to
# the real nslookup, as before.
cat > /fake/nslookup <<'NS'
#!/bin/sh
case "$1" in
  listed.example) printf 'Server:\t\t127.0.0.11\nAddress:\t127.0.0.11:53\n\nName:\tlisted.example\nAddress: 127.0.0.2\n'; exit 0 ;;
  closed.example) printf 'Server:\t\t127.0.0.11\nAddress:\t127.0.0.11:53\n\nName:\tclosed.example\nAddress: 127.0.0.3\n'; exit 0 ;;
  *.example) echo "asked $1" >> /work/dns-asked; printf 'Server:\t\t127.0.0.11\nAddress:\t127.0.0.11:53\n\n** server can'"'"'t find %s: NXDOMAIN\n' "$1"; exit 1 ;;
esac
exec /usr/bin/nslookup "$@"
NS
chmod +x /fake/nslookup
openssl req -x509 -newkey rsa:2048 -nodes -days 30 -subj '/CN=scan-test.example' -addext 'subjectAltName=DNS:scan-test.example' \
  -keyout /tmp/key.pem -out /tmp/cert.pem 2>/dev/null
# A certificate whose name imitates a line of OpenSSL's own output. The key size must still be read from the real line.
openssl req -x509 -newkey rsa:2048 -nodes -days 30 -subj '/O=Public-Key: (0123 bit)/CN=tricky.example' -keyout /tmp/key2.pem -out /tmp/cert2.pem 2>/dev/null
# 8443: TLS 1.3, accepts one hybrid group and X25519, and refuses the rest.
openssl s_server -accept 8443 -cert /tmp/cert.pem -key /tmp/key.pem -groups X25519MLKEM768:X25519 -www >/dev/null 2>&1 &
# 8445: TLS 1.2 only, RSA key transport only. It completes a handshake whatever group is offered, because it uses none.
openssl s_server -accept 8445 -cert /tmp/cert.pem -key /tmp/key.pem -tls1_2 -cipher AES256-GCM-SHA384 -www >/dev/null 2>&1 &
# 8446: TLS 1.2 only with an elliptic-curve exchange and an old cipher.
openssl s_server -accept 8446 -cert /tmp/cert2.pem -key /tmp/key2.pem -tls1_2 -cipher ECDHE-RSA-AES256-SHA -www >/dev/null 2>&1 &
# Port 443 of 127.0.0.2 only: what the public name listed.example leads to. The range scan never tries port 443 in this
# test, so this server is reached through the name or not at all.
openssl req -x509 -newkey rsa:2048 -nodes -days 30 -subj '/CN=listed.example' -addext 'subjectAltName=DNS:listed.example' -keyout /tmp/key3.pem -out /tmp/cert3.pem 2>/dev/null
openssl s_server -accept 127.0.0.2:443 -cert /tmp/cert3.pem -key /tmp/key3.pem -groups X25519MLKEM768:X25519 -www >/dev/null 2>&1 &
# 8448: TLS 1.2 with a Diffie-Hellman group of 1024 bits, which today's TLS libraries refuse by default.
openssl dhparam -out /tmp/dh1024.pem 1024 2>/dev/null
openssl s_server -accept 8448 -cert /tmp/cert.pem -key /tmp/key.pem -tls1_2 -cipher 'DHE-RSA-AES128-SHA:@SECLEVEL=0' -dhparam /tmp/dh1024.pem -www >/dev/null 2>&1 &
# 8449: a post-quantum certificate.
openssl req -x509 -newkey ML-DSA-65 -nodes -days 30 -subj '/CN=pq.example' -keyout /tmp/key4.pem -out /tmp/cert4.pem 2>/dev/null
openssl s_server -accept 8449 -cert /tmp/cert4.pem -key /tmp/key4.pem -groups X25519MLKEM768:X25519 -www >/dev/null 2>&1 &
# 8447: open, and not TLS.
nc -lk -p 8447 -e cat >/dev/null 2>&1 &
sleep 1
# A real SSH server on another port: the scan reads its greeting and its key exchange offer, and never logs in.
ssh-keygen -A >/dev/null && /usr/sbin/sshd -p 2222 -o PasswordAuthentication=no -o Ciphers=aes256-ctr,aes128-cbc -o MACs=hmac-sha2-256,hmac-md5 -o HostKeyAlgorithms=ssh-ed25519,ssh-rsa
sleep 1
export PATH="/fake:$PATH" COVE_URL=http://cove.invalid
# The installer, with settings. It enrolls, saves the settings, sets the schedule and scans.
COVE_SCAN_PORTS="8443 8444 8445 8446 8447 8448 8449" COVE_SCAN_SSH_PORTS="2222 2223" sh /work/install.sh
cp /root/.cove-diver/diver-test/settings /work/settings
crontab -l > /work/crontab
# A later scan, started the way cron starts it, with none of those settings in its environment.
DOC=doc2 sh /root/.cove-diver/diver-test/scan.sh
# Another diver whose first delivery fails: the schedule must already be there. An empty SSH setting means no SSH.
sed 's#diver-test#diver-fail#g' /work/install.sh > /tmp/fail.sh
if FAIL_DELIVERY=1 NO_NAMES=1 DOC=doc3 COVE_SCAN_PORTS="8444" COVE_SCAN_SSH_PORTS="" sh /tmp/fail.sh; then echo "installer reported success after a failed delivery" > /work/failed; fi
crontab -l > /work/crontab2
RUN
docker run --rm -v "$work:/work" alpine:3.22 sh /work/run.sh
[ ! -f "$work/failed" ] || { echo "scan diver test: $(cat "$work/failed")" >&2; exit 1; }
check() { # check <file> <text that must be there>
  grep -qF -- "$2" "$work/$1" || { echo "scan diver test: expected $2 in $1: $(cat "$work/$1")" >&2; exit 1; }
}
absent() { if grep -qF -- "$2" "$work/$1"; then echo "scan diver test: did not expect $2 in $1" >&2; exit 1; fi; }
for doc in doc doc2; do
  check $doc '"schema":"cove.tls-scan/1"'
  check $doc '"scanner":"COVE scan diver 5"'
  check $doc '"addressesTried":1'
  check $doc '"address":"127.0.0.1"'
  # The TLS 1.3 server: what it accepts and what it refuses, including the pure ML-KEM groups.
  check $doc '{"port":8443,'
  check $doc '"protocol":"TLSv1.3","cipher":"TLS_AES_256_GCM_SHA384","group":"X25519MLKEM768","signature":"rsa_pss_rsae_sha256"'
  check $doc '"groupsAccepted":["X25519MLKEM768","X25519"],"groupsRefused":["SecP256r1MLKEM768","SecP384r1MLKEM1024","MLKEM768","MLKEM1024","secp256r1","secp384r1"]'
  check $doc '"subject":"scan-test.example"'
  check $doc '"names":["scan-test.example"]'
  # The RSA-only TLS 1.2 server accepted nothing: no group was used, and no quantum-safe group can be.
  check $doc '"protocol":"TLSv1.2","cipher":"AES256-GCM-SHA384","group":null,"signature":null,"starttls":null,"sni":"localhost'
  check $doc '"groupsAccepted":[],"groupsRefused":["X25519","secp256r1","secp384r1","X25519MLKEM768","SecP256r1MLKEM768","SecP384r1MLKEM1024","MLKEM768","MLKEM1024"]'
  # The elliptic-curve TLS 1.2 server: its version is the one spoken, not the one its old cipher dates from.
  check $doc '"protocol":"TLSv1.2","cipher":"ECDHE-RSA-AES256-SHA","group":"X25519","signature":"rsa_p'
  check $doc '"groupsAccepted":["X25519","secp256r1","secp384r1"],"groupsRefused":["X25519MLKEM768","SecP256r1MLKEM768","SecP384r1MLKEM1024","MLKEM768","MLKEM1024"]'
  check $doc '"subject":"tricky.example"'
  # A group known by its size alone, and a server that proves itself with a post-quantum signature.
  check $doc '"cipher":"DHE-RSA-AES128-SHA","group":"DH-1024"'
  check $doc '"signature":"mldsa65"'
  absent $doc '"keyBits":0123'
  absent $doc '"keyAlgorithm":"rsaEncryption","keyBits":null'
  # The open port that is not TLS is named; the closed ones are not.
  check $doc '"openUnread":["8447"]'
  # As a port, not as four digits: a fingerprint can hold those by chance.
  absent $doc '"port":8444'
  absent $doc '"8444"'
  check $doc '"ssh":[{"port":2222,'
  check $doc '"banner":"SSH-2.0-OpenSSH_'
  check $doc 'curve25519-sha256'
  check $doc '"hostKeys":["ssh-rsa","ssh-ed25519"],"ciphers":["aes256-ctr","aes128-cbc"],"macs":["hmac-sha2-256","hmac-md5"]'
  absent $doc '"port":2223'
  # The listed public name: tested by name on port 443, at the address the name has, and marked as a public name.
  check $doc '{"public":true,"address":"127.0.0.2","hostname":"listed.example","hostnameSource":"listed","openUnread":[],"endpoints":[{"port":443,'
  check $doc '"sni":"listed.example","groupsAccepted":["X25519MLKEM768","X25519"]'
  check $doc '"subject":"listed.example"'
  check $doc '"endpoints":[{"port":443,'
  # A public name gets no SSH and no other port, whatever the address it leads to runs.
  check $doc '"names":["listed.example"]},"chain":[]}],"ssh":[]}'
  # What became of every listed name is said. Lines that are not plain lower-case host names were never acted on.
  check $doc '"publicNames":[{"name":"closed.example","state":"noAnswer"},{"name":"listed.example","state":"tested"},{"name":"unresolved.example","state":"notResolved"}]'
  absent $doc '1.2.3.4'
  # The whole bad line, not three letters: the document holds certificates, where any three letters can stand by chance.
  absent $doc 'BAD NAME'
  absent $doc 'UPPER'
done
[ ! -f "$work/injected" ] || { echo "scan diver test: a line of the names list was run as a command" >&2; exit 1; }
# Only the listed names that passed the check were looked up.
absent dns-asked 'UPPER'
check dns-asked 'asked unresolved.example'
check headers 'Authorization: Diver east.0.test-key'
check headers 'X-Cove-Diver-Version: tls-scan 5 (OpenSSL 3.'
check settings 'ports=8443 8444 8445 8446 8447 8448 8449'
check settings 'sshports=2222 2223'
check settings 'openssl=/usr/bin/openssl'
# The schedule: one crontab line per diver at the diver's own minute, appended to a log, and present even though the
# second diver's first delivery failed.
minute=$(( $(printf '%s' diver-test | cksum | cut -d' ' -f1) % 60 ))
check crontab "$minute */6 * * * sh /root/.cove-diver/diver-test/scan.sh >> /root/.cove-diver/diver-test/scan.log 2>&1 # COVE diver diver-test"
check crontab2 '# COVE diver diver-fail'
# COVE gave that diver no list of names, so it tested none.
check doc3 '"hosts":[],"publicNames":[]}'
echo "scan diver test: ok"
