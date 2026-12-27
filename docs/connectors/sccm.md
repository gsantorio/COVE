# Configuration Manager inventory (`sccm.inventory-export`)

Reads `cove.sccm-inventory/1`: rows exported from approved Configuration Manager hardware inventory views, as JSON or CSV. Nothing connects to the site database.

**Verification: fixture only.** The layout is COVE's own, not a verified vendor format. No real site has been read, and the column mapping below has not been checked against a live site database.

## What the evidence means

Each row becomes a `softwareInstall` fact about an asset, in state `installed`. It shows an installation only. It never shows that a product runs, or which cryptography it uses, and every fact says so.

## File

`schema`, `exportedAt` (UTC, ending in `Z`), `collectedClasses` and `unavailableClasses` come first, then `items`. Schema: `contracts/schemas/cove.sccm-inventory-1.schema.json`. Example: `fixtures/sccm/west-inventory.json`.

A CSV file holds the items, with the same field names as columns. Set `Format` to `csv` (or content type `text/csv`) and pass the rest as manifest options, as in `fixtures/sccm/west-inventory.options.json`.

| Inventory class | Category |
|---|---|
| `v_GS_OPERATING_SYSTEM` | `operatingSystem` |
| `v_GS_INSTALLED_SOFTWARE` | `product` |
| `v_GS_COVE_CRYPTO_PROVIDER` | `cryptographicProvider`. Not a Configuration Manager default: a site must define this inventory extension itself |

| Field | Intended source | Goes to |
|---|---|---|
| `inventoryClass`, `resourceId`, `groupId` | View name, `ResourceID`, `GroupID` | Native key `{resourceId}/{inventoryClass}/{groupId}`; attributes `inventoryClass`, `deviceId` |
| `deviceName` | `v_R_System.Netbios_Name0` | Subject key |
| `productName`, `release` | `Caption0` and `Version0`, or `ProductName0` and `ProductVersion0` | Product and exact release. A range such as `17.x` rejects the row |
| `publisher`, `provider`, `edition`, `architecture`, `siteCode` | `Publisher0`, `Manufacturer0`, assigned site and similar | Attributes of the same name |
| `installDate` | `InstallDate0` | Attribute, as `yyyy-MM-dd`. Also accepts `yyyyMMdd`; any other text is withheld with a reason |
| `lastInventoryAt` | Last hardware scan of the device | Observation time, and an attribute in UTC with source precision. Needs a zone, so the export query must add one |

Select from the device list with a `LEFT JOIN` to each view. A device without data then gives a row with empty product fields, which COVE reports as a gap. A file must hold all rows of a device; a device split over two files is reported as incomplete.

`tools/export/sccm-inventory.sql` is such a query. The console offers it under Connections, Microsoft Configuration Manager. **It has not been run against a real site database.** Microsoft documents the views and their `ResourceID` join, and that `v_GS_WORKSTATION_STATUS` holds `LastHWScan`. It does not list the columns of `v_GS_INSTALLED_SOFTWARE`, so compare them with your site first. Set the time zone at the top of the file; COVE does not guess it.

## Unavailable inventory

Missing inventory is never read as "nothing installed". Each gap is a rejected row with code `inventory_class_unavailable`, so the import finishes as partial. COVE reports a gap when:

- the export lists a class in `unavailableClasses`, or in neither list;
- a class is listed as collected but no row has it;
- a device has no row, or only an empty one, for a class that was collected.

Gaps found for the whole file follow the last row, with a locator such as `inventoryClass:v_GS_INSTALLED_SOFTWARE/resourceId:16777212`. They do not count towards the expected number of records.

## Revisions

- The revision is a digest of the exported fields. Because `lastInventoryAt` is one of them, each new inventory of a device gives new revisions, and importing the same file again gives duplicates.
- An upgrade under the same `GroupID` is a new revision of the same fact.
- Leaving a row out of a later file does not delete it. Uninstalled software stays as an older fact with its last inventory time.
- `ResourceID` changes when a device is registered again. Its software then appears under new keys.

## Refusals

A field or column that names a secret refuses the whole file, and so does any other unknown CSV column. An unknown JSON row field, or a value that looks like a secret, rejects its row. Messages never repeat a value or an unknown field name.
