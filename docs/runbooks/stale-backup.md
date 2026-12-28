# Stale backup

**Alert:** `CoveBackupStale`

## What it means
The marker `.cove-last-backup.json` in the evidence store root is older than 26 hours, missing, or not usable. With files in
the database (`Cove__EvidenceStore__Kind=Database`) the time is `LastBackupAt` in the table `InstanceState` instead. The database
and the evidence store could not be restored to a recent point. The threshold assumes one backup a day.

The alert also fires when no COVE process is scraped, or before the first backup of a new installation.

## Confirm
1. Does any process export `cove_backup_age_seconds`? If all COVE metrics are missing, repair the scrape first.
2. Read the marker. `completedAt` must be UTC, end in `Z`, and not lie in the future.
3. Read the log and exit status of the last backup job. Is there a backup without a marker, or a marker without a backup?

## Safe actions
- Repair the cause (target full, credential expired, job not scheduled) and run the backup by the procedure in
  `docs/operations/backup-restore.md`.
- Test the result with `make restore-test`. A recent marker says that a backup finished, not that it can be restored.
- Postpone upgrades, migrations and checkpoint resets until a good backup exists.

## Do not
- Do not write or edit the marker by hand.
- Do not back up only the database or only the evidence store: they must share one cutoff.
- Do not delete old backups to make room before the new one has been checked.
- Do not store the recovery keys with the backup.

## Replay
A backup is not a COVE job and has no job ID; run it again. After a **restore**, work accepted since the cutoff is missing: pull
sources continue from the restored checkpoint with `POST /connectors/{sourceId}/runs`, and files must be sent again. See
[Replay](README.md#replay).

## Done when
`cove_backup_age_seconds` is small and the new backup has passed a restore test.
