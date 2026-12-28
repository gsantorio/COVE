# Installing COVE without internet

One command installs COVE on a Linux machine from a package that carries everything it needs. More machines can join later: see [COVE on several machines](several-machines.md). Nothing is downloaded.

An installed COVE calls nothing on the internet by itself. It calls only what someone sets up in it: sign-in providers, sources, an address for alerts, [COVE AI](cove-ai.md) and [code hosts](code-hosts-and-pipelines.md). In a closed network, leave out what is outside it. A GitLab or GitHub Enterprise Server inside the network works.

**What was tested**, with a package of this version and the scripts in `tests/install/`:

- **On a machine with no network at all**, with `install` on Docker 25 and Docker 29, and `sample` on Docker 29: install, first launch with the setup code, sign out and in with the password, run the installer again, back up, remove everything, install again, and restore the backup. Accounts, passwords and even an open session came back with it. `install` was tested on the machine alone and, over HTTPS with the certificate COVE makes, for other computers.
- **Updating 0.2.0 in place**, for `sample`, for `empty` (on its own machine only, and open to others) and for `production`. Every table kept its rows, and passwords and settings stayed. A backup of 0.2.0 was restored into the updated installation (`sample` and `empty`).
- **Updating 0.8.0 in place**, and making it the first of several machines in the same run. The import, a report, the administrator's password and an open session were there afterwards, and a backup of 0.8.0 was restored into it.
- **Several machines**, simulated on one host with Docker 25 and Docker 29: see [COVE on several machines](several-machines.md).
- **In a browser, with a test identity provider** (Keycloak): the Setup page, sign out and in, adding the provider in the console, giving a group a role, and signing in through it. Also a provider from the answers file: in a fresh installation, added later with `--reconfigure`, with a PostgreSQL of the site's own over an encrypted connection, and after the update of a 0.2.0 `production`.
- **The server certificate:** one from a test authority, chosen in the console, came back after a backup and a restore into a fresh installation. `./cove tls-reset` went back to the installer's.
- The installer stops at a folder of COVE 0.1.0 and changes nothing in it. The check of the package accepts the right public key, and refuses another key and a changed file.
- **Not tested:** a physical offline site, Podman, SELinux switched on, Docker older than 25, Microsoft Entra ID or AD FS, an identity provider on another machine. The Kubernetes route is described in [Kubernetes and OpenShift](kubernetes.md) and was not installed on a cluster without internet.

## The package

There is one file for each release: `cove-<version>-offline.tar`. It holds COVE, the PostgreSQL database it uses, the installer, this guide as `INSTALL.md`, the Helm chart for Kubernetes and every operations guide. PostgreSQL is free software; its license text is in `licenses/postgresql/`. The license of the list of public certificate authorities is in `licenses/ccadb/`. There is nothing to buy and no license question.

