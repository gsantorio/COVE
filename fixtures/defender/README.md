# Microsoft Defender Vulnerability Management fixtures

Everything here is synthetic: devices, serial numbers and thumbprints are invented. The columns are the documented ones; no file came from a real tenant.

    python3 fixtures/defender/generate.py   # rewrites every file
    fixtures/defender/check.sh              # regenerates to a temporary directory and compares bytes

| File | Content |
|---|---|
| `software.csv`, `certificates.csv` | Results of the two hunting queries, saved as CSV UTF-8 |
| `software.json` | A response of the software inventory API |
| `certificates.json` | Records of the certificate inventory export, one on each line, one of them in a user's own store |
| `malformed/` | Other columns, bad rows, a private key |

Values that must never be kept are `PLANTED-PLANTED-nn`.
