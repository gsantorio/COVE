# Tenable fixtures

Everything here is synthetic. **No file came from a real Nessus scanner or Security Center**, so passing these fixtures is not live verification. Names use `example.test`, addresses use RFC 5737 ranges.

    python3 fixtures/tenable/generate.py   # rewrites every generated file
    fixtures/tenable/check.sh              # regenerates to a temporary directory and compares bytes

Python 3.10 or later, standard library only. Edit the generator, never the output. `expected.json` lists the outcome of every file under the default limits.

## `payroll/`: scan `west-weekly-tls`, started 2026-12-01T03:00:00Z

| Target | Content |
|---|---|
| `payroll.example.test` (198.51.100.20) port 443 | 277653 offering `X25519MLKEM768`, `X25519` and `secp256r1`; a 277652 inventory that names its attachment; 56984 |
| `timekeeping.example.test` (198.51.100.31) port 443 | 277653 with the same groups |
| `hr-portal.example.test` (198.51.100.41) port 443 | 277650, the negative result |
| `benefits-west.example.test` (198.51.100.51) | **Not in the scan.** It is untested, which is not a negative result |

- `west-weekly-tls.nessus` holds two more items from plugin 19506, which is not on the allowlist.
- `payroll-443.cipher-inventory.json` is the attachment, as a separate upload. Its manifest options are `attachmentOptions` in `expected.json`.
- `west-weekly-tls.missing-attachment.nessus` is the Payroll host only, with a 277652 result that mentions no attachment.

## `security-center/`

Answers for the test stub: the same four results as `cumulative`, one earlier Payroll negative as `patched`, and three scan results. One belongs to another repository.

## `malformed/`

Truncated XML, DTD with an external entity, wrong root, unsupported version, oversize string, bad port, missing field, duplicate item, non-UTF-8 declaration, late correction, interrupted transfer (complete XML with fewer rows than its manifest states), and attachments that are truncated, unknown, for another target or partly unusable. The value `PLANTED-PROHIBITED-VALUE` sits in `Policy`, in unread elements and in unlisted fields. It must never appear in output.

## Departures from real exports

- `plugin_output` for 277650 and 277653 is COVE's own `synthetic-1` text. Its first line is a marker no real scanner prints.
- The attachment JSON is COVE's own `synthetic-1` layout, not Tenable's.
- The empty `<attachment name="..."/>` element, and the `id` and `name` object in the Security Center `attachment` field, are guesses.
- 277652 is reported on port 443 to fit the scenario. A real inventory may be host-level (port 0).
- All hosts start at the scan start. Real hosts start at different times.
- Real exports have many more host properties, elements and plugins.
- `lastSeen` lies inside the scan's start and finish times. Whether that always holds is not verified.