If you have COVE already, read [Coming from 0.2.0](#coming-from-020) or [Coming from 0.1.0](#coming-from-010) first.

## Before you start

**The machine**

- Linux on a 64-bit Intel or AMD processor.
- 2 GB of memory and 2 processor cores to look around, 4 GB for more than that. In the tests COVE with the sample data used about 700 MB. How much a large site needs was not measured.
- 10 GB of free disk space where Docker keeps its data. A new installation takes about 2.6 GB of it, and the installer stops below 3 GB. The package itself needs 700 MB while you unpack it.
- Docker Engine 25 or later with the Compose plugin (`docker compose version` must answer). Docker is not in the package: install it from your Linux distribution or from Docker's own offline packages before you begin.
- An account that may use Docker: `root`, or a member of the `docker` group.

**The database** needs nothing from you. COVE brings its own PostgreSQL and asks no question about it. If your site wants COVE to use a PostgreSQL it already runs, see [Your own PostgreSQL](#your-own-postgresql).

**If other people will open COVE from their own computers**, have the name they will type ready, for example `cove.example.test`, pointing at this machine. Best is a certificate for that name with its chain, and its private key without a passphrase, both as PEM files. Without one, COVE makes its own certificate and browsers warn about it.

You need nothing about sign-in now. The first administrator is made in the browser, and sign-in providers (Microsoft Entra ID, AD FS, Okta, Keycloak, Google and others) are added in COVE afterwards, where a provider can also be limited to your own domain: see [Sign-in and first access](sign-in.md).

## Install

1. Copy the package to the machine and unpack it:
   ```bash
   tar -xf cove-0.9.0-offline.tar
   cd cove-0.9.0
   ```
2. Start the installer and answer its questions:
   ```bash
   ./install.sh
   ```

The questions:

| Question | Answer |
|---|---|
| Which one? | `sample` for a look around with made-up data, `install` for your own use, `join` to add this machine to a COVE that already runs |
| One machine or several? | Only for `install`. Enter for one machine. `several` if [more machines](several-machines.md) will join; then the installer also asks for this machine's own address |
| Name or address | Only for `install`. Enter keeps COVE to this machine. Give a name or an address to let other computers in |
| Certificate file | Only if other computers may come in. Enter lets COVE make one itself |

The installer checks the package's files and the machine, loads the images, creates the passwords on this machine, starts COVE and waits until it answers. Then it prints the address and, for `install`, a **setup code**.

3. Open the address in a browser. COVE shows its first page, **Setup**.
4. Type the setup code. It proves that you are the person who installed COVE, and not just the first one to find the address. Letter case, spaces and hyphens do not matter.
5. Choose a username, the name to show, and a password of at least 12 characters. Give your first site a name, for example `Head office`.
6. You are signed in as the **root administrator**. COVE offers you two-step sign-in with an app on your phone. From here you add accounts for others, or a sign-in provider.

Each run of `./cove setup-code` prints a new code, and only the newest one works, once. It is in no file and no log. If you lost it before you used it, `/opt/cove/cove setup-code` gives another. Keep the root administrator's password safe; if it is lost, `/opt/cove/cove reset-root` on this machine gives a new temporary one. Use that command too if someone who knows the username keeps guessing: then a sign-in from a new browser can be held up, but the temporary password still works.

To check a signed package against the release's public key first, carry the key by another route than the package and run `./install.sh verify --public-key cove-0.9.0-release-public-key.pem`. It must print `signature: ok` and `checksums: ok`. `./install.sh check` checks the machine and the package and changes nothing.

## Several machines

COVE can run on two or more machines at one common address, to share the load or to have a spare. The first machine holds the database, and the others join it with a file and a code. One of them can hold a standby copy of the database, which one command makes the main one. You bring the load balancer or DNS. [COVE on several machines](several-machines.md) has the steps and the limits. An installation of one machine can become the first of several later, with `./install.sh --reconfigure`.

## The two ways to run

| Choice | What you get | Sign-in |
|---|---|---|
| `sample` | COVE filled with made-up data: two sites, a dozen accounts. Nothing of yours is in it | Built-in accounts, no password |
| `install` | COVE for your own use. It starts empty | Accounts with passwords in COVE, sign-in providers, or both |

**`sample` answers only on this machine** (`http://127.0.0.1`), because it has no passwords. It cannot be turned into an installation of your own later: made-up records must never mix with real ones. Remove it, or install next to it (below).

**`install` answers where you say:**

- **This machine only** (`http://127.0.0.1:8080`, or the next free port). Nothing leaves the machine, so there is no certificate.
- **Other computers too** (`https://` and the name you gave). This is always HTTPS, on port 443, or on 8443 or the next free one if 443 is taken.

To reach a COVE that answers on its own machine only from your computer, use SSH: `ssh -L 8080:127.0.0.1:8080 you@the-machine`, then open `http://127.0.0.1:8080`.

### The certificate COVE makes itself

If you give no certificate, the installer makes one on this machine, for the name you gave and for the machine's own names and addresses. It is good for one year. It uses the machine's `openssl`, or the one in COVE's image if the machine has none.

The connection is encrypted, but **browsers warn**, because no authority vouches for this certificate. The installer prints its fingerprint (SHA-256). Compare it with the one the browser shows before you go on, at least the first time. [Divers](divers-and-notifications.md) refuse such a certificate unless their computer is told to trust it, so give COVE a real one before you use them.

**To put your own certificate in**, use Admin → Server certificate in the console ([COVE's own certificate](server-certificate.md)), or at any time:

```bash
./install.sh --reconfigure
```

Press Enter at the name, then give the certificate file and the key file. The same command renews a certificate that runs out. A certificate that COVE made is made anew when `./install.sh` runs in its last 30 days. `./cove status` shows how many days the certificate in use has left, and warns below 30.

### Certificates of your own authority

If a sign-in provider's certificate was signed by a private authority, COVE must know that authority. Add it in the console under Admin → Server certificate; nothing restarts. Or copy its file (PEM) into `/opt/cove/trusted-ca/`, make it readable (`chmod 644`), and run `/opt/cove/cove restart`. In an answers file, `TRUSTED_CA_FILES` does the same.

## Install without questions

Copy `answers.example.env` to `answers.env`, fill it in, and run:

```bash
./install.sh --config answers.env
```

The file is read as `KEY=VALUE` lines and is never run as a script. The installer stops and names every answer that is missing. `MODE=empty` and `MODE=production` from 0.2.0 still work and mean `install`.

A sign-in provider can come from this file too (`OIDC_AUTHORITY` and the lines after it), as in 0.2.0. Its redirect address is `https://<name>/auth/callback`. With `FIRST_ADMIN_GROUP` the people of one group are let in at once. COVE shows this provider in the console, but it is changed only here: run `./install.sh --config answers.env` again. An empty `OIDC_AUTHORITY=` takes it away.

A second installation on the same machine needs its own folder and name:

```bash
./install.sh --dir /opt/cove-two --project cove-two
```

The installer picks the next free port, or asks for one. It refuses a name that another installation uses.

## Your own PostgreSQL

For `install`, not for the sample. COVE then starts no database of its own, and your database administrator looks after the server, its updates and its backups.

1. The administrator prepares the server as [The database](database.md) says: PostgreSQL 18, one database, two group roles and two logins.
2. Put the two passwords in two files on the machine where COVE will run.
3. In the answers file, give:
   ```
   DATABASE=external
   DATABASE_HOST=postgres.example.test
   DATABASE_PASSWORD_FILE=/root/cove-service-password.txt
   DATABASE_MIGRATOR_PASSWORD_FILE=/root/cove-migrator-password.txt
   DATABASE_CA_FILE=/root/site-root-ca.crt
   ```
   Leave out the last line if your PostgreSQL's certificate comes from a public authority. `answers.example.env` has the port, the names and the rest.

The connection is always encrypted, and COVE checks the server's certificate and its name. `DATABASE_VERIFY_CERTIFICATE=no` turns the check off: the connection is still encrypted, but COVE cannot tell who answers. The host name must resolve through DNS inside Docker; a line in `/etc/hosts` is not enough. An installation cannot change between its own database and yours later: the records would not move.

## Kubernetes or OpenShift

Load `images/cove-app.tar.gz` into your registry, then follow [Kubernetes and OpenShift](kubernetes.md) with `chart/examples/disconnected.yaml` as the start. PostgreSQL and object storage are your own services there. `migrations/cove-idempotent.sql` is for sites that require a reviewed database script.

## Day to day

Everything lives in one folder, `/opt/cove` unless you chose another. `./cove` there lists its commands:

| Command | What it does |
|---|---|
| `./cove status` | What is running, whether COVE answers, how long its certificate is still valid, and whether each sign-in provider works |
| `./cove setup-code` | A code for the Setup page, while there is no root administrator |
| `./cove reset-root` | A new temporary password for the root administrator, shown once |
| `./cove tls-reset` | Answer with the installer's certificate file again, not with the one chosen in the console. That one stays stored |
| `./cove stop`, `./cove start` | Stop and start. Data is kept |
| `./cove logs api` | The last lines COVE wrote. Also `worker`, `migrate`, `db` |
| `./cove grant ...` | Give or take a role for a person or group of a sign-in provider, from scripts. The console does the same. See [Sign-in and first access](sign-in.md) |
| `./cove requeue ...` | Run imports or reports again that COVE set aside after five failed attempts. See `docs/runbooks/growing-queues.md` |
| `./cove backup --out DIR --key KEY.pem` | A backup of the database, the files and the key ring, signed with your key. See [Backup and restore](backup-restore.md) |
| `./cove restore --in DIR --public-key KEY.pub` | Put a backup in place of what is here now. It asks first |
| `./cove node invite`, `node list`, `node remove` | Let other machines join, see them, shut one out. See [COVE on several machines](several-machines.md) |
| `./cove db status`, `db promote`, `db rejoin` | With a standby database on a second machine: see it, take over, come back. See [COVE on several machines](several-machines.md#take-over) |
| `./cove support` | One file with versions, states and recent logs, to send with a question. Read it first: logs can name your machines |
| `./cove uninstall` | Remove the containers. Data and settings stay; `./install.sh` brings COVE back |
| `./cove uninstall --delete-data` | Remove everything, after you type `delete` |

COVE starts again by itself after a restart of the machine, as long as Docker starts.

**Replace the certificate** in the console under Admin → Server certificate: see [COVE's own certificate](server-certificate.md). COVE can make the request for your certificate authority there, and nothing restarts. If nobody can get in any more: `./cove tls-reset`.

The other way is `./install.sh --reconfigure` with new files. **A certificate chosen in the console wins**: COVE stores the new files but does not answer with them until you run `./cove tls-reset`. The installer says so when that is the case.

The other guides in `docs/operations/` were written for the source repository. Where one says `tools/compose.sh ...`, the same command works from the installation folder. Where one says `make ...`, it does not apply to an installed package.

## Update

1. **Take a backup** and check that it ends with `backup: ok`: see [Backup and restore](backup-restore.md).
2. Unpack the newer package and run its `./install.sh`.

It finds the installation, asks once, keeps your settings, passwords and data, loads the new images, updates the database and starts COVE. COVE does not answer for a short time. The settings from before are kept as `.env.previous`, and the older image stays on the machine. An older package refuses to run over a newer installation. Going back is described in [Docker Compose: upgrade, go back, size](compose-upgrade.md); it was not rehearsed with packages.

To change settings, for example the name, the certificate or the port, run `./install.sh --reconfigure`. Enter keeps the present answer.

## Coming from 0.2.0

COVE 0.3, 0.4, 0.5, 0.6, 0.7 and 0.8 update 0.2.0 in place, as above. An update from 0.3.0, 0.3.1, 0.3.2, 0.4.0, 0.5.0, 0.6.0 or 0.7.0 changes nothing you have to act on, with these things to know. For 0.8: the database does not change. Active policies now also judge SSH host keys, ciphers and MACs and the signature of a server's handshake, so the next evaluation can open findings that were not there before. A certificate counts as in use at an address only where a scan or traffic saw it, and as replaced once another one was seen there more than 8 days after its own last sighting; counts and alerts on Certificates follow that. For 0.7: the update builds six indexes, and imports wait while it does (seconds on a small site, minutes on one with millions of connections). For 0.7 also: a role without the right to see single connections no longer gets machine names on a service's page, and the executive viewer can open Exposure and download finished leadership reports; see People and roles. For 0.6 and later: if COVE AI is set to **Counts and names**, it sends more kinds of names from the first question after the update (code projects, suppliers with their products and versions, and common algorithm names). Choose **Counts only** before you update if you do not want that; see [COVE AI](cove-ai.md). Sites, records, reports, connections and settings stay. Everyone has to sign in once more, because sessions from 0.2.0 end. What changes depends on how 0.2.0 was installed:

| In 0.2.0 | After the update |
|---|---|
| `sample` | The same. If other computers could reach it, that ends: it answers on this machine only |
| `empty` | **The built-in account without a password is gone.** The installer prints a setup code; open COVE and create the administrator, who sees your site and everything in it. If other computers could reach it, the address changes from `http://` to `https://` on the same port, with a certificate COVE makes (above) |
| `production` | People sign in as before, and nothing has to change at your identity provider. The installer also prints a setup code: an administrator can use it to create the root administrator, who can still sign in when the provider is down |

After an update of `empty`, nobody can open COVE until the administrator is made. Divers that were set up before go on delivering in the meantime (since 0.3.1; 0.3.0 refused them until then, and they delivered again afterwards).

A self-signed certificate from the installer can now be replaced in the console, under Admin → Server certificate.

If an `empty` installation was open to other computers and divers send to it, they still use the old `http://` address and stop. Put a certificate in that their computers trust, then run each diver's new install command from the console.

## Coming from 0.1.0

COVE 0.1.0 used SQL Server and RabbitMQ. Since 0.2.0 COVE keeps its data in PostgreSQL. **So this is a new installation: no data is carried over**, and a backup of 0.1.0 cannot be restored into it. The installer sees a folder of 0.1.0, stops, and changes nothing in it.

**To keep the old one running next to the new one**, install the new one in another folder and under another name:

```bash
./install.sh --dir /opt/cove-pg --project cove-pg
```

Both need their own port. You then connect your sources to the new one, give people their roles again, and look things up in the old one while you still need it. The machine must have memory and disk for both.

**To remove the old one** when nobody needs its records any more, run its own command and type `delete`:

```bash
/opt/cove/cove uninstall --delete-data
```

That cannot be undone. The old images stay until you remove them: `docker image ls` lists them, `docker image rm` removes one. If the old installation was in `/opt/cove` and is gone, the new one can use that folder and the usual name.

## When it does not start

The installer prints the last lines of whichever part failed. The full output is in `install.log` in the installation folder.

| What you see | Likely cause | What to do |
|---|---|---|
| `NOT OK  Docker is installed, but this account may not use it` | The account is not in the `docker` group | Run with `sudo`, or add the account to the group |
| `port ... is already in use` | Another program answers there | Choose another port |
| `db` did not become healthy | Too little memory, or the disk is full | `./cove logs db`. Free memory or disk space, then `./cove start` |
| `this installation keeps its data in SQL Server` | The folder holds COVE 0.1.0 | See [Coming from 0.1.0](#coming-from-010) |
| `the name ... is already used`, or `Docker still holds data of an earlier installation` | Another installation has that name | Give another `--dir` and `--project` |
| `migrate` failed | The database refused the update | `./cove logs migrate`. With your own PostgreSQL, the log names what is missing: a role, a password, or trust in its certificate |
| `api` stops at once, log says `configuration is invalid` | A setting is missing or not `https` | The log names the setting. Run `./install.sh --reconfigure` |
| `api` stops at once, log mentions the certificate | The key has a passphrase, or does not belong to the certificate | Give the right pair with `./install.sh --reconfigure` |
| The browser warns about the certificate | COVE made it itself | Compare the fingerprint the installer printed, or replace it: Admin → Server certificate |
| Nobody gets in after a new certificate was chosen in the console | Browsers do not accept it | `./cove tls-reset` |
| COVE still shows the Setup page to everyone | No root administrator was made yet | `./cove setup-code` gives a code |
| "The setup code is wrong" | It was typed wrong, used already, or a newer one was asked for | `./cove setup-code` gives a new one |
| The installer ends with `NOT WORKING YET`, or sign-in returns to COVE with a reason | COVE cannot reach or does not trust the identity provider, or the issuer address is wrong | The message says which. The provider's name must resolve through DNS inside Docker; a line in `/etc/hosts` is not enough. A private certificate authority goes into [`trusted-ca/`](#certificates-of-your-own-authority). Then wait half a minute, because COVE does not ask a failing provider more often. `./cove status` checks again |
| "neither your account (…) nor a group you are in has a role" | Nobody was granted a role, or the group value differs | The message shows the account ID. See [Sign-in and first access](sign-in.md) |
| Containers cannot read their files; Docker uses SELinux | Files lack the container label | `chcon -R -t container_file_t /opt/cove/secrets /opt/cove/trusted-ca /opt/cove/connection-keys /opt/cove/nodes /opt/cove/dbsetup.sh /opt/cove/dbshare.sh`, then `./cove start`. Not tested |

## What is on the machine

| Where | What |
|---|---|
| `/opt/cove/.env` | The settings. No password is in it |
| `/opt/cove/secrets/` | Passwords created by the installer, the certificate and its key, and the client secret of a provider from the answers file. Only the owner can open the folder |
| `/opt/cove/trusted-ca/` | Certificate authority files COVE trusts in addition to the usual ones |
| `/opt/cove/connection-keys/` | Keys that connections and COVE AI name by reference: one file for each key |
| `/opt/cove/nodes/` | Only with several machines: the database's certificate and its authority |
| Docker volumes `<name>_cove-db`, `_cove-evidence`, `_cove-keys` | The database with the queue of waiting work, uploaded files and reports, and the key ring that protects sessions and the secrets kept in the database |
| Ports | On this machine only: one HTTP port on `127.0.0.1`, 8080 or the next free one. For other computers: one HTTPS port, 443 or 8443, and one more on `127.0.0.1` for health checks, 8080 or the next free one |

The database answers only inside Docker's own network. Nothing but the ports above is opened. The first of several machines, and one with a standby database, also open port 5432 on their own address, for the machines you invite.

## Building the package

For whoever makes a release, on a machine with internet, from a clean checkout of the commit to ship:

```bash
tools/offline-bundle.sh build <dir> --sign-key <release-private-key.pem>
```

It writes the package, a `SHA256SUMS` for it, its signature, and the public key. The key is the releaser's own (ECDSA P-384; the signature is classical, not quantum-safe) and is never stored in the repository or the package. Without `--sign-key` the package says it is unsigned. `tests/install/offline.sh <package.tar>` installs a package on a machine with no network and checks the result; `tests/install/cluster.sh <package.tar>` does the same with several.

## Not covered

- **Docker itself**, the operating system and their updates.
- **High availability.** One machine is one point of failure. [Several machines](several-machines.md) share the load and go on when one without a database fails. If the one with the main database fails, everything stops until a person runs one command on the standby, or restores a backup. Nothing takes over by itself. With a PostgreSQL cluster of your own, use [Kubernetes](kubernetes.md).
- **Scheduled backups and their encryption.** See [Backup and restore](backup-restore.md).
- **Image scanning and your transfer procedure** into the closed network.
- **Evidence from other closed networks** arrives as signed data packages: see `docs/offline-packages.md`.
