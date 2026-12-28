# The database

COVE keeps everything in one PostgreSQL database: the inventory, the evidence records, the audit trail and the job queue. Uploaded files and finished reports are in the evidence store: a folder, a bucket, or this database too. See [Files in the database](#files-in-the-database).

## What it needs
- **PostgreSQL 18 or later.** COVE searches text with a collation that ignores letter case, and version 18 is the first that can do this. `migrate` stops with a plain message on an older server.
- **Encoding UTF8**, and a PostgreSQL built with ICU. The official `postgres:18` image and the usual Linux packages are.
- **No extensions.** COVE installs none and needs none.
- One database for COVE alone. It does not have to be a server for COVE alone, but roles belong to the whole server: two COVE installs on one server share `cove_app`, so give each its own server.

## The roles

| Role | What it is | Rights |
|---|---|---|
| `cove_migrator` | Login of the release job (`migrate`). It owns the database and everything in it | Changes the tables. Not a superuser |
| `cove_app` | A group. Nobody signs in with it | Reads and writes data. Owns nothing. Cannot change or delete an audit entry |
| `cove_service` | Login of the API and the workers. Member of `cove_app` and of nothing else | Those of `cove_app` |
| `cove_reporting` | A group for reporting accounts ([Power BI](../powerbi.md)) | Reads the views in the schema `bi`. Leave it out if you do not use them |

**The API and the workers must never sign in as a superuser, as `cove_migrator` or as a role with `BYPASSRLS`.** Row-level security keeps the sites apart, and PostgreSQL does not apply it to such roles in full. COVE checks this at start: the API, the worker, `grant`, `requeue`, `run-report` and the seed commands stop with exit code 78 and say why. Being a member of such a role counts too. Only `migrate` signs in as the owner.

### Create them
Run this once, as an administrator of the server. Choose the two passwords yourself. In `psql`, `\password cove_service` sets one without writing it into a log.

<!-- A test runs exactly this block, and then the release job without any administrator right. -->
```sql
CREATE ROLE cove_app NOLOGIN;
CREATE ROLE cove_reporting NOLOGIN;
CREATE ROLE cove_migrator LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOBYPASSRLS PASSWORD '<migrator password>';
CREATE ROLE cove_service LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOBYPASSRLS PASSWORD '<service password>' IN ROLE cove_app;
CREATE DATABASE cove OWNER cove_migrator ENCODING 'UTF8' TEMPLATE template0;
REVOKE ALL ON DATABASE cove FROM PUBLIC;
GRANT CONNECT ON DATABASE cove TO cove_app, cove_reporting;
```

Then run `migrate` with `cove_migrator`. It needs no administrator right. It creates the tables, the site policies, the rights of `cove_app` and the reporting views.

### The settings

| Setting | Example |
|---|---|
| `Cove__Database__ConnectionString` | `Host=db.example.test;Port=5432;Database=cove;Username=cove_service;SSL Mode=VerifyFull;Root Certificate=/etc/cove/db-ca.pem` |
| `Cove__Database__PasswordFile` | `/run/secrets/cove_db_password` |
| `Cove__Database__MigratorConnectionString` | The same with `Username=cove_migrator`. Only the release job gets it |
| `Cove__Database__MigratorPasswordFile` | `/run/secrets/cove_migrator_password`. Only the release job gets it |

A password in the connection string is refused in production; it belongs in the file. A change of password takes effect when the process starts again.

### The demo and the lab
There `migrate` signs in as `postgres` and creates `cove_service` itself, from the password file (`Cove__Database__ProvisionApplicationLogin=true`). The password itself is not sent to the server, only what the server stores for it. Production refuses that setting.

## How sites are kept apart
Every table that belongs to a site has a policy: a row is visible, and can be written, only when its site is the one in the session setting `cove.site_id`. COVE writes that setting each time it takes a connection, also when there is no site; then no row matches. The policy is forced, so it binds the owner of the tables as well.

Three things differ:
- **The audit trail** also holds entries of no site, such as a sign-in. Those are visible in every site.
- **`RoleBindings` and `Outbox`** have to be read before the site is known. The functions `RoleBindingsOf` (which roles does this person have, given by which sign-in provider) and `ClaimJob` (which job is next) do that, and nothing else. They run as the owner of the tables, only `cove_app` may call them, and they return nothing while a site is in scope. Every other read and write of these tables needs the site.
- **The lists of sites and processed jobs** (`Sites`, `Inbox`) belong to no site and have no policy.

**Tables of the whole installation** have the opposite rule. `Accounts`, `AccountSecrets`, `SignInWaits`, `EndedSessions`, `InstanceState`, `SignInProviders` and `ProtectionKeys` can be read and written only while *no* site is in the session setting, so no page or report of a site can reach a password hash, a client secret or a session key. This rule is forced too. A site's pages still have to show who did what, so two things answer there: the view `AccountNames` (ID, account ID, name, username, last sign-in, and whether the account is disabled, for every account) and the function `GroupRolesLost` (which of the site's group roles a person no longer had at their last sign-in). Only `cove_app` may use them.

