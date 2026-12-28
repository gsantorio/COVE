# Full disks

**Alerts:** `CoveEvidenceVolumeFull` (under 15 % free), `CoveEvidenceVolumeCritical` (under 5 %)

## What it means
The volume holding the evidence store is filling up. When it is full, uploads and reports fail. It holds `transient/`
(files waiting for processing) and `reports/` (finished reports).

With an S3 evidence store there is no volume to measure and these alerts never fire: watch the store's own capacity.
With files in the database (`Cove__EvidenceStore__Kind=Database`) they never fire either: uploads and reports fill the disk of PostgreSQL.

COVE does **not** measure the disk of PostgreSQL. Watch it with its own exporter. When it is full, PostgreSQL stops, and everything
in COVE stops with it, the job queue included.

## Confirm
1. `cove_evidence_store_bytes{area="staged"}` and `{area="reports"}`: which one grows?
2. On the volume: `df -h` and `du -sh transient reports`. If `du` is much larger than the metric, there are files the
   database does not know, or something else uses the volume.
3. Staged files grow when imports are not processed ([Growing queues](growing-queues.md)), and with previews nobody commits:
   the bytes of a finished preview are kept until it is committed.

## Safe actions
- Enlarge the volume. This is the only step that is always safe.
- Pause the source that sends the large files.
- Commit previews that are wanted.
- Move backups elsewhere if they share the volume.

COVE does not yet remove old reports or abandoned previews. If space must be freed that way, it is a retention decision for the
data owner, not for operations; check legal holds and take a backup first.

## Do not
- Do not delete files in `transient/`. The import that needs one fails.
- Do not delete files in `reports/` by hand. The report then answers `410 report_file_missing` and its evidence is gone.
- Do not delete anything in the data folder of PostgreSQL by hand, above all not in `pg_wal`. The database is lost then. Enlarge the
  disk. If `pg_wal` is what grows, look for a replication slot nobody reads (`pg_replication_slots`) or an archive command that fails.

## Replay
Uploads refused for lack of space created no job: send them again. Jobs that failed with `delivery_exhausted` are put
back in the queue with `requeue`: see [Growing queues](growing-queues.md#replay). Other failed jobs are requested again: see [Replay](README.md#replay).

## Done when
More than 15 % is free, and you know what filled the volume.
