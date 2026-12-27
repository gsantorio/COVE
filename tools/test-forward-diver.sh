#!/usr/bin/env bash
# Runs the forwarding diver's installer for real, once for Zeek logs and once for a folder of certificates, and checks
# what it would send to COVE. curl is replaced so nothing leaves the container.
set -euo pipefail
cd "$(dirname "$0")/.."
work="$(mktemp -d)"; trap 'rm -rf "$work"' EXIT
for kind in zeek-forward certificate-forward; do
  sed "s#@CODE@#diver-$kind#g; s#@TOKEN@#east.test-token#g; s#@KIND@#$kind#g; s#@NAME@#test#g" src/Cove.Api/Divers/Scripts/file-forward.sh > "$work/$kind.sh"
done
cp fixtures/zeek/ssl.tsv "$work/ssl.log"
cat > "$work/run.sh" <<'RUN'
set -eu
apk add --no-cache openssl >/dev/null
mkdir -p /fake /work/out
# Stands in for curl: answers the enrollment, keeps each delivery and its headers, and counts the "still here" calls.
cat > /fake/curl <<'CURL'
#!/bin/sh
prev=""
for a in "$@"; do
  case "$a" in
    */divers/enrol) cat >/dev/null; printf '{"key":"east.0.test-key"}'; exit 0 ;;
    */divers/hello) echo hello >> /work/hello ;;
  esac
  case "$prev $a" in
    "--data-binary @"*) n=$(ls /work/out | wc -l); cp "${a#@}" "/work/out/${RUN:-first}.$n" ;;
    "-H @"*) cp "${a#@}" /work/headers ;;
  esac
  prev="$a"
done
CURL
chmod +x /fake/curl
export PATH="/fake:$PATH" COVE_URL=http://cove.invalid

# A sensor that does not rotate: one log, whose last line Zeek has not finished writing.
mkdir -p /zeek/current
cp /work/ssl.log /zeek/current/ssl.log
printf '1764558000.000000\tCUNFINISHED' >> /zeek/current/ssl.log
cp /work/ssl.log /zeek/current/conn.log
RUN=zeek1 COVE_ZEEK_LOGS=/zeek sh /work/zeek-forward.sh
crontab -l > /work/crontab
# Nothing changed: nothing is sent, and the diver says it is still there.
RUN=zeek2 sh /root/.cove-diver/diver-zeek-forward/send.sh
# The sensor starts rotating: finished files are sent, the live log no longer is. A file cut off in transit is left.
sleep 1
mkdir -p /zeek/2026-12-01
gzip -c /work/ssl.log > /zeek/2026-12-01/ssl.10:00:00-11:00:00.log.gz
gzip -c /work/ssl.log | head -c 60 > /zeek/2026-12-01/ssl.11:00:00-12:00:00.log.gz
echo more >> /zeek/current/ssl.log
RUN=zeek3 sh /root/.cove-diver/diver-zeek-forward/send.sh

# A folder of certificates, with things in it that must never leave.
mkdir -p /certs/sub
openssl req -x509 -newkey rsa:2048 -nodes -days 30 -subj '/CN=one.example' -keyout /certs/one.key -out /certs/one.pem 2>/dev/null
openssl req -x509 -newkey rsa:2048 -nodes -days 30 -subj '/CN=two.example' -keyout /tmp/two.key -out /tmp/two.pem 2>/dev/null
cat /tmp/two.key /tmp/two.pem > /certs/sub/combined.pem
openssl req -x509 -newkey rsa:2048 -nodes -days 30 -subj '/CN=three.example' -keyout /tmp/three.key -outform DER -out /certs/three.der 2>/dev/null
echo "not a certificate" > /certs/notes.txt
RUN=cert1 COVE_CERT_DIR=/certs sh /work/certificate-forward.sh
RUN=cert2 sh /root/.cove-diver/diver-certificate-forward/send.sh
crontab -l > /work/crontab2
# Without a folder the installer refuses, with the reason.
sed 's#diver-certificate-forward#diver-none#g' /work/certificate-forward.sh > /tmp/none.sh
if sh /tmp/none.sh 2> /work/refused; then echo "installed without a folder" > /work/failed; fi
for f in /work/out/cert1.*; do openssl crl2pkcs7 -nocrl -certfile "$f" | openssl pkcs7 -print_certs -noout | grep subject >> /work/subjects; done
chmod -R a+r /work
RUN
docker run --rm -v "$work:/work" alpine:3.22 sh /work/run.sh
fail() { echo "forward diver test: $1" >&2; exit 1; }
[ ! -f "$work/failed" ] || fail "$(cat "$work/failed")"
count() { find "$work/out" -name "$1.*" | wc -l; }
[ "$(count zeek1)" = 1 ] || fail "expected one delivery of the live log, got $(count zeek1)"
first="$(find "$work/out" -name 'zeek1.*')"
grep -q '^#fields' "$first" || fail "the log's header lines were not sent"
if grep -q CUNFINISHED "$first"; then fail "an unfinished line was sent"; fi
[ "$(grep -vc '^#' "$first")" = "$(grep -vc '^#' fixtures/zeek/ssl.tsv)" ] || fail "the log's entries were not all sent"
[ "$(count zeek2)" = 0 ] || fail "an unchanged log was sent again"
[ "$(wc -l < "$work/hello")" -ge 1 ] || fail "a run with nothing new did not say it is still there"
[ "$(count zeek3)" = 1 ] || fail "expected the one finished rotated file, got $(count zeek3)"
grep -qF "X-Cove-Diver-Version: certificate-forward 1" "$work/headers" || fail "no version header"
grep -qF "Authorization: Diver east.0.test-key" "$work/headers" || fail "no key header"
grep -qF "# COVE diver diver-zeek-forward" "$work/crontab" || fail "no hourly schedule"
grep -E '^[0-9]+ \* \* \* \* sh ' "$work/crontab" >/dev/null || fail "the Zeek schedule is not hourly: $(cat "$work/crontab")"
grep -E '^[0-9]+ [0-9]+ \* \* \* sh .*diver-certificate-forward' "$work/crontab2" >/dev/null || fail "the certificate schedule is not daily"
[ "$(count cert1)" = 1 ] || fail "expected one certificate delivery, got $(count cert1)"
if grep -rq "PRIVATE KEY" "$work/out"; then fail "a private key left the host"; fi
for name in one.example two.example three.example; do grep -q "$name" "$work/subjects" || fail "certificate $name was not sent"; done
[ "$(grep -c subject "$work/subjects")" = 3 ] || fail "expected three certificates: $(cat "$work/subjects")"
[ "$(count cert2)" = 0 ] || fail "unchanged certificates were sent again"
grep -q "COVE_CERT_DIR" "$work/refused" || fail "no reason given without a folder"
echo "forward diver test: ok"