A role that can set `cove.site_id` chooses its site. The policies protect against a query that forgets the site, not against someone who can run SQL as `cove_service`. Guard its password.

This has two consequences:
- **A session as `cove_migrator` sees no site data** until it chooses a site: `SET cove.site_id = '<site ID>';`. An administrator who is a superuser sees everything.
- **The setting lives as long as the session.** See the next section.

## Files in the database
With `Cove__EvidenceStore__Kind=Database`, uploads that wait to be read and finished reports are rows of this database. Several machines can then share them without a shared folder or a bucket. Together with `Cove__Identity__SessionKeyRing=Database`, nothing that has to survive is left on the machines that run COVE.

| Table | Holds |
|---|---|
| `StoredFiles` | One row for each file: its site, upload or report, its SHA-256 and its length |
| `StoredFilePieces` | The content, in pieces of at most 1 MiB, so no process ever holds a whole upload in memory |

Both have the site rule described above, and `cove_reporting` cannot read them.

**How much room they take:**
- About the size of the file. In a measurement, 20 MiB that cannot be compressed took 4 % more. PostgreSQL compresses text where it can.
- An upload stays until its import ends. A preview that nobody saves stays, as it does in a folder.
- What no import and no report refers to goes after a day: an upload whose process ended in the middle, or a file that could not be removed at the time. The worker looks once an hour. No retention setting and no legal hold applies: a finished import removes its file in any case.
- A report stays for good. The smallest readiness report, as JSON over an empty inventory, has 11 KB. Reports grow with the inventory.
- PostgreSQL uses the room of deleted uploads again, but does not give it back to the disk. Plan for the largest uploads that wait at the same time.
- Every upload also passes through the write-ahead log, and so to a standby. Every backup holds every report.

**Prefer S3** when you have a bucket already, when uploads of hundreds of megabytes are usual, or when reports grow to many gigabytes: files are cheaper there, and database backups stay small.

### Move an installation there
`files-to-database` copies the files and the key ring of an installation that kept them in folders. Bring the database up to date with `migrate` first, stop the API and the worker, and run it with the settings and the login of the API:

```sh
dotnet /app/api/Cove.Api.dll files-to-database
```

It reads `Cove__EvidenceStore__DirectoryPath` and `Cove__Identity__SessionKeyRingPath`, keeps every reference and checks every file against the SHA-256 on record. It deletes nothing and can run again. When it ends with exit code 0, set `Cove__EvidenceStore__Kind` and `Cove__Identity__SessionKeyRing` to `Database` on every machine and start COVE. Exit code 65 means that a file is missing or damaged in the folder, or that the folder for the key ring holds no key or is not set, whatever the database holds already; `--accept-missing` goes on without it.

There is no way back into folders, and no command that copies from S3.

## Connection poolers
A pooler in *transaction* or *statement* mode (PgBouncer `pool_mode = transaction`, and most managed "transaction" endpoints) gives one session's connection to another in between. The site set by one request would then apply to another. **Never put COVE behind one.**

COVE pools connections itself, so it usually needs no pooler. If you must have one, use *session* mode, with `server_reset_query = DISCARD ALL`. Each API or worker process opens up to 100 connections; `Maximum Pool Size` in the connection string lowers that. Keep the sum under `max_connections`.

COVE refuses to start with `No Reset On Close` or `Multiplexing` in the connection string, for the same reason.

## TLS
Set `SSL Mode=VerifyFull` and name the certificate authority with `Root Certificate`. Weaker modes encrypt without checking who answers. On one host, inside the private network of the compose file, the demo uses no TLS.

## Backup
`pg_dump` as a superuser, or as a role with `BYPASSRLS`:

```sh
pg_dump --format=custom --file=cove.dump --dbname=cove
```

As `cove_migrator` the dump stops with an error, because the policies would hide rows. That is intended: a dump with missing rows must not look like a backup. Files in a folder or a bucket need their own copy, taken after the dump; files in the database are in it. The scripts that do both are described in [Backup and restore](backup-restore.md).

A dump does not contain roles. On a new server, create them first with the block above. After a restore, changes that people had open in a browser have to be read again: COVE uses the number of the transaction that last wrote a row as its version, and a restore writes every row anew.

## Upgrades of PostgreSQL
- **Minor versions** (18.x): replace the server or the image and start it again.
- **Major versions**: `pg_upgrade`, or dump and restore.
- **When the ICU library changes**, which also happens with a new base image, the sort order of text can change, and PostgreSQL warns: `collation "cove_ci" has version mismatch`. Stop COVE, then run as the owner of the database:

  ```sql
  REINDEX DATABASE cove;
  ALTER COLLATION public.cove_ci REFRESH VERSION;
  ```

## Good to know
- Times are stored in UTC, to the microsecond.
- Text is compared without regard to letter case; accents count.
- PostgreSQL text cannot hold the NUL character. COVE leaves it out. The digest of an uploaded file is that of the original.
- Finished jobs stay in the table `Outbox` for 7 days, jobs that were set aside for 90 days. The workers remove them; there is nothing to schedule.
- A job that was set aside can be put back with `requeue`; see [Growing queues](../runbooks/growing-queues.md).
- Autovacuum must stay on. It is by default.
