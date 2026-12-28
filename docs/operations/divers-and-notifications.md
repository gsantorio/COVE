# Divers and outgoing alerts

For the person who runs COVE. Two things here reach outside the COVE server: divers, which run on other machines and send evidence in, and alerts, which COVE can send out to one address.

## Divers

A diver is a small script that a person runs on a host. COVE never logs in to another machine. A platform administrator asks for a diver in the console (Connections), and COVE shows one command. The request is recorded with that person's name, the diver kind and the stated target.

| Kind | Runs on | Runs as | What it installs | How often it reports |
|---|---|---|---|---|
| Network scan | Linux with `curl`, `openssl` (3.5 or newer to test quantum-safe groups), `awk`, `sed`, `nc`, `timeout`, `od`, `grep`, `sort`, `find`. macOS also needs `timeout` from the coreutils package; the installer stops and says so when a tool is missing. Not tried on macOS. | the user who runs the command; root is not needed | a folder `~/.cove-diver/<code>` with the script and the diver's key (mode 600), and one line in that user's crontab | every 6 hours (`COVE_SCAN_EVERY_HOURS`, 0 for once only) |
| Cipherazzi on Windows | Windows with Cipherazzi's Collector and Publisher (`windows-events`) already installed | SYSTEM, through a scheduled task | a folder `%ProgramData%\CoveDiver\<code>` readable by SYSTEM and Administrators, and one scheduled task | every 15 minutes |
| Zeek log forwarder | the Zeek sensor (Linux) with `curl`, `awk`, `sed`, `find`, `sort`, `grep`, `tail`, `od`, `gzip` | the user who runs the command; it must be able to read Zeek's logs | a folder `~/.cove-diver/<code>` with the script, its settings, a log and the key, and one crontab line | every hour |
| Certificate folder forwarder | the machine that holds the certificate files (Linux) with `curl`, `openssl` and the same shell tools | the user who runs the command; it must be able to read the folder | the same | once a day |
| Stand-ins (Cipherazzi, Nessus) | any POSIX shell with `curl` | the user who runs the command | a folder `~/.cove-diver/<code>` with the key | once; they send a recorded sample that COVE checks and does not publish |

**What the scan does.** On each address of the range written into the script it tries these TCP ports for TLS: 443, 8443, 4443, 10443, 8006, 9443, 6443, 2376, 5001, 636, 3269, 993, 995, 465, 853, 8883, 5671, 9093, 6380, 6514, 2083, 5986 and 10250. On mail, directory and database ports (25, 587, 143, 110, 389, 5432, 3306, 21) it first asks the service to switch to TLS (STARTTLS), as every client of that service does. It then completes TLS handshakes offering one key-exchange group at a time, and reads the public certificates the server sends, including the authorities above the server's own certificate, and the kind of signature the server proves itself with. It sends the name the network gives the address, as a client would, and tries without a name when that fails.

**How a result is decided.**

- A quantum-safe group is offered under TLS 1.3 only, the one version that can carry it. A server that speaks TLS 1.2 or older is recorded as not accepting quantum-safe key exchange, with that reason. Before version 3 of the diver, such a server could be recorded as accepting it, because a TLS 1.2 handshake with RSA key transport completes whatever group is offered. COVE now also drops that claim from any older scan it is sent.
- A classical group counts as accepted when TLS 1.3 was spoken, or when the server answered with an elliptic-curve key of its own.
- A group is refused only when the handshake fails twice while the server still answers a plain one. Anything else is left out, which COVE reads as not tested.
- The scan records which group the server chose when offered the usual list. A server that accepts a quantum-safe group and still prefers a classical one is said to do so.
- The signature comes from the first handshake, so it costs no extra connection. It is a fact of its own beside key exchange: a server can accept quantum-safe key exchange and still prove who it is with an RSA or ECDSA certificate, which is the usual case today. It is what the server chose from what the diver's own OpenSSL offers. OpenSSL offers ML-DSA from version 3.5 on, so an older one cannot find a server that holds a quantum-safe certificate beside a classical one. A handshake with RSA key transport has no signature.
- A Diffie-Hellman group in TLS 1.2 or older is known only by its size, so it is written as `DH-2048`. `ffdhe2048` names one exact group. A group below 2,048 bits is weak today.
- A port that is open and completes no TLS handshake is named on the machine's record. It is not listed as a TLS address, and nothing is claimed about it.

