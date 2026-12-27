# CycloneDX fixtures

Everything here is synthetic. Products, suppliers, digests and certificates are invented, and names use `example.test`. No file came from a real build tool, so passing these fixtures does not show that COVE reads the output of any particular tool.

    python3 fixtures/cyclonedx/generate.py             # rewrites every file
    python3 fixtures/cyclonedx/generate.py --out DIR   # writes the same files elsewhere, for comparison

Python 3.10 or later, standard library only. Edit the generator, never the output.

| File | Content |
|---|---|
| `payroll-client-1.6.cdx.json` | CBOM of "Payroll Client" 4.2.0 by "Example Payroll Software": 14 components and 5 dependency entries. The Payroll scenario never observes `examplecrypt` 3.1.0 or its algorithms in use. `example-entropy` is referenced but not defined |
| `payroll-client-1.7.cdx.json` | The same product with 1.7 fields: algorithm family, elliptic curve, TLS groups, certificate serial number, fingerprint and state |
| `duplicate.cdx.json` | The 1.6 document with other white space. Keys and digests must be the same |
| `late-correction.cdx.json` | The 1.6 document as version 2, with `examplejson` corrected to 2.4.2 |
| `image-scan-1.6.cdx.json`, `image-scan-1.7.cdx.json` | The list a scanner of container images and folders writes, in the shape of the CBOMkit tools: no described product, random references, every place in a file, a public key with its (made-up) value, certificates that name their key and signature by reference, and dependencies between assets |
| `malformed/duplicate-bom-ref`, `unsupported-spec-*`, `wrong-bom-format`, `schema-invalid`, `excessive-nesting`, `interrupted-truncated` | Refused as a whole |
| `malformed/embedded-secret` | Planted values (`PLANTED-PLANTED-nn`) in every kind of field that must be refused or dropped |
| `malformed/dependency-cycle`, `external-references`, `no-identity` | Valid documents that a careless importer would mishandle |
| `malformed/oversize` | A root and 200 libraries, imported with lowered limits |
