# Configuration Manager inventory fixtures

Everything here is synthetic. Resource IDs, the site code and the crypto module are invented. The layout is COVE's own `cove.sccm-inventory/1`, not a verified vendor format, and no file came from a real site.

    python3 fixtures/sccm/generate.py   # rewrites every file
    fixtures/sccm/check.sh              # regenerates to a temporary directory and compares bytes

| File | Content |
|---|---|
| `west-inventory.json`, `.csv` | `ws-011` to `ws-020` with the Java releases of the Payroll scenario. `ws-020` has no software inventory, and the crypto provider class was not collected. `west-inventory.options.json` holds the manifest options for the CSV |
| `west-crypto-provider.json` | One device with all three inventory classes and no gap |
| `west-upgraded-later.json` | `ws-017` two weeks later, with OpenJDK 21.0.5 instead of 17.0.9 |
| `unavailable/class-without-rows.json` | Software is listed as collected but has no row, and the crypto provider class is not mentioned |
| `unavailable/device-without-software.json` | `ws-012` has an operating system row but no software row |
| `malformed/secret-*` | A secret-looking field refuses the file; a secret-looking value refuses its row. Planted values are `PLANTED-PLANTED-nn` |
| `malformed/bad-rows`, `incompatible-version`, `interrupted-truncated` | Bad rows next to good ones, and files refused as a whole |