**What it costs the network.** A server with TLS gets up to about 20 short connections per port in one scan; a closed port gets one or two connection attempts. By default 32 addresses are tried at once. Each diver starts at its own minute of the hour, and a scan does not start while an earlier one is still running.

**Settings.** Put them before `sh` in the install command. They are saved in the diver's folder and used by every later scan, including the scheduled ones. A new install command run later keeps them unless it gives new ones.

| Setting | Meaning | Default |
|---|---|---|
| `COVE_SCAN_PORTS` | TLS ports | the list above |
| `COVE_SCAN_STARTTLS` | ports that need a STARTTLS step, as `port:protocol` | the list above |
| `COVE_SCAN_SSH_PORTS` | SSH ports | `22 2222` |
| `COVE_SCAN_EXCLUDE` | addresses the scan must never touch, for example printers or controllers | none |
| `COVE_SCAN_PARALLEL` | addresses tried at once | `32` |
| `COVE_SCAN_EVERY_HOURS` | hours between scans, `0` for no schedule | `6` |

An empty value turns that part off: `COVE_SCAN_SSH_PORTS=""` scans no SSH.

**Public names (scan diver 4).** Your public sites are outside the private range a diver scans. The owner approved testing them by name on 2026-12-24, under these limits:

- A name is tested only while it stands on the diver's list in COVE (Connections, Network scan, the diver, **Public names**). Only a platform administrator adds or removes a name.
- Adding a name needs a reason, "we own this name" or "we have written permission to test it", and a ticked statement. COVE writes the name, the reason, the person and the time to the audit log (`diver.public_name_added`, `diver.public_name_removed`).
- A name is one full host name such as `www.example.com`. COVE refuses an address, a range, a wildcard and a web address. A diver holds 50 names at most.
- The diver asks COVE for its list before every scan (`GET /divers/names`, with its key) and tests each name by TLS on **port 443 only**, sending the name as a browser does. It looks the name up once and makes every handshake of that scan to that one address: up to about 20 short connections. No SSH, no STARTTLS, no other port, no request for a page.
- Removing a name stops it at the next scan. An address in `COVE_SCAN_EXCLUDE` is not touched even when a listed name leads to it.
- COVE checks every delivery before it reads it: each host must be an address inside the diver's range or a name on its list. A delivery that holds anything else is refused whole, kept nowhere, and written to the audit log (`diver.delivery_refused`). So a diver host that was tampered with cannot report on addresses or names nobody approved.
- In COVE a public name is a system known by its name. The address it answered from is stated in its notes and is not used to recognize it, because such addresses change and are often shared with other sites.
- Beside each name the page says what became of it in the last scan: tested, answered on port 443 but not with TLS, did not answer on port 443, or the name has no address.

A diver older than version 4 never asks for the list and tests no name; the page says so and offers the update.

**What it does not see.** IPv6 addresses, public addresses without a listed name and public servers on ports other than 443, names that share one address behind a load balancer (only the name the network gives the address is asked for), RDP and SQL Server's own TLS start, and anything that is not TLS or SSH: VPN tunnels, Wi-Fi sign-in, Kerberos. The Connections page lists what is not covered.

**On the host.** The diver's key is read from its file and passed to `curl` in a header file, so it does not show in the list of running programs. Besides the range and COVE, the script asks the host's DNS resolver and the default gateway for the names of the addresses it found. The log `scan.log` keeps the last scans. If the first scan cannot be delivered the installer says so and exits with an error; the schedule is already set, so the next scan tries again.

**SSH and Linux machines.** On ports 22 and 2222 of each address the scan sends its own identification line and reads two things that an SSH server sends to every caller before any login: the server's identification line (for example `SSH-2.0-OpenSSH_9.6p1 Ubuntu-3ubuntu13`) and its offer, which lists the methods it accepts for key exchange, host keys, ciphers and message authentication codes (MACs). Then it closes the connection. It never starts a key exchange and never offers a user name, so no login attempt is made; the server's log shows a connection that closed before authentication. From this COVE records:

