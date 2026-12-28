# OpenSSH server log (`openssh.sshd-journal`)

Reads one warning of the OpenSSH server: a client connected with a key exchange that is not quantum-safe. A person exports the lines from the systemd journal and uploads them. Nothing connects to the server.

**Verification: sample files only.** The fixtures were written from OpenSSH's source. No log of a real server has been read.

## What OpenSSH documents

| Fact | Source, read 2026-12-27 |
|---|---|
| The server logs such clients from release 10.6 on, controlled by `WarnWeakCrypto`, which is on by default | [Release notes](https://www.openssh.org/releasenotes.html), [sshd_config](https://man.openbsd.org/sshd_config) |
| OpenSSH uses a quantum-safe key exchange by default since 9.0 | [Release notes](https://www.openssh.org/releasenotes.html) |
| The text of the line | `kex.c` in the source of [10.6p1](https://raw.githubusercontent.com/openssh/openssh-portable/V_10_6_P1/kex.c) and [10.6p2](https://raw.githubusercontent.com/openssh/openssh-portable/V_10_6_P2/kex.c). The release notes and the manual do not quote it. 10.5p1 does not have it |
| The journal's JSON fields | [systemd.journal-fields](https://www.freedesktop.org/software/systemd/man/latest/systemd.journal-fields.html), [export formats](https://systemd.io/JOURNAL_EXPORT_FORMATS/) |

The line:

    WARNING: connection from 198.51.100.50 port 50001 is not using a post-quantum key exchange algorithm: "curve25519-sha256"

It can start with `rekeyed connection`, name a user before the address, and end with `[preauth]` or `[postauth]`. If a later release changes the text, its lines are refused, not guessed at.

## What is read

| Field | Goes to |
|---|---|
| `__REALTIME_TIMESTAMP` (required) | Observation time |
| `_HOSTNAME` (required) | Server name |
| `SYSLOG_IDENTIFIER` | Must be `sshd`, `sshd-session` or `sshd-auth` |
| `MESSAGE` | Client address and port, and the algorithm |

**Never kept:** the user name in the message, and every other field. The client chooses that name, so only the last address in the line counts.

## What the evidence means

- **State: observed.** The server is one end of the connection and says what was agreed. The method is `endpointReport` and `observedRole` is `server`. Whether the login then succeeded is not known.
- **One side only.** The log names no client that did use quantum-safe key exchange. These connections therefore count toward no share, neither on Systems nor on the service's page. An empty log proves nothing.
- **The clients show on the service's page** when a network scan or other traffic shows that the server accepts quantum-safe key exchange. Otherwise the work is on the server.
- **Which address it was.** The line does not say which port the server listens on. The connection is linked to the machine's SSH address when inventory holds exactly one.
- **Program and version of the client** are not in the line. The next step names OpenSSH 9.0 as the first release that does it by default.

## Limits

The upload limit (64 MiB by default), 100,000 lines a file and 64 KiB a line. Plain syslog text is refused, because it states neither the year nor the time zone. A file without a single such warning is refused.

## How to get this file

    sudo journalctl -t sshd -t sshd-session -t sshd-auth -g 'not using a post-quantum' \
      --since 2026-12-01 --until 2026-12-08 -o json \
      --output-fields=MESSAGE,_HOSTNAME,SYSLOG_IDENTIFIER > sshd.jsonl

Upload `sshd.jsonl` on the connection's panel, or send it [by script](sending-files-by-script.md).
