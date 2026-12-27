# Docker Compose: upgrade, go back, and size

This guide is for the `compose.yaml` at the top of the source repository, which runs the demo and the lab. It cannot run in Production: it has the demo sign-in. For real use, install the offline package on one machine ([Installing COVE without internet](offline-install.md); its installer does the update for you) or use [Kubernetes](kubernetes.md). The steps to go back, and the notes on size, hold for an installed package too: run the same commands from the installation folder.

**From 0.2.0 to 0.3.0** the database update keeps everything. An installed package: see [Coming from 0.2.0](offline-install.md#coming-from-020).

**From 0.1.0 there is no upgrade.** 0.1.0 kept its data in SQL Server; later versions use PostgreSQL and start empty. See [Coming from 0.1.0](offline-install.md#coming-from-010).

The steps below were written from the files in this repository. They have not been rehearsed. The update of an installed package is tested by `tests/install/update.sh`.

## Upgrade

1. **Make a backup** and check that it ended with `backup: ok`. See [Backup and restore](backup-restore.md).
2. **Keep the old version.** Note the commit and give the image a second name:
   ```bash
   git rev-parse HEAD
   docker tag cove/app:dev cove/app:before-upgrade
   ```
3. **Get the new version** (`git pull`) and read what changed. Look for a "contract" step: after it, the old version no longer works with the database.
4. **Start it:**
   ```bash
   tools/compose.sh up -d --build
   ```
   The `migrate` container updates the database first. The API and the worker start after it has succeeded.
5. **Check:**
   ```bash
   tools/compose.sh ps -a
   curl -fsS http://127.0.0.1:8080/health/ready
   ```
   `migrate` and `seed` should say `Exited (0)`. If `migrate` failed, read `tools/compose.sh logs migrate`.

The console does not answer for a short time. How long was not measured. The data stays in the volumes `cove-db`, `cove-evidence` and `cove-keys`. Never add `-v` to `down`: it deletes them.

## Go back

If the upgrade had no contract step, the old version works with the newer database:

```bash
git checkout COMMIT-FROM-STEP-2
docker tag cove/app:before-upgrade cove/app:dev
tools/compose.sh up -d --no-build
```

**From 0.3.0 back to 0.2.0, restore a backup.** 0.2.0 does not know the accounts and providers of 0.3.0, and was run on the newer database only with sample data, on a test cluster. For an installed package: remove 0.3.0 with `./cove uninstall --delete-data`, install 0.2.0 again with its own package, and restore the backup you took with 0.2.0. Its installer does not run over a newer folder.

Nothing changes the database back. If there was a contract step, or the data is damaged, restore the backup from step 1. Everything entered after that backup is lost.

## A newer PostgreSQL

A package may bring a newer image of the same PostgreSQL version (18.7 to 18.8, for example). That needs nothing from you. A new major version (18 to 19) cannot read the old files: the notes of that release will say what to do. Never change the image by hand.

## Size

| | What the repository supports |
|---|---|
| Smallest host | See [Installing COVE without internet](offline-install.md#before-you-start). The database container may use at most 1 GiB of memory; `COVE_DB_MEMORY` in `.env` changes that |
| Kubernetes requests and limits | Starting points in the chart's `values.yaml`. **Not measured** under load |
| Number of systems, connections or users per host | **Not measured** |
| Disk growth per day | **Not measured.** It depends on how many connections your sensors report |
| Time for a backup or an upgrade with much data | **Not measured** |

Start with your real sensors on a small range, watch disk and memory for a week, and size from that.