- the machine, also when it answers nothing but SSH, so Linux servers without a web service are found;
- its operating system, only as far as the line states it: Ubuntu, Debian and Raspberry Pi OS name themselves, a plain `OpenSSH` is recorded as "Linux or another Unix-like system", and anything else is left empty. A server can be set to say something else, and the record says so;
- a result for the SSH service: quantum-safe when the list holds a hybrid method (`mlkem768x25519-sha256`, `sntrup761x25519-sha512`), not quantum-safe when it holds none. An offer is not proof that any client used it: client and server use the first method on the client's list that both support;
- how the server proves who it is (its host key methods), its ciphers and its MACs. Those that are weak today whatever quantum computers do are named: `ssh-rsa` (it signs with SHA-1), `ssh-dss`, CBC ciphers, `arcfour`, and MACs that use MD5 or are cut to 96 bits. OpenSSH 10.6 (October 2026) is the first release that has a post-quantum host key method, `ssh-mldsa44-ed25519`, switched on.

A scan diver keeps its old script until it is updated. Before version 5 it reads no handshake signature, no SSH ciphers and no MACs, and before version 2 no SSH at all. What it sends is still read, and the page shows nothing where nothing was read.

### Forwarding files without a person

Two divers send files a machine already has, so nobody has to upload them. Both use the same import as an upload: the same adapter, the same checks and the same limits.

**Zeek log forwarder.** Run the install command on the sensor. It finds Zeek's logs in `/opt/zeek/logs`, `/usr/local/zeek/logs`, `/nsm/zeek/logs` or `/var/log/zeek`; put `COVE_ZEEK_LOGS=/your/folder` before `sh` when they are elsewhere. Every hour it sends the `ssl` and `x509` logs:

- Where Zeek rotates its logs, each finished file is sent once, whole or in pieces of 50,000 entries. The log still being written is not sent, so COVE is up to two hours behind the sensor.
- Where Zeek never rotates, the one log is sent again each time it has grown. COVE recognizes the entries it already has.
- The first run sends the last day. A gzip file that is not finished is skipped until it changes. A last line Zeek has not finished writing is left for the next run.
- It sends whole lines as Zeek wrote them. These hold addresses, names, protocol details and certificate details, and no traffic content. COVE reads only the fields listed in [the Zeek guide](../connectors/zeek.md).

**Certificate folder forwarder.** Put `COVE_CERT_DIR=/your/folder` before `sh` in the install command. Once a day it reads the files in that folder and below that are new or changed, up to 2 MB each and 5,000 files in one run, and sends the certificates in them, 200 at a time. From a file that also holds a private key it takes the certificate blocks and nothing else. A file that is not a certificate is skipped. COVE refuses a private key in any case.

Neither changes or deletes a file, captures traffic or opens a port. A run with nothing new still tells COVE the diver is there, so a quiet folder is not shown as a diver that stopped. `tools/test-forward-diver.sh` runs both installers for real in a container; it runs with `make integration`. Neither has been run on a production sensor or certificate store.

### Updating or moving a diver

A diver that states an older version than this COVE ships is marked **Update available**. Open the diver under Connections and choose **New install command**. A platform administrator can do this for any diver that is not revoked.

- Run the command on the **same computer** to update the diver. The installer finds the key already there, keeps it and the saved settings, and replaces the diver's program with the version this COVE ships. Its connection and history do not change. The diver states its version with every call, so the page shows the new version after its next report. The command is not used up by an update and stays valid until it expires, an hour after it was made.
- Run the command on **another computer** to move the diver. It enrolls there and gets a new key. The key on the old computer stops working at that moment. Remove the old folder (and its crontab line or scheduled task) from the old computer.

The old key keeps working until the new command is used, so nothing is lost if the command expires unused. A revoked diver cannot be installed again; deploy a new one.

Each SSH result carries advice for the machine's owner, judged by the offer first and the OpenSSH version second: nothing to do when ML-KEM is offered; plan OpenSSH 9.9 or later when only sntrup761 is offered (it is not a NIST standard); check `KexAlgorithms` and the system crypto policy when OpenSSH 8.9 or later offers nothing quantum-safe; add sntrup761 to `KexAlgorithms` on 8.5 to 8.8, where it is off by default; upgrade when it is older. For a server that is not quantum-safe, the Systems page shows [what it takes](what-it-takes.md) in place of this advice, so a server never gets two answers. Methods that rest on SHA-1 are named as weak. Tried in the lab on 2026-12-23: 9 SSH servers on 11 hosts, 7 of them machines the TLS scan alone could not see.

**Read before you run.** The install link can be fetched any number of times until the diver enrolls, so save it to a file and read it first:

