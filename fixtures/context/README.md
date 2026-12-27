# Context file fixtures

Everything here is synthetic. The supplier, reference, certificate and fingerprints are invented, and names use `example.test`.

    python3 fixtures/context/generate.py             # rewrites every file
    python3 fixtures/context/generate.py --out DIR   # writes the same files elsewhere, for comparison

Python 3.10 or later, standard library only. Edit the generator, never the output.

| File | Content |
|---|---|
| `payroll-context-west.json` | One planned upgrade of Payroll Client 4.2.0 to 5.0.0 by 2027-03-31 (`SUP-EX-0001`), and one issued RSA-2048 certificate for `payroll.example.test`. No flow in the Payroll scenario carries this fingerprint, so the certificate has no observed binding |
| `late-correction.json` | The same file two weeks later, with the committed date moved to 2027-06-30 |
| `malformed/pem-body`, `private-key-field` | Rows refused for material fields or encoded content. Planted values are `PLANTED-PLANTED-nn` |
| `malformed/prohibited-document-field`, `incompatible-version`, `interrupted-truncated` | Refused as a whole |
| `malformed/bad-date`, `missing-field`, `unlisted-field` | Bad rows next to a good row that must survive |
| `malformed/duplicate` | Each row twice. Keys and digests must be the same |
