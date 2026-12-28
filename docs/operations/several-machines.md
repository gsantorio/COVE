# COVE on several machines

One COVE can run on two or more Linux machines, installed from the [offline package](offline-install.md). People type one address; every machine answers with the same records, accounts and sessions. This shares the load, and people can go on working when a machine other than the first one fails.

**Read this first: the first machine holds the database.** If it is lost, every machine stops until it is back or its backup is restored. A second copy of the database that can take over is a separate step and is not in this version. Until then, [backups](backup-restore.md) are what protects your records.

**What was tested:** `tests/install/cluster.sh`, with three machines simulated as containers on one host, each with its own Docker, on one network without a way out. **Not tested:** separate physical or virtual machines, a real load balancer, DNS with several addresses, machines on different networks, a firewall between them.

A **node** in the name of a command is a machine that runs COVE.

## What you need

- Two or more machines as in [Before you start](offline-install.md#before-you-start). A machine that joins needs Docker Compose 2.24.4 or later. All of them need the right time: COVE runs on their clocks, and a join file ends after 24 hours.
- An IPv4 address for each machine that does not change. IPv6 between the machines is not supported.
- One common address that people type, for example `cove.example.test`, and your own **load balancer** or **DNS** that spreads it over the machines. The package brings none.
- These connections open:

| From | To | Port | For |
|---|---|---|---|
| People, divers, pipelines | Load balancer, or every machine with DNS alone | 443 | COVE |
| Load balancer | Every machine | 443 | COVE and the health check |
| Every machine that joins | The first machine | 5432 | The database, over TLS |

- One certificate for the common address. Without it every machine makes its own, and browsers warn again each time they reach another machine.

Kubernetes is the other way to run several machines: see [Kubernetes and OpenShift](kubernetes.md). Use it if you want COVE with a PostgreSQL cluster of your own.

## 1. Install the first machine

Unpack the package and run `./install.sh`. Choose `install`, then `several`. It asks for two addresses:

- **The common address:** what everyone types, for example `cove.example.test`.
- **This machine's own address:** how the other machines and the load balancer reach it, for example `192.0.2.11`.

Go on as in [Install](offline-install.md#install): open COVE, type the setup code, create the administrator. If the common address does not lead anywhere yet, set up the load balancer first (step 3).

Then choose one certificate for the common address in the console, under Admin → Server certificate. It reaches every machine within seconds, also machines that join later. See [COVE's own certificate](server-certificate.md).

**You have COVE on one machine already?** Update it, take a backup, then run `./install.sh --reconfigure` from the package on it and choose `several`. The installer moves reports, waiting uploads and the key ring into the database, then opens the database for machines you invite. COVE does not answer while this runs. Nothing is lost, and nothing is deleted where it was. If moving a file fails, COVE goes on as one machine and the installer says why. There is no way back to an installation of one machine, but the first of several also runs well alone.

This works with the PostgreSQL that COVE brings, not with `DATABASE=external`.

## 2. Let another machine join

On the **first machine**, with the new machine's own address:

```bash
/opt/cove/cove node invite --address 192.0.2.12
```

It writes a join file, `cove-join-192.0.2.12.join`, and shows a code. The code is shown only now. From this moment the database accepts connections from that address.

Carry the file and the code to the new machine by two different ways, for example the file on a USB stick and the code by telephone. Both together hold the way into your database.

On the **new machine**, unpack the same package and run:

```bash
./install.sh --join cove-join-192.0.2.12.join
```

It asks for the code and for this machine's own address, checks that it can reach the database, and starts COVE. There is no setup code: the accounts are there already. Delete the join file when COVE runs.

Without questions, use an answers file with `MODE=join`, `JOIN_FILE`, `JOIN_CODE_FILE` and, if it differs from the one in the file, `NODE_ADDRESS`: see `answers.example.env`.

**About the join file.** It holds the password of COVE's ordinary database login, the database's certificate authority, and your certificate with its key if you gave the installer one. It also holds what is in `trusted-ca/` and `connection-keys/`, and the sign-in provider from an answers file. It does not hold the passwords that can change tables or create logins. It is encrypted with the code. It can be used more than once until it ends, 24 hours after it was made. What stops someone who has both the file and the code is that time limit in the installer, and above all the first machine's list of addresses: from any other address the database refuses the connection.

**These stay on the machine where you set them**, so set them on the others too if you change them later: files in `trusted-ca/` and `connection-keys/`, and a sign-in provider from an answers file. What you set in the console reaches every machine. Set the [address for alerts](monitoring.md) (`COVE_WEBHOOK_URL`) on **one** machine only; two would send some alerts twice. That machine must run for alerts to go out.

## 3. Send people to the machines

**A load balancer** is the better way, because it notices a machine that does not answer:

| Setting | Value |
|---|---|
| Kind | TCP pass-through on port 443. COVE ends the encryption itself, so the balancer must not open it |
| Targets | Every machine's own address, port 443 |
| Health check | `GET https://<machine's address>:443/health/ready`, expects status 200. The check must accept the machine's certificate, or not check it |
| Sticky sessions | Not needed. A session works on every machine |

Use the port the installer printed if it is not 443.

With TCP pass-through, some balancers hide where a connection comes from. COVE then sees the balancer's address for everyone. It counts sign-in attempts for each address, so many people who sign in with a password in the same minute can be asked to wait. Keep the source address if your balancer can.

**DNS alone** also works: give the common name one address record for each machine, with a short lifetime. DNS does not notice a machine that fails. Some people then see an error until you take its address out and their computers forget it.

Divers, pipelines and sign-in providers use the common address too, never the address of one machine.

## Day to day

On the first machine:

| Command | What it does |
|---|---|
| `./cove node invite --address A` | Lets the machine at A join. Running it again makes a new file and code |
| `./cove node list` | The invited machines, and which are connected now |
| `./cove node remove --address A` | Shuts a machine out of the database and closes its connections |

`backup`, `restore`, `setup-code` and `node` belong on the first machine. `status`, `logs`, `stop`, `start` and `restart` work on each machine, for that machine.

**A backup** is taken on the machine with the database, which is the first one. It holds everything, whichever machine did the work. **A restore** stops COVE only on the machine it runs on, the first one. So run `./cove stop` on every other machine before it, and `./cove start` there when it is done.

**How many machines.** Each one can open up to 80 connections to the database, and the database accepts 400. For more than four machines, add for example `COVE_DB_MAX_CONNECTIONS=800` to `.env` on the first one, run `./cove start`, and watch its memory. The database is one server for all, so more machines help with many people, imports and reports, and not with a slow database.

## Update

Take a backup. Then, with the same package everywhere:

1. **The first machine:** `./install.sh` from the unpacked new package. It updates the database. No machine can work while the database restarts.
2. **Each other machine**, right after: the same command. It has no database to update.

Between the two steps the other machines run the older version on the newer database. Keep that time short.

The installer on a joined machine compares its package with the database before it changes anything. If they do not fit, it stops and says which machine to update.

## Remove a machine

1. Take it out of the load balancer or DNS.
2. On the first machine: `./cove node remove --address 192.0.2.12`.
3. On that machine: `./cove uninstall`. This removes COVE and its settings there. The records are on the first machine and stay.

If the machine was stolen or broken into, do step 2 at once. It had the password of COVE's ordinary database login and access to everything COVE holds, so treat the records, the sessions and the secrets kept in COVE as known to others. To give the database a new password: on the first machine, delete `secrets/cove_db_password` in the installation folder, run `./install.sh` from the package, then invite every other machine again and run `./install.sh --join` there.

To change a machine's address, remove it and invite it again. When the **first machine's** address changes, run `./install.sh --reconfigure` on it, then give every other machine a new join file.

## When something fails

| Lost | What happens | What is lost | What to do |
|---|---|---|---|
| A machine that joined | The others go on. With a load balancer, new connections go to them after its next checks. Requests that were running there fail | No record. An import or report it was working on starts again on another machine | Repair it, or remove it and invite another |
| The first machine, or its database | **Everything stops, on every machine.** They go on by themselves once the database is back | Nothing, if its disk is intact | Bring it back |
| The first machine and its disk | Everything stops until you restored a backup | Everything since the last backup | Install a new first machine, [restore the backup](backup-restore.md), then invite the others again |
| The network between a machine and the first one | That machine is not ready; the others go on | Nothing | Repair the network |

Nothing here takes over for the first machine by itself.

## When a machine does not join

| Message | What to do |
|---|---|
| `this code does not open the join file` | Type it again. Letter case, spaces and hyphens do not matter |
| `damaged or was changed` | Copy the file again. If that does not help, make a new one |
| `the join file has expired` | Make a new one. If it is new, check the clocks of both machines |
| `does not accept this machine: ... was not invited` | The message names the address the first machine sees. Invite that one. It can differ from what you expect if the machine has several addresses, or if something between the two rewrites them |
| `no answer from the database` | COVE must run on the first machine, and port 5432 must be open from this one |
| `not with the certificate of the installation this machine joins` | The first machine's address changed or it was installed anew: make a new join file. Otherwise find out what answers at that address |
| `the join file is from COVE ...`, `the database is older` or `newer than this package` | Use the package that the first machine runs |

## How the database is protected

PostgreSQL answers on the first machine's own address only, and only over TLS 1.3. Its access list (`pg_hba.conf`) has one line for each invited address, for one login and one database, with a password (SCRAM). COVE's own containers on the first machine use Docker's internal network. Nobody else is let in, whatever password they have. Docker opens the port itself, and rules of `ufw` or `firewalld` on that machine usually do not apply to it, so block the port for others in your network if you want a second barrier.

The installer makes a small certificate authority for this installation. A joined machine accepts only a database certificate from that authority, for the address it connects to (`SSL Mode=VerifyFull`). It has nothing to do with the certificate that browsers see.

Sources, read on 2026-12-28: PostgreSQL 18, [pg_hba.conf](https://www.postgresql.org/docs/18/auth-pg-hba-conf.html), [TLS](https://www.postgresql.org/docs/18/ssl-tcp.html) and [connections](https://www.postgresql.org/docs/18/runtime-config-connection.html); Npgsql, [connection string](https://www.npgsql.org/doc/connection-string-parameters.html) and [security](https://www.npgsql.org/doc/security.html); Docker, [merging Compose files](https://docs.docker.com/reference/compose-file/merge/) and [firewalls](https://docs.docker.com/engine/network/packet-filtering-firewalls/).