```
curl -fsSL <link> -o cove-diver.sh        # POSIX
irm <link> -OutFile cove-diver.ps1        # Windows
```

The console shows the same list of what the command does, next to the command.

**Network.** Divers only make outgoing HTTPS calls to COVE, to paths under `/divers/`. They open no port. If COVE is not reachable from the diver's network, publish only `/divers/` through a reverse proxy; `tools/lab.sh door` shows how for a lab.

**Silence.** A working diver contacts COVE on its schedule even when it has nothing new. When one has been quiet for more than two intervals and half an hour, the console shows it as **Silent** on Connections, Home names it as the next step, and it is sent as an alert if an address is set (below). Windows divers installed before 2026-12-23 do not send this sign of life: reinstall them with a new command, or they show as silent whenever the computer has had no new connections.

**Removing one.** Revoke it in the console first, which stops its key. Then on the host: for the scan, remove the crontab line marked `COVE diver <code>` and delete the folder; on Windows, `schtasks /Delete /TN "COVE diver <code>" /F` and delete the folder.

## Connections that stop working

A source is shown as **Nothing accepted** when its last delivery arrived and every record in it was rejected, **Failing** when its last run failed, and **Out of date** when it has a freshness limit and nothing was delivered within it. Home names any of these as the next step. Before, the first case read "OK".

## Sending alerts out of COVE

Off by default. To turn it on, set these for the **worker** (and the API, so the console can say that alerts are sent):

| Setting | Meaning |
|---|---|
| `Cove__Notifications__WebhookUrl` | An `https` address that accepts a JSON POST: a chat or paging tool's incoming webhook, or your own receiver. Plain `http` is accepted only when `Cove__Environment` is `Demo` or `Development`. |
| `Cove__Notifications__WebhookTokenFile` | Optional. A file whose content is sent as `Authorization: Bearer <content>`. |
| `Cove__Notifications__PollMinutes` | How often COVE looks for something new to send. Default 15. |

What is sent, per site, as one message of at most 50 items:

- each certificate that matches a certificate alert, once per alert and certificate. A certificate that expired more than 30 days ago counts only if it was seen in use, or if a certificate authority's export declares a place for it. The message then says "Declared at" and not "Seen at". One that [stops being trusted](p256-authorities.md) before it ends is said once more, counted to that day. One that was [replaced](#when-a-certificate-counts-as-replaced) is not said;
- each source that is failing, accepted nothing, was stopped or is out of date, once a day while it stays that way;
- each diver that has gone silent, once a day while it stays silent.

The body is `{ "source": "COVE", "site", "siteName", "sentAt", "text", "items": [{ "kind", "title", "text" }] }`. `text` is a plain summary that chat tools display. The message names servers, certificates, sources and divers of that site, so send it only to a place that may know them.

The address comes from the deployment's settings. Nobody using the console or sending an import can set or change it, and the API never returns it. COVE does not follow redirects from it. A send that fails is tried again on the next pass. Each item sent is written to the audit trail as "Sent an alert to the operator's address".

COVE does not send email and does not create tickets. A receiver of your own can do either.

## When a certificate counts as replaced

A certificate stays in use at an address until a scan or traffic shows another one there more than **eight days** after this one was seen there last. Then its alert stops, and the counts on Certificates and Home and in the reports leave it out. It must be replaced at every address where it was seen. When it is seen again, it is in use again.

- **Why not at once.** One address can present two certificates in turn: RSA and ECDSA side by side, or several machines behind one name during a rollout. Traffic shows both within minutes, and a scan every few hours shows both within a few runs. A file that a person uploads every week can show one this week and the other the next. Eight days cover that, with one day for a late upload.
- **What it costs.** After a renewal, the old certificate still counts, and its alert can still fire, until the first sighting after those eight days.
- **What counts as a sighting.** Scans and traffic. An authority's export states a place and saw nothing, so it replaces nothing. The time runs between sightings: where nobody looked since, nothing is replaced.
- **A look counts only for what it could have shown.** A server's own certificate is replaced by another server certificate. The certificate of an authority is replaced only by another authority in the same position of the chain. A source that reports no chain, or only a part of it, replaces no authority it did not report.
- **What the message says.** It names the last day the certificate was seen. An old day means that nobody has looked at that address since.
- **What it does not cover.** Uploads more than eight days apart can still call one of two certificates replaced, until it is seen again.
