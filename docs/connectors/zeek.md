# Zeek TLS logs (`zeek.ssl-log`)

Reads `ssl.log` and `x509.log` as Zeek writes them, and as Corelight and Security Onion write them in Zeek's own layout. Both forms are accepted: tab-separated text with its header lines, and JSON with one object per line. COVE reads the file and never connects to the sensor.

**Verification: a real sensor in a test, not a production one.** `fixtures/zeek/real/` holds the `ssl.log` and `x509.log` that Zeek 9.0.2 wrote (kept as `ssl.tsv` and `x509.tsv`) while watching five test handshakes on a private container network, one of them with X25519MLKEM768, which that release logs by name. COVE reads them as written, and a test keeps it so. The other fixtures were written by hand from the documented layout. No log of a production sensor, of Corelight or of Security Onion has been read, and no older Zeek release has been tried.

## What the evidence means

A passive sensor watches the network between two computers. From one handshake it knows both addresses, the port, the server name the client asked for, the protocol version, the cipher suite and usually the key-exchange group. It does not know:

- **Which computer the client is.** COVE has the client's address only. The record's `Computer` is the sensor, written as `zeek:{source code}` so that it can never match a computer in inventory, and `ObservedRole` is `unknown`. The matcher looks the client's address up in inventory: one asset with that address is the client. With none or several the client stays unknown, and no review question is raised. A connection to an endpoint that inventory describes is still credited to the service that owns the endpoint, when only one does. Destinations a sensor saw are not added to inventory by themselves; only a computer's own report does that.
- **Which program made the connection.** There is no process name.
- **Whether either side accepted the handshake.** `established` is Zeek's own reading. It becomes `unconfirmed`, never `endpointConfirmed`.
- **Whether the client verified the certificate**, or, in TLS 1.3, which certificate and signature were used. Those are encrypted.
- **What it missed.** Neither log says whether the sensor lost packets.
- **The real server name, when the client hides it.** With Encrypted Client Hello the sensor sees only the public name of the provider in front of the server. COVE records that name as it was seen. The key-exchange group is still visible.
- **Anything inside a tunnel.** Connections inside a VPN, or decrypted and re-encrypted by a proxy, are seen as the tunnel or the proxy, not as the two ends.

A connection from a machine that is not on a path step still belongs to the service that owns the server address, when only one does.

**Which clients are behind.** Where a server accepts quantum-safe key exchange, the service's page lists the clients that connected without it: by machine name where inventory holds the address for exactly one machine, otherwise by address. Zeek does not name the client's program, so the page says to find out which one it is.

## File

The first line must be a `#` header line or a JSON object. In the tab-separated form, columns are found by the names in `#fields`, in any order. `#separator`, `#set_separator`, `#empty_field` and `#unset_field` are honored, and a joined file may repeat its header. `ssl.log` is recognized by `id.resp_h` with `established` or `resumed`, and `x509.log` by `certificate.serial`. A file may hold either, and JSON lines may mix them.

| `ssl.log` field | Goes to |
|---|---|
| `ts` (required) | Observation time. Seconds with a fraction, milliseconds or ISO 8601, whichever the JSON writer was set to |
| `uid` | Native key `zeek:{source code}/{uid}`. Without it the key is a digest of time, addresses and ports |
| `id.resp_h`, `id.resp_p` (both required) | Server address and port |
| `id.orig_h`, `id.orig_p` | Client address and port |
| `server_name`, `next_protocol` | Server name (SNI) and ALPN |
| `version` | `TLSv13` becomes `TLS 1.3`. A name COVE does not know is kept as text and the version stays unknown |
| `cipher` | Cipher suite. Up to TLS 1.2 it also proves the key exchange, see below |
| `curve` | Selected group, in the spelling the registry uses. `unknown-4588` becomes group `0x11EC`, X25519MLKEM768 |
| `established` | `T` is `unconfirmed`, `F` is `failed`, absent is `unknown` |
| `resumed` | Capture quality flag `resumedSession` |
| `cert_chain_fps` | The first entry, when it is a SHA-256 fingerprint, is the certificate the server presented |

