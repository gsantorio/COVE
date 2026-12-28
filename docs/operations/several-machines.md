# COVE on several machines

One COVE can run on two or more Linux machines, installed from the [offline package](offline-install.md). People type one address; every machine answers with the same records, accounts and sessions. This shares the load, and people can go on working when a machine fails.

**Read this first: one machine holds the main database, and every machine needs it.** If it is lost, COVE stops on every machine. A second machine can hold a **standby**: a live copy of the database. One command on that machine makes its copy the main one ([Take over](#take-over)). **Nothing does this by itself.** Until a person runs the command, nobody can work. Without a standby, you need the lost machine or a [backup](backup-restore.md).

A standby is not a backup. It repeats every change within moments, also a wrong one. Take backups as well.

**What was tested:** `tests/install/cluster.sh` and `tests/install/standby.sh`, with up to three machines simulated as containers on one host, each with its own Docker, on one network without a way out. The update was tested with a made-up later version that adds a table, and the two firewall rules below on a simulated machine. **Not tested:** separate physical or virtual machines, a real load balancer, DNS with several addresses, machines on different networks, a firewall between them, a large database, a slow network, two versions of PostgreSQL in one pair.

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
| Every machine | Each machine with a database, the standby too | 5432 | The database, over TLS |

- One certificate for the common address. Without it COVE makes one on the first machine, every machine that joins gets the same one, and browsers warn about it.
- For a standby: Docker Compose 2.24.4 or later on both machines with a database, and a disk on each with room for **two** copies of the database.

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

On the **first machine**, with the new machine's own address (add `--standby` if it should hold the [standby database](#4-add-a-standby-database)):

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

**About the join file.** It holds the password of COVE's ordinary database login, the database's certificate authority, and the certificate and key that COVE answers browsers with, yours or the one it made. It also holds what is in `trusted-ca/` and `connection-keys/`, and the sign-in provider from an answers file. It does not hold the passwords that can change tables or create logins; only a file made with `--standby` does. It is encrypted with the code. It can be used more than once until it ends, 24 hours after it was made. What stops someone who has both the file and the code is that time limit in the installer, and above all the list of addresses at the database: from any other address it refuses the connection.

**The join file is a copy of the settings of that moment.** It also carries the [address for alerts](monitoring.md) (`COVE_WEBHOOK_URL`) with its token. When you change one of these later, change it on every machine: files in `trusted-ca/` and `connection-keys/`, a sign-in provider from an answers file, and the address for alerts. What you set in the console reaches every machine by itself. Every worker needs the address for alerts, and together they [send each alert once](several-processes.md#alerts).

## 3. Send people to the machines

**A load balancer** is the better way, because it notices a machine that does not answer:

| Setting | Value |
|---|---|
| Kind | TCP pass-through on port 443. COVE ends the encryption itself, so the balancer must not open it |
| Targets | Every machine's own address, port 443 |
| Health check | `GET https://<machine's address>:443/health/ready`, expects status 200. The check must accept the machine's certificate, or not check it |
| Sticky sessions | Not needed. A session works on every machine |

Use the port the installer printed if it is not 443.

With TCP pass-through, some balancers hide where a connection comes from. COVE then sees the balancer's address for everyone. It allows 60 sign-in calls a minute from one address, over all machines. So 60 calls from anyone, also a stranger, then block password sign-in for everyone for that minute. Set up the balancer so that each person's own address reaches COVE.

**DNS alone** also works: give the common name one address record for each machine, with a short lifetime. DNS does not notice a machine that fails. Some people then see an error until you take its address out and their computers forget it.

Divers, pipelines and sign-in providers use the common address too, never the address of one machine.

## 4. Add a standby database

**Watch the standby. If it is away and the main machine restarts once, COVE is down until a person acts.** The main database cannot know whether the standby took over, so it waits. Nothing sends an alert about this by itself: set up [the check below](#watch-the-pair).

One other machine can hold the standby. It can be a new one, or one that joined already. The two machines must reach each other on port 5432 **in both directions**, each from exactly the address it was invited with. From the main machine to the standby, the port is what tells the main database about a take-over.

On the **first machine**:

```bash
/opt/cove/cove node invite --address 192.0.2.12 --standby
```

The database restarts once for this, and COVE stops answering for some seconds on every machine. The join file then also holds the administrator's passwords of the database and the key of its certificate authority, because the standby has to be able to do everything the first machine does. **With its code, this file opens everything COVE keeps.** Delete it when the machine has joined.

On the **other machine**, run `./install.sh --join` with the file, as in step 2. It asks what this machine does:

| Choice | |
|---|---|
| `both` (default) | It runs COVE and holds the standby |
| `standby` | It holds the standby only. Leave it out of the load balancer. After a take-over, `install.sh --reconfigure` with `THIS_MACHINE=both` in an answers file lets it run COVE too |
| `run` | It runs COVE only, and there is no standby |

The installer copies the whole database over the network and starts the standby. People go on working. At the end it checks that the main machine can ask this one too. If not, it stops with an error and says so. The standby follows all the same, but do not rely on it before `./cove db status` is good on both machines.

**Machines that joined before** know only the first database. `node invite --standby` names them and prints the command to run on each, for example:

```bash
/opt/cove/cove db hosts 192.0.2.11,192.0.2.12
```

Without it, they do not find the standby after a take-over. Machines that join later know both.

### Watch the pair

`./cove db status` works on either of the two. Its exit code is 0 only when one database accepts changes, the other one follows, each can ask the other, and the watcher that notices a take-over runs:

```text
$ /opt/cove/cove db status
Main database     192.0.2.11, this machine. It accepts changes.
Standby database  192.0.2.12 follows, 0 bytes behind (0 seconds).
```

A standby that vanished can still show as connected for up to a minute.

Let it run by itself on **both** machines. With `cron`, put these lines into `/etc/cron.d/cove`. They say nothing while all is well. Otherwise the text goes into the system log, and `cron` mails it to the account's owner if the machine can send mail. Or have your monitoring run the command and look at the exit code.

```text
PATH=/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin
*/5 * * * * root out="$(/opt/cove/cove db status 2>&1)" || { echo "$out"; echo "$out" | logger -t cove-db; }
```

If the watcher stops, it starts again by itself. If it does not, Docker shows the database container as `unhealthy` (`./cove status`), and `./cove db status` says that the watcher does not run. People can go on working. Restart the database soon: `./cove compose restart db`.

**When the standby is away,** the main database keeps the changes it has not received, up to 8 GB, and sends them when it is back. So the disk of the main machine needs that much free room. After more than 8 GB, the main database stops keeping them, and `./cove db status` says that the standby needs a new copy: run `./cove db rejoin` on it. To change the limit, put for example `COVE_DB_STANDBY_KEEP=20GB` into `.env` on both machines and run `./cove start`.

## Take over

When the machine with the main database is lost:

1. **Make sure that it is really off.** If it still runs and is only cut off from the standby, people and machines that reach it go on writing there, and that is lost later. Turn it off if you are not sure.
2. **Take its address out of the load balancer or DNS.** With DNS alone, people are sent to it until you do. If only the network between the two machines is cut, a balancer sees both as ready and splits people over two databases.
3. On the machine with the **standby**: `./cove db promote`. It says from when its last change is, and asks you to type `promote`.
4. Wait up to a minute. Every machine that knows both databases goes on with the new one by itself. People stay signed in.
5. Take [backups](backup-restore.md) on this machine from now on. Move a scheduled backup here, with its signing key.

`promote` refuses when the old main database still answers, because then nothing is lost yet. For a wanted switch, see below.

**The lost machine comes back.** Its database asks the other machine before it opens. That one took over, so it stays closed. COVE itself runs there and uses the new main database. Make the machine the standby:

```bash
/opt/cove/cove db rejoin
```

Then put its address back into the load balancer or DNS.

`rejoin` copies the database anew and follows it. The old database is kept on that machine, with any change that was never sent, until you run `./cove db delete-old`. COVE has no way to bring such changes over. From now on the pair works in the other direction.

**It does not come back.** On the new main machine: `./cove node remove --address 192.0.2.11`. Then run `./cove db hosts` on the other machines, as it prints. Later, invite another machine with `--standby`, and run `./cove db hosts` there again with the two new addresses.

**It comes back after you removed it.** Its database closes all the same: it was let in before and is refused now, and only a main database can do that. To make it the standby after all, run `./cove node invite --address 192.0.2.11 --standby` on the new main machine, then `./cove db rejoin` on the old one.

### Change places on purpose

For maintenance of the machine with the main database. Nobody can work between steps 2 and 3, usually less than a minute or two. Nothing is lost, if step 1 says that the standby follows.

1. `./cove db status` on either machine: the standby follows, 0 bytes or little behind.
2. Take the main machine out of the load balancer or DNS. Then run `./cove stop` on it. The database sends the standby everything before it stops.
3. On the standby: `./cove db promote`.
4. On the old main machine, when its maintenance is done: `./cove db rejoin`. It also starts COVE there. Put the machine back into the load balancer or DNS.

To go back, do the same the other way round.

### How a second main database is prevented

PostgreSQL counts each take-over in a **timeline** number. The database with the lower number is the old one.

- **A main database that starts** asks the other machine first. It opens if that one is still its standby. It stays closed if that one took over. If there is no answer although the other machine held a copy, nobody can know, so it also stays closed and waits.
- **A main database that runs** asks every 5 seconds, and shuts down when the other one took over.
- **Being taken out counts as well.** If the other machine answered as the standby before and now refuses this address, it took over and someone ran `node remove` there.
- **What it noticed stays written down.** The old database stays closed when the new one is off later. Only `rejoin` ends that, or a person with `db open`.
- **`promote`** refuses while the other main database answers. `--force` goes past this. If the old one is alive, what people saved in the last seconds is lost, and so is what they save until it closes.
- **COVE on every machine** asks both databases every 5 seconds, uses the one with the higher number, and never goes back to one that is behind it.

What this guarantees: a main database that was off does not open by itself after a take-over, whether it sees the other machine or not. That holds once the standby has followed it, and as long as nobody types a word to `db open`.

What it does not: if the two machines **cannot see each other while both run**, and someone promotes the standby, both accept changes until they see each other again. A machine that sees both uses the new one. A machine that reaches only the old one, first of all the old machine itself, cannot know and goes on writing there. When the two see each other again, the old database shuts down within seconds, and what was written there since the take-over is lost to COVE. It is only in the folder that `rejoin` keeps aside. That is why step 1 of a take-over is to turn the old machine off.

**The price of this caution:** when the standby is broken or off, and then the main machine restarts too, its database waits and COVE is down. `./cove db status` says so. It opens by itself when the standby is back. If you know that the standby did not take over, run `./cove db open`: it opens the database this once, and after the next restart it waits again. If the standby will be away for long, take it out: `./cove node remove`.

**If the new main machine is lost for good** and the old one is all you have, `./cove db open` works there too. It asks for other words, because it goes back to the records from before the take-over. The database closes again at once if the other machine answers as the main one.

**If you change the address or the network route of one of the two machines,** the other one can refuse it, and that looks like a take-over. Take the standby out first, change it, then invite it again.

## Day to day

On the machine with the main database:

| Command | What it does |
|---|---|
| `./cove node invite --address A` | Lets the machine at A join. With `--standby`, it can also hold the standby database. Running it again makes a new file and code |
| `./cove node list` | The invited machines, the version each runs, whether its API and worker run, and whether it is connected now |
| `./cove node remove --address A` | Shuts a machine out of the database and closes its connections |
| `./cove end-sessions` | Signs everyone out, on every machine. Works on any machine that runs COVE |

`backup`, `restore`, `setup-code` and `node` belong on the machine with the main database. Elsewhere they stop and say where to run them. `status`, `logs`, `stop`, `start` and `restart` work on each machine, for that machine.

On the two machines with a database:

| Command | What it does |
|---|---|
| `./cove db status` | Which one accepts changes, and how far the standby is behind |
| `./cove db promote` | On the standby: makes it the main one |
| `./cove db rejoin` | On the other one: takes a new copy and follows |
| `./cove db delete-old` | Deletes the database that `rejoin` kept aside. Asks first |
| `./cove db open` | Opens a main database that waits because its standby does not answer. Holds until its next restart |

**A backup** is taken on the machine with the main database. It holds everything, whichever machine did the work. **A restore** stops COVE only on the machine it runs on, which is the same one. So run `./cove stop` on every other machine before it, and `./cove start` there when it is done. On the standby, `./cove compose stop api worker` is better, because the database there then goes on following. The standby receives the restored database like any other change.

**How many machines.** Each one can open up to 80 connections to the database, and the database accepts 400. For more than four machines, add for example `COVE_DB_MAX_CONNECTIONS=800` to `.env` on the machine with the database, run `./cove start`, and watch its memory. With a standby, do this **on the standby first**: it stops following when the main one allows more connections than it does. The database is one server for all, so more machines help with many people, imports and reports, and not with a slow database.

## Update

Take a backup. Then, with the same package everywhere:

1. **The machine with the main database:** `./install.sh` from the unpacked new package. It updates the database. No machine can work while the database restarts.
2. **The machine with the standby**, right after: the same command. Its database restarts and catches up.
3. **Each other machine**: the same command.

**Between the steps** a machine that still has the older version does not fit the newer database. Its health check answers 503, so a load balancer sends everyone to the machines that are updated, and its worker takes no job. After its own update it is ready again. So after step 1 the machine with the main database carries everything alone; if it holds only a database, nobody can work until the next machine is updated. With DNS alone, people can still reach a machine that is not updated yet. `./cove node list` shows which version each machine runs. An update that does not change the database does not have this pause.

**The standby must run when you update the main machine.** Otherwise the main database would stay closed after its restart. The installer checks this first and changes nothing if the standby does not answer. Bring it back, or take it out with `./cove node remove`.

The installer compares its package with the main database before it changes anything on the other machines. If they do not fit, it stops and says which machine to update first.

A new package can bring a newer minor version of PostgreSQL. Between steps 1 and 2 the standby then runs the older one. PostgreSQL's documentation says this will probably work, promises nothing, and calls it safest to update standbys first. COVE cannot do that, because the main database has to be updated before anything else fits it. If the standby does not follow after step 2, run `./cove db rejoin` on it.

## Remove a machine

1. Take it out of the load balancer or DNS.
2. Where the main database is: `./cove node remove --address 192.0.2.12`. If that machine held the standby, the main database restarts once. Then run `./cove db hosts` on the other machines, as it prints. Otherwise they still look for a database there, and would go on with its old copy if someone promoted it.
3. On that machine: `./cove uninstall`. This removes COVE and its settings there. The records are where the main database is, and stay. If the machine holds a copy and no main database answers, `uninstall` refuses, because the copy may be the only one left.

### A machine was stolen or broken into

Whoever has the machine could read and change every record, and copy the keys that open sessions and the secrets kept in COVE. Removing the machine closes the database to it, and nothing else. **Do all of this, in this order**, where the main database is unless it says otherwise:

1. `./cove node remove --address 192.0.2.12`. Take the machine out of the load balancer or DNS.
2. **New database password.** Delete `secrets/cove_db_password` in the installation folder. If the machine held the standby, also delete `secrets/cove_migrator_password`, `secrets/cove_replica_password` and `secrets/ca_key`. Leave `secrets/postgres_password` as it is: that login is let in only from inside the machine with the database, never from another one, and the installer cannot change its password. Then run `./install.sh` from the package. It also clears settings that the machine may have left on the logins to stop COVE.
3. **Let the other machines in again.** Invite each one again (the standby with `--standby`) and run `./install.sh --join` there. Until then they do not reach the database.
4. `./cove end-sessions`. It signs everyone out. Before it, a session that the thief made up works from any computer, without the database.
5. **Look for what was added**, in the console: accounts, administrators, roles, groups, sign-in providers, connections, and keys of divers and pipelines. Remove what nobody knows. The audit trail helps, but the machine could write false entries into it.
6. **New passwords** for all accounts with a password, the root administrator first (`./cove reset-root`). Set up two-step sign-in again for everyone who uses it.
7. **New certificate and key** for the address people open: Admin → Server certificate. If COVE made the certificate itself, delete `secrets/tls_certificate` before step 2 instead. If it came from your certificate authority, have the old one revoked.
8. **New secrets at the other systems**: the client secrets of sign-in providers, the files in `connection-keys/`, keys and tokens that were pasted into COVE, and the token for [alerts](monitoring.md). After a change of files, give the other machines a new join file.

If records may have been changed, compare them with a [backup](backup-restore.md) from before.

If it was the machine with the **main database**, take over on the standby first ([Take over](#take-over)), then do these steps there. Without a standby, install a new first machine and restore a backup. The backup holds the old keys and sessions, so do steps 4 to 8 there as well.

To change a machine's address, remove it and invite it again. When the address of the **machine with the database** changes, take the standby out first if there is one. Then run `./install.sh --reconfigure` on it, and give every other machine a new join file.

## When something fails

| Lost | What happens | What is lost | How long | What to do |
|---|---|---|---|---|
| A machine without a database | The others go on. With a load balancer, new connections go to them after its next checks | Requests that were running there. An import or report it was working on starts again on another machine | Not at all for the others | Repair it, or remove it and invite another |
| The main machine, **with a standby** | **Everything stops, on every machine** | What the main database wrote in its last moments and had not sent. That is usually less than a second, and more if the standby was behind | Until someone runs `./cove db promote`, plus up to a minute | [Take over](#take-over) |
| The main machine, no standby, disk intact | Everything stops | Nothing that was saved | Until it is back | Bring it back |
| The main machine and its disk, no standby | Everything stops | Everything since the last backup | Until a backup is restored | Install a new first machine, [restore the backup](backup-restore.md), invite the others again |
| The standby | People go on working. There is no second copy | Nothing | Not at all, unless the main machine restarts while the standby is away: then until `./cove db open` | Repair it, or remove it and invite another |
| Both machines with a database, disks intact | Everything stops | Nothing that was saved | Until both are back, or one with `./cove db open` or `promote` | Bring back the main one first, if you can |
| Both, and their disks | Everything stops | Everything since the last backup | Until a backup is restored | As above |
| The network between the two with a database | People go on with the main one. The standby falls behind | Nothing, **if nobody promotes** | Not at all | Repair the network. Do not promote while the main machine runs |
| The network between another machine and the main one | That machine is not ready; the others go on | Nothing | Until it is repaired | Repair the network |

Nothing here takes over by itself.

## When a machine does not join

| Message | What to do |
|---|---|
| `this code does not open the join file` | Type it again. Letter case, spaces and hyphens do not matter |
| `damaged or was changed` | Copy the file again. If that does not help, make a new one |
| `the join file has expired` | Make a new one. If it is new, check the clocks of both machines |
| `does not accept this machine: ... was not invited` | The message names the address the first machine sees. Invite that one. It can differ from what you expect if the machine has several addresses, or if something between the two rewrites them |
| `no answer from the database` | COVE must run on the machine with the main database, and port 5432 must be open from this one |
| `the database could not be copied` | The lines above it say why. Often the disk is too small. Run the same command again |
| `not with the certificate of the installation this machine joins` | The address of the machine with the database changed or it was installed anew: make a new join file. Otherwise find out what answers at that address |
| `the join file is from COVE ...`, `the database is older` or `newer than this package` | Use the package that the machine with the main database runs |

## How the database is protected

PostgreSQL answers on the own address of the machine that holds it only, and only over TLS 1.3. Its access list (`pg_hba.conf`) has one line for each invited address, for one login and one database, with a password (SCRAM). COVE's own containers on that machine use Docker's internal network. Nobody else is let in, whatever password they have.

**Put a firewall in front of port 5432 as well.** The list decides who may sign in. It does not stop a computer that opens connections and says nothing: each takes one of the 400 places for up to 10 seconds, and enough of them block the database, and COVE with it. Rules of `ufw` or `firewalld` usually do not apply to a port that Docker opens. Use your network's firewall, or Docker's own chain on each machine with a database. This lets one other machine in. Repeat the second rule for each further one, with its address:

```bash
iptables -I DOCKER-USER -p tcp -m conntrack --ctdir ORIGINAL --ctorigdst 192.0.2.11 --ctorigdstport 5432 -j DROP
iptables -I DOCKER-USER -s 192.0.2.12 -p tcp -m conntrack --ctdir ORIGINAL --ctorigdst 192.0.2.11 --ctorigdstport 5432 -j RETURN
```

`192.0.2.11` is the machine with the database, where the rules go. They are gone after a restart of the machine: have your system load them again, after Docker has started. If your Docker uses its `nftables` backend, this chain does not exist; use your network's firewall.

The installer makes a small certificate authority for this installation. A joined machine accepts only a database certificate from that authority, for the address it connects to (`SSL Mode=VerifyFull`). It has nothing to do with the certificate that browsers see.

**These certificates end.** `./cove status` shows the days left.

| | Lasts | Renewed |
|---|---|---|
| The database's certificate | 10 years | When `install.sh` runs on that machine during the last two years, by an update for example. The other machines need nothing |
| The authority | 20 years | Never by itself. Take the standby out (`./cove node remove`), delete `secrets/ca_key` on the machine with the main database, run `./install.sh` there, then give every other machine a new join file, the standby with `--standby` |

If `secrets/ca_key` is lost, the next `install.sh` makes a new authority and says so. Every other machine then needs a new join file, and does not reach the database until it has one.

With a standby, each of the two machines has one more line for the other one, for the login `cove_replica`. That login can copy the whole database, and can do nothing else in it. The list of machines is a table in the database, so the standby has it too and lets the same machines in after a take-over. The standby uses PostgreSQL's streaming replication with a replication slot.

Sources, read on 2026-12-28: PostgreSQL 18, [standby servers](https://www.postgresql.org/docs/18/warm-standby.html), [hot standby](https://www.postgresql.org/docs/18/hot-standby.html), [replication settings](https://www.postgresql.org/docs/18/runtime-config-replication.html), [replication protocol](https://www.postgresql.org/docs/18/protocol-replication.html), [pg_basebackup](https://www.postgresql.org/docs/18/app-pgbasebackup.html), [pg_promote](https://www.postgresql.org/docs/18/functions-admin.html), [pg_hba.conf](https://www.postgresql.org/docs/18/auth-pg-hba-conf.html), [TLS](https://www.postgresql.org/docs/18/ssl-tcp.html) and [connections](https://www.postgresql.org/docs/18/runtime-config-connection.html); Npgsql, [several hosts](https://www.npgsql.org/doc/failover-and-load-balancing.html), [connection string](https://www.npgsql.org/doc/connection-string-parameters.html) and [security](https://www.npgsql.org/doc/security.html); cron, [cron(8)](https://man7.org/linux/man-pages/man8/cron.8.html) and [crontab(5)](https://man7.org/linux/man-pages/man5/crontab.5.html); Docker, [merging Compose files](https://docs.docker.com/reference/compose-file/merge/) and [firewalls](https://docs.docker.com/engine/network/packet-filtering-firewalls/).
