# Backup and restore

`./cove backup` takes a signed backup of an installation made from the offline package, and `./cove restore` puts one back. In the source repository the same script is `tools/backup.sh`, and `make restore-test` proves with the demo that a backup rebuilds the same system. All were run only with synthetic data.

A backup of COVE 0.1.0 (SQL Server) cannot be restored into later versions. A backup of 0.2.0 can be restored into 0.3.0.

**Backups are not encrypted.** Anyone who can read the backup folder can read everything in it. Since 0.3.0 that includes the key ring: with it, a reader can also open the two-step secrets, the client secrets of your sign-in providers, a COVE AI key and the key of a certificate chosen in the console, and can make up a session. Keep it on an encrypted disk with restricted access, or encrypt the folder yourself before you copy it elsewhere. The signature shows that a backup was not changed; it hides nothing.

**Nothing makes backups by itself.** See [Schedule it](#schedule-it).

## Take a backup

Create a signing key once, away from the COVE host if you can, and keep the private half out of the backup location:

```bash
openssl ecparam -name secp384r1 -genkey -noout -out backup-signing.pem
openssl pkey -in backup-signing.pem -pubout -out backup-signing.pub
```

```bash
/opt/cove/cove backup --out /backups/cove-2026-12-22 --key /secure/backup-signing.pem
```

Give full paths. The API and the worker are paused for a moment while COVE opens a database snapshot and copies uploads that wait to be processed. Requests wait during that time. The database itself is copied afterwards, while people go on working. The script prints the pause and records it in the manifest. The output directory must not exist. If a step fails, no backup is kept and the writers are resumed. Only killing the script outright (`kill -9`, power loss) can leave them paused: run `docker unpause cove-api-1 cove-worker-1`.

### Schedule it

Run the script from the host's own scheduler, as a user who may use Docker. For example, every night at 02:00 in `/etc/cron.d/cove-backup` (a `%` must be written `\%` there):

```
0 2 * * * root /opt/cove/cove backup --out /backups/cove-$(date +\%Y-\%m-\%d) --key /secure/backup-signing.pem >> /var/log/cove-backup.log 2>&1
```

Change the paths to yours. Each run needs a new folder name. Old backups are never deleted; decide how long you keep them. The rule `CoveBackupStale` warns when the last good backup is older than 26 hours. Copy each backup to another machine: a backup on the same disk is lost with the disk. This example was not run.

### What a backup holds

| File | Content |
|---|---|
| `database.dump` | The whole database, written by `pg_dump` in its custom format and read back once to check it |
| `evidence-staged.tar` | Uploads waiting to be processed or committed (`transient/`) |
| `evidence-reports.tar` | Generated report files (`reports/`) |
| `key-ring.tar` | The keys COVE encrypts and signs with (the `cove-keys` volume). Missing when COVE keeps them in the database; they are in the dump then |
| `evidence-objects.tsv` | SHA-256, size and path of every copied file, sorted by path |
| `evidence-references.tsv` | Every file the database refers to, with the digest the database recorded |
| `backup-manifest.json` | Schema `cove.backup/3` (`contracts/schemas/cove.backup-3.schema.json`; 0.2.0 wrote version 2, without the key ring): cutoff, schema version, row counts per site and table, unfinished work, snapshot digests, the row-level security policies and rights, file digests |
| `backup-manifest.sig` | Detached ECDSA P-384 / SHA-384 signature over the manifest |

If `unresolvedReferenceCount` is above zero, a file the database refers to was already missing or damaged in the live store. The script warns and still completes.

After a successful backup the script writes `.cove-last-backup.json` to the evidence store root: `{ "cutoff": …, "completedAt": … }`. It is for the backup-age metric only and is not signed.

With `Cove:EvidenceStore:Kind=Database` that time is written into the database instead (`LastBackupAt` in `InstanceState`), where every machine sees it.

## Where the evidence is

The evidence drawer reads source records from the **database**: an extract and a content digest per revision. They are in the database backup. The evidence directory holds two other kinds of file:

- **Staged uploads** in `transient/`. The worker deletes one when its import ends.
- **Report files** in `reports/`.

The directory is **not** content-addressed and not append-only. Files have random names. Their digests are in the database.

## One cutoff

The cutoff is the moment of a database snapshot, opened while both writers are paused. Everything committed before it is in the backup and nothing later is. The row counts in the manifest and the copy of the database both come from that one snapshot, so they always agree, whatever is written meanwhile.

- **Staged uploads are copied during the pause**, because the worker could otherwise delete one that the backed-up database still needs.
- **Report files are copied after the pause.** A report file is written once and never changed. The only file COVE deletes is one that no database row refers to. So every report file the database refers to at the cutoff still exists when it is copied.

A report written after the cutoff can end up in the archive. It is harmless: COVE opens a file only through a database row, and the restored database has no row that names it. It takes up space and nothing removes it. `make restore-test` creates such a file and checks that the restored system does not refer to it.

This argument depends on nothing deleting referenced report files. A future retention rule for report files must be excluded during a backup.

## What is not covered

| Not in the backup | Consequence |
|---|---|
| The files in `secrets/` and `.local/` | A new installation makes its own database passwords; keep connector credentials in your secret manager |
| Certificate files of the installer, `trusted-ca/`, `connection-keys/` and settings, a sign-in provider from the answers file included | Give them to the new installation; see [On another machine](#on-another-machine) |
| The database logins and their passwords | They belong to the server, not to the database. A new installation makes its own; see [Roles first](#roles-first) |
| Images and configuration | Keep the release whose migration the manifest names |
| Encryption | **Not implemented.** The database file, the evidence archives and the manifest are readable by anyone who can read the directory. Store them on encrypted, access-controlled storage. |
| Point-in-time recovery | You can only return to a cutoff. COVE does not archive the write-ahead log. With your own PostgreSQL, your administrator can |

**The key ring in the database.** With `Cove:Identity:SessionKeyRing=Database`, the keys are in the `ProtectionKeys` table and so in the database file. That is the default of the Helm chart.

**If a backup may have been read by someone else**, treat its secrets as known: change the client secrets at your sign-in providers and in COVE, let everyone with two-step set it up again, replace a COVE AI key, and let people change their passwords. Passwords are stored only as slow, salted hashes, so good ones are hard to find out. To end every session, delete the keys (the files in the `cove-keys` volume, or the rows of that table) and restart COVE. Do that last: what was encrypted with them cannot be read any more and has to be typed in again.

**S3 evidence store.** `tools/backup.sh` refuses to run when the evidence store is an S3 bucket. Staged uploads (`transient/`) and reports (`reports/`) have the same names there, so the same order applies: copy `transient/` while the writers are stopped, then `reports/`. This has not been built or tested.

**Files in the database.** With `Cove:EvidenceStore:Kind=Database`, uploads and reports are in the database file, at the same cutoff as everything else. `./cove backup` then pauses nothing, both evidence archives and `evidence-objects.tsv` are empty, and the manifest says `"store": "database"`. The script still checks every file the database refers to: that all its pieces are there and that its recorded digest is the expected one. It does not hash the content again.

### Waiting work

The queue is a table of the database. It is part of the backup, with the same cutoff as everything else, so no work is lost between two systems. A job that was waiting or half done at the cutoff runs again when the worker starts. A repeat is harmless: work that was finished before the cutoff is not processed again. The manifest counts the waiting jobs per site as `jobsWaiting`. A job that was set aside after five failed attempts stays set aside; `./cove requeue` puts it back.

## Restore

You need an installation of the same version of COVE or a newer one, for example a fresh one on a new machine ([Installing COVE without internet](offline-install.md)). Then:

```bash
/opt/cove/cove restore --in /backups/cove-2026-12-25 --public-key /secure/backup-signing.pub
```

Use your own copy of the public key. Never use a key found next to the backup. The command asks you to type `restore`, because **it replaces everything the installation holds now**.

What it does:

1. It checks the signature and every file. A changed file or another key stops it.
2. It loads the database next to the present one and unpacks the files next to the present ones. COVE keeps running. The disk must hold both copies for a while.
3. It compares the loaded copy with the signed manifest: every table's rows, every site, unfinished work, snapshot digests, every file, and the policies and rights that keep sites apart.
4. Only then it stops COVE, switches to the loaded copy, brings an older database up to date, and starts COVE. If anything fails before this step, the installation is as it was.

It refuses to mix kinds: a backup of a `sample` installation goes only into a `sample` one, and every other backup only into an `install` one. A backup of 0.2.0, `empty` or `production`, goes into `install`; there is no root administrator in it, so afterwards `./cove setup-code` gives the code to create one.

**Files and keys: folder or database.** What the backup holds as files, an installation that keeps files in the database takes in as well:

| The backup keeps files and keys | This installation keeps them | |
|---|---|---|
| in folders | in folders | Works |
| in the database | in the database | Works |
| in folders | in the database | Works. The restore copies them into the database with `files-to-database`. The two volumes must still be attached to the API |
| in the database | in folders | Refused, and nothing is changed. Switch the installation to the database first |

**Several machines.** Backup and restore run on the machine with the [main database](several-machines.md#take-over); on another one they stop and say where to go. After a take-over that is another machine than before, so move the schedule and the signing key there. A standby is not a backup: it repeats a wrong change too. Stop COVE on the other machines before a restore and start it there afterwards. A standby receives the restored database by itself. If the database is larger than what the main one keeps for a standby that falls behind (8 GB), the standby may need a new copy: `./cove db status` says so. The restore stops only the containers of the machine it runs on. It shuts everyone out of the database while it switches, but a machine that runs on can still show what it read before.

**Before the worker starts.** After the restore the worker runs again. It works off what was waiting, and it starts **connector pulls that are due, which contact source systems**. Pulls go on from the checkpoint at the cutoff, and records already known are not stored twice. To look at the restored system first, add `--without-worker`; start it later with `./cove start`.

**Afterwards:**

- A page that was open in a browser during the restore must be loaded again before a change in it can be saved.
- Tell people what was lost: everything recorded after the cutoff. Report and import numbers issued after the cutoff may be issued again for different content.
- Accounts, passwords, two-step sign-in, sign-in providers and roles are those of the backup. The accounts of the installation you restored into are gone, its root administrator too.
- **COVE's own certificate:** if one was chosen in the console, it is in the backup with its key, and COVE answers with it again after the restore, also on another machine. If the key ring is missing, COVE cannot open that key: it answers with the installer's certificate, says so in the console, and you make a new request. Authorities added in the console come back too.
- A backup of 0.2.0 holds no key ring, and sessions from 0.2.0 do not go on in 0.3.0. Everyone signs in again. On another machine, a COVE AI key that was pasted in the console has to be pasted again.

### On another machine

1. Install the same version of COVE or a newer one, with `install`. **Do not go through its Setup page**; the backup brings its own administrator.
2. Give it the same name (`HOST_NAME`) if you can. With another name, sign-in providers need the new redirect address.
3. Copy what a backup does not hold: your certificate and key if you gave them to the installer (one chosen in the console comes back by itself), the files in `trusted-ca/` and `connection-keys/`, and, if a sign-in provider came from an answers file, those answers with the client secret.
4. Run `./cove restore` with the backup and your public key.
5. Sign in with an account from the backup.

Until step 4 the new installation waits for its setup code. Nobody else can take it without that code.

### Roles first

The rights and policies inside the database name roles: `cove_app`, `cove_migrator`, `cove_service` and `cove_reporting`. Roles belong to the PostgreSQL server, so a backup does not hold them. If they are missing, a restore cannot put the rights back. `./cove restore` works into an installation that already has them. If you restore by hand, make the roles first, then an empty database that belongs to `cove_migrator`, then run as the server's administrator:

```bash
pg_restore -U postgres -d cove --exit-on-error --single-transaction database.dump
```

Never use `--no-owner` or `--no-privileges`: COVE would then start without the rules that keep sites apart, or not at all.

### With your own PostgreSQL

`./cove backup` and `./cove restore` work only with the database COVE brought itself. If COVE uses your PostgreSQL, your administrator backs it up. The order that keeps database and files together:

1. Stop COVE: `./cove stop`.
2. Back up the database: `pg_dump --format=custom` as a role that row-level security does not filter (the server's administrator), or your own tool.
3. Copy the Docker volumes `<name>_cove-evidence` and `<name>_cove-keys`. Without the second, everyone signs in again, the client secrets of sign-in providers must be typed again, and two-step codes from the app fail until two-step is reset. Recovery codes still work. A certificate chosen in the console needs a new request.
4. Start COVE: `./cove start`.

To restore, make the roles first, restore the database, put both volumes back, and start COVE. This was not rehearsed.

**Notices.** Nothing sends a notice on start; delivery happens only when someone calls `POST /api/v1/notices/run`. This build has only a mock channel. With a real one, a notice that was sent after the cutoff is pending again in the restored database and is offered to the channel with the same key, so the channel must refuse keys it has already delivered.

## `make restore-test`

Needs `make setup`. It starts the demo, backs it up, stops it, restores into the Compose project `cove-restore` and compares. It leaves the demo stopped with its volumes. Each run adds a few reports, one staged upload and, the first time, one snapshot to the demo data. Any mismatch gives a non-zero exit.

| Shown | How |
|---|---|
| Tampering is refused | A changed byte in the database or in the evidence, an edited manifest and a foreign key are each rejected |
| Same data | Row counts of every table and site against the signed manifest; snapshot digests recomputed from the restored rows; `pg_amcheck` over every table and index |
| Same protection | Every row-level security policy, right, trigger and function against the manifest; the login COVE runs as sees no import without a site, and may not delete audit events |
| Same answers | Readiness, coverage, capability, services, findings, snapshots and policies of both sites, compared field by field, without `version`: the number a restore must change |
| Same files | Every file's SHA-256, and every database reference resolved to a file with the recorded digest |
| One complete service path | Payroll: service view, dependencies, observations, every drawer and every source record, compared with the answers the source gave before the backup |
| Same dated reports | Three reports queued at the cutoff are generated separately on both sides from the same request. They are compared as JSON with sorted keys, without `metadata.generatedAt`, the one field that must differ. PDF, XLSX and CSV files embed that time too, so their bytes cannot match. One XLSX report made before the cutoff is compared byte for byte as a stored file. |
| The key ring came along | A session made on the source before the backup goes on in the restored copy |
| No source contacted | The source stack is stopped. The restored containers are alone on an internal network with no default route, and an outbound connection fails with "Network is unreachable" |
| Nothing replayed | No running worker. Waiting jobs stay in the queue, and a pending notice planted in the restored copy stays pending with zero attempts |

Limits:

- An internal Docker network still reaches the Docker host's own address on that network.
- The test shows that the API alone replays nothing. It does not start the worker, which **will** resume work as described above.
- It uses the synthetic demo only and cannot check an existing backup of yours.

It prints the restore duration and the data-loss window. The data-loss window in the test is a few seconds, because the test causes the loss right after the backup. In operation it is the time since the last backup.

**Objectives are unset.** The owner selects the recovery time and recovery point objectives, and how often to back up.

## Keys

- **Manifest key.** The operator supplies it, and COVE never stores it. Whoever holds it can sign a false backup, so keep it away from the backup storage. Keep the public key in a separate place, or a thief could replace both.
- **Lost key.** Old backups still verify with the public key. Create a new pair for new backups.
- **Algorithm.** ECDSA P-384 is classical and gives no protection against a quantum computer. Signatures verify with `openssl` and with `EcdsaP384Sha384` in `src/Cove.Offline`.

## Retention

**No evidence is deleted in this release, whatever is configured.** COVE cannot record a legal hold yet, so it cannot tell what must be kept. If a retention period is set, the worker logs a warning and deletes nothing for it. Some things are cleaned up in any case. Files in the database that no import and no report refers to go after a day, and rows about waits at sign-in a day after their last use. Two more go because the source records and the audit trail hold all they say: request keys (`Idempotency-Key`) after seven days, and the sightings of an unchanged certificate between the first and the latest.

| Setting (`Cove:Retention:`) | Deletes, once a hold register exists |
|---|---|
| `StagedUploadDays` | Original bytes of previews nobody committed; the run stays |
| `RejectedRowDays` | Diagnostics of rejected rows, of rows that were already stored, and the names shown for a check nobody saved; the run keeps its counts |
| `AuditEventDays` | Audit events of a site, except the records of retention deletions. At least 365 days |

Unset means keep for good. The purge code works in batches of 500. Each batch is one transaction that takes a lock, reads the active holds, deletes, and writes a `retention.purged` audit event. A hold on a site stops everything. A hold on a source keeps that source's data, and any hold keeps all audit events of the site. Integration tests cover this with a stand-in hold register.

Still needed:

- **A `LegalHolds` table:** `Id`, `SiteId` (row-level security), `SourceInstanceId` (null holds the whole site), `Reason`, `Reference`, `PlacedBy`, `PlacedAt`, `ReleasedBy`, `ReleasedAt`, `RowVersion`. Placing a hold must take the application lock `cove-legal-hold` in its transaction. An `ILegalHoldRegister` that reads the table then replaces `NoLegalHoldRegister`.
- **Report files:** a nullable `ReportJobs.FilePurgedAt`, so that an expired file is not mistaken for a missing one by the backup's reference check. There is no setting until then.
- **Notices:** a way to keep `DedupeKey` after deletion. Otherwise a deleted notice for an overdue milestone would be raised and sent again. There is no setting until then.
- **Backups:** deleting a record does not remove it from older backups. Their lifetime is the owner's decision.

## Kubernetes (guidance only, untested)

The scripts drive Docker Compose and do not run against a cluster. The same order applies:

1. Scale the API and every worker deployment to zero, or otherwise stop all writers.
2. Record the database time as the cutoff. Back up the database with the tooling of your PostgreSQL service.
3. Copy or snapshot the evidence volume or bucket while the writers are stopped, and the key ring claim if `identity.keyRing` is `path`. With `database`, the keys are in the database. With `evidenceStore.kind: database`, the files are there too and step 2 is all there is to copy.
4. Scale up again. Sign a manifest of the results with a key that is not stored in the cluster.
5. Test restores in a separate namespace whose NetworkPolicy denies all egress except to its own database, with the worker at zero replicas. Check that your network plugin enforces the policy.
