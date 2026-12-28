# Microsoft Defender Vulnerability Management (`defender.vulnerability-export`)

Reads the software and certificate inventory of Defender Vulnerability Management: an advanced hunting result saved as CSV, or the JSON of the export APIs. Nothing connects to Defender; a person uploads the file.

**Verification: samples only.** The columns are those Microsoft documents. No file of a real tenant was read, and **the two queries have not been run against one**. Compare the software names in your result with the ones the query looks for.

## What the evidence means

Everything is in state `installed`: on the device, or in its certificate store. Neither shows that anything uses it.

## File

No form of the export says when it was made, so the person states it: option `exportedAt`, a UTC time ending in `Z`. A file without it is refused.

| Form | Rows |
|---|---|
| CSV | One row for each software or certificate, with the column names below. Letter case does not matter |
| JSON | Responses with the rows under `value`, one or more after each other, or one record on each line, as in the files of the export |

| Column | In the JSON examples | Goes to |
|---|---|---|
| `DeviceName` | `deviceName` | Machine, required |
| `OSPlatform`, `OSVersion`, `OSDistribution` | `osPlatform` | Deployment of the operating system. `WindowsServer2019` becomes "Windows Server 2019" |
| `SoftwareName`, `SoftwareVersion` | `softwareName`, `softwareVersion` | Deployment, for products of [the catalog](../operations/what-it-takes.md#the-catalog), nginx, Apache HTTP Server and HAProxy |
| `Thumbprint` | `thumbprint` | Installed certificate, by its SHA-1 fingerprint |
| `SerialNumber`, `SignatureAlgorithm`, `KeySize`, `IssueDate`, `ExpirationDate`, `SubjectType` | `serialNumber`, `signatureAlgorithm`, `keyLength`, `notBefore`, `notAfter`, `subjectType` | The certificate's details |

- `IssuedTo` and `IssuedBy` are not read, because Microsoft does not document what is inside them. The certificate shows by its serial number.
- Defender names the method of the issuer's signature and not the method of the certificate's own key. The key's method therefore stays "not known".
- A date without a time zone, a key size of 0 and the year 1 count as "not stated".
- Excel can shorten a long serial number to a form such as `1.23E+40`. COVE refuses a thumbprint in that form and drops a serial number in it.

When a device has several versions of one product, the lowest is on record and the others are named beside it. Software that is gone is not removed: COVE does not take silence for absence.

## How to get this file

The console offers both queries under Connections, Microsoft Defender. Run one in Advanced hunting and select Export. The result is an Excel workbook; save it as "CSV UTF-8".

Certificates come from Windows devices only, and need the Defender Vulnerability Management add-on or standalone plan.

## Certificates

They are handled as [those of osquery](osquery.md#certificates). Because the file carries no issuer name that COVE reads, serial number and end date alone recognize a certificate of the list. When two certificates of the list fit, neither is chosen.

## What is never kept

Disk and registry paths, device groups, device numbers, vendor names, and every column not named above. A certificate whose path is not under `LocalMachine` is left out, and so are authorities. Other software is counted and not named. A file with a private key anywhere is refused whole.

## Matching

The device is matched by the same rules as every other source. Defender gives no address here, so the full host name decides. A short name alone goes to a person to decide.

## Sources, read 2026-12-27

- [DeviceTvmSoftwareInventory](https://learn.microsoft.com/en-us/defender-xdr/advanced-hunting-devicetvmsoftwareinventory-table), [DeviceTvmCertificateInfo](https://learn.microsoft.com/en-us/defender-xdr/advanced-hunting-devicetvmcertificateinfo-table) (marked as a preview), [DeviceInfo](https://learn.microsoft.com/en-us/defender-xdr/advanced-hunting-deviceinfo-table)
- [Exporting a hunting result](https://learn.microsoft.com/en-us/defender-xdr/advanced-hunting-query-results)
- [Software inventory API](https://learn.microsoft.com/en-us/defender-endpoint/api/get-assessment-software-inventory), [certificate inventory API](https://learn.microsoft.com/en-us/defender-endpoint/api/export-certificate-inventory-assessment)
- [Certificate inventory](https://learn.microsoft.com/en-us/defender-vulnerability-management/tvm-certificate-inventory)
