# osquery fixtures

Everything here is synthetic: machines, serial numbers and fingerprints are invented. The shape is that of osquery 5.16.0.

    python3 fixtures/osquery/generate.py   # rewrites every file
    fixtures/osquery/check.sh              # regenerates to a temporary directory and compares bytes

| File | Content |
|---|---|
| `linux.json` | Two answers of `osqueryi --json`: the software of a Red Hat machine with two Java versions, and its certificate |
| `windows.json` | A Windows Server 2019 with two OpenSSL versions, an authority, a user's own certificate and a name with an e-mail address |
| `results.jsonl` | Lines of an `osqueryd` log: snapshots a day apart, an upgrade, a removal, and tables that are not read |
| `malformed/` | Rows without machine, time or fingerprint; a private key; other tables only; a file cut short |

Values that must never be kept are `PLANTED-PLANTED-nn`.
