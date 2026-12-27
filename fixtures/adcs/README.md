# AD CS export fixtures

Everything here is synthetic. The authority, names, serial numbers and fingerprints are invented. The layout is COVE's own `cove.adcs-export/1`, not a verified vendor format, and no file came from a real certification authority.

    python3 fixtures/adcs/generate.py   # rewrites every file
    fixtures/adcs/check.sh              # regenerates to a temporary directory and compares bytes

| File | Content |
|---|---|
| `west-issuing-ca.json` | Three issued certificates and one stated binding. Request 1041 has the fingerprint that the Payroll flows present; 1042 and 1043 have no binding and must be kept |
| `west-certificates.csv`, `west-bindings.csv` | The same rows. The matching `*.options.json` holds the manifest options of the upload |
| `west-issuing-ca.revoked-later.json` | A week later, request 1043 is revoked |
| `malformed/private-key-*`, `request-body-field` | The whole file is refused. Planted values are `PLANTED-PLANTED-nn` |
| `malformed/unlisted-column.csv`, `incompatible-version`, `interrupted-truncated` | The whole file is refused |
| `malformed/secret-value`, `bad-rows` | Bad rows next to a good row that must survive |