When there is no `curve`, the group is unknown and the record says why: the session was resumed, the cipher suite uses no elliptic curve, or the sensor did not see one.

Up to TLS 1.2 the cipher suite itself names the key exchange, and all of those are classical. So a connection with `TLS_RSA_...`, `TLS_DHE_...` or `TLS_ECDHE_...` and no `curve` counts as not quantum-safe. `TLS_RSA_...` is shown as "RSA key transport" because it is the worst case for recorded traffic: whoever gets the server's key later can read every recording. A resumed TLS 1.2 session is judged the same way, because it reuses the key of a connection made with that suite. A resumed TLS 1.3 session with no `curve` proves nothing; its key exchange is unknown and the evidence panel says it was resumed.

The transport is `UDP` for DTLS and otherwise unknown, because Zeek logs QUIC handshakes in the same file as those over TCP.

| `x509.log` field | Goes to |
|---|---|
| `ts` (required), `fingerprint` (required, SHA-256) | Observation time and fingerprint |
| `certificate.subject`, `certificate.issuer` | Common names. The full names are kept as `Uncertainty` text |
| `certificate.serial`, `certificate.not_valid_before`, `certificate.not_valid_after`, `certificate.key_type` or `certificate.key_alg`, `certificate.key_length`, `certificate.curve`, `certificate.sig_alg` | Certificate fields |
| `san.dns`, `san.ip` | Alternative names |

Certificates are `observed`. Older Zeek releases log no `fingerprint`; those rows are rejected.

## Never read

Any other field, including mail and URI alternative names, client certificates and validation results. Other Zeek logs, packet captures, `http.log` and extracted files are refused. The logs themselves hold no traffic content and no keys.

## Limits

| Limit | Value |
|---|---|
| File | The upload limit, 64 MiB by default |
| Entries | The batch limit, 100,000 by default. Split a busier log by time |
| Line | 64 KiB |
| Server name, cipher suite, group | 253, 200 and 64 characters |
| Alternative names | 200 DNS names and 200 addresses |

| Content | Result |
|---|---|
| Not a Zeek log, another Zeek log, or entries without a `#fields` header | File refused |
| Compressed or other binary content | File refused, `malformed_document` |
| A last line that is cut off | File refused, `interrupted_transfer` |
| Wrong number of columns, bad JSON, or a missing or unusable required field | Row rejected, with the field's name |
| A value over its limit | Row rejected, `limit_exceeded` |
| Control characters in optional text, such as a forged server name | Value withheld with a reason |

The revision is a digest of the mapped fields, so the same entry in a later file is a duplicate. Leaving an entry out never deletes it.

## How to get this file

**Without a person:** deploy the Zeek log forwarder from Connections on the sensor. It sends the `ssl` and `x509` logs every hour. See [Divers](../operations/divers-and-notifications.md#forwarding-files-without-a-person). To send a file by hand:

Zeek writes the current logs to `logs/current/` under its installation directory, commonly `/opt/zeek/logs/current/ssl.log`, and moves them to a directory per day, compressed. Security Onion keeps them under `/nsm/zeek/logs/`.

    # One finished hour or day, uncompressed
    zcat /opt/zeek/logs/2026-12-01/ssl.*.log.gz > ssl.log

    # Only the columns COVE reads. -C keeps the header lines, which COVE needs
    zcat /opt/zeek/logs/2026-12-01/ssl.*.log.gz | zeek-cut -C ts uid id.orig_h id.orig_p id.resp_h id.resp_p version cipher curve server_name resumed next_protocol established > ssl.log

To write JSON instead, add this line to `local.zeek` and deploy the configuration:

    @load policy/tuning/json-logs.zeek

Zeek releases that do not know the post-quantum groups by name log them as a number, which COVE reads.
