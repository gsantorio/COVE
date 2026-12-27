# Tenable Nessus and Security Center

| Kind | Input | Adapter |
|---|---|---|
| `tenable.nessus-xml` | `NessusClientData_v2` export | `NessusXmlAdapter` (file) |
| `tenable.cipher-inventory-attachment` | Plugin 277652 attachment, uploaded by hand | `CipherInventoryAttachmentAdapter` (file) |
| `tenable.security-center` | Security Center REST API | `SecurityCenterAdapter` (pull) |

**Verification: fixture only.** No live Security Center, no real Nessus export and no real 277652 attachment was available. See [Unverified](#unverified).

COVE reads existing results. It never launches, changes or deletes a scan.

## What a result means

| Plugin | Result kind | Evidence state | Means | Does not mean |
|---|---|---|---|---|
| 277653 Remote Services Using Post-Quantum Ciphers | `pqcOffered` | `offered` | The scanner reported that the service offered post-quantum options | That any client negotiated them, or that production uses them |
| 277650 Remote Services Not Using Post-Quantum Ciphers | `pqcNotOffered` | `tested` | The scanner saw no such offer on this service, path and time | That the service lacks support elsewhere, or at another time |
| 277652 Target Cipher Inventory | `cipherInventory` | `tested` | An inventory exists. Its content is in an attachment | That COVE has the attachment |
| Other allowlisted plugins | `other` | `tested` | Plugin ID, severity and target only | Anything about algorithms |

The kind and state come from the plugin ID alone, never from the output text. A host that is missing from a scan produces no record: it is untested, not negative.

## Plugin allowlist `cove.tenable-plugins/1`

277650, 277652, 277653, and as `other`: 10863 (SSL Certificate Information), 21643 (SSL Cipher Suites Supported), 56984 (SSL / TLS Versions Supported), 57041 (SSL Perfect Forward Secrecy Cipher Suites Supported), 104743, 136318 and 138330 (TLS 1.0, 1.2 and 1.3 Protocol Detection). Every other plugin is skipped. Skipped items are not rejections; `NessusReadCounts.SkippedPlugins` counts them. To change the list, raise the version in `TenablePlugins.cs`, add a test and update this section.

## Scan and record identity

1. **Scan ID** is `{scan name}@{scan start, UTC}`, for example `west-weekly-tls@2026-12-01T03:00:00Z`.
   - Nessus file: `Report/@name` and the earliest host start in the file. The export has no scan-level start outside `Policy`, which COVE does not read.
   - Security Center: `name` and `startTime` of the scan result.
   - The manifest option `scanId` overrides the rule.
2. **Native key** is `scanId/host/port/protocol/pluginId`. The host is the lower-case DNS name, or the address when there is no name. `/` and `%` in the scan ID are escaped.
3. An attachment has the key of its scan result plus `/attachment`.
4. The revision is the content digest.

**Supply `scanId` when one scan reaches COVE by both routes.** The rule gives the same ID only if both routes report the same name and the first host started in the same second as the scan. That holds in the fixtures. A real scan can start its first host later. A partial export can also lack the earliest host.

A file whose rows need a derived ID, but which has no usable name or no zoned start, is refused with `missing_field`. While an ID is being derived, mapped rows are held until the end of the file. With `scanId` they stream.

Security Center does not state the scan of a cumulative or mitigated result. COVE uses the only scan result of the same repository that was running at `lastSeen`. With no candidate, two candidates or no access, the scan ID becomes `security-center:repository-{id}@{lastSeen}` and the reason is recorded.

`ObservedAt` is the host's scan start (file) or `lastSeen` (Security Center), never the ingest time. Scanner-local text such as `Tue Dec  1 03:00:00 2026` has no zone, so it is not used. The epoch properties are.

## Nessus XML

- Document type definitions are prohibited, nothing external is resolved, and only UTF-8 is accepted. Depth, size, rows and text length are bounded.
- `Policy` can hold scan credentials. Its content is never looked at, stored or repeated. The same goes for every element not listed here.

| Read | Used for |
|---|---|
| `Report/@name`, `ReportHost/@name` | Scan name; host when properties are absent |
| `host-ip`, `host-fqdn`, `HOST_START`, `HOST_END` and their `_TIMESTAMP` forms | Target, times |
| `port`, `svc_name`, `protocol`, `severity`, `pluginID`, `pluginName` | Same fields |
| `pluginFamily` | Length check only; there is no field for it |
| `script_version`, `plugin_modification_date` | Plugin version, test context |
| `plugin_output` | 277650 and 277653 only, up to 65,536 characters by default. The text is parsed, not stored |
| `attachment/@name` | 277652 only |

For 277652, `AttachmentPresent` is null when the export mentions no attachment, false when it names one without content, and true when content is there. The content is not read; upload the attachment separately.

## Attachment upload

The Connections page does not offer this way, because no real attachment can be read yet. The route stays for the synthetic layout and its tests.

Manifest options: `scanId`, `port` (0 for a host-level result) and `targetHostname` or `targetAddress` are required. `transport` (default `tcp`), `pluginVersion` and `observedAt` are optional. Give the same host form as the scan result, so that the keys match. A document without the association is refused.

The first property, `layout`, selects the parser. An unknown layout gives one record with `FormatStatus = pending`, no items and a reason.

## Security Center

    {
      "baseUrl": "https://sc.example.test",
      "repositoryIds": [7],
      "accessKeyRef": "west-sc-access",
      "secretKeyRef": "west-sc-secret",
      "overlapHours": 48
    }

- The two `Ref` settings are names of stored credentials. A value that looks like a key is refused. Keys travel only in the `x-apikey` header.
- HTTPS is required. Certificates are always validated and redirects are not followed. For a private CA, install it on the host.
- **Minimum privileges:** a dedicated account, API keys enabled, read access to the listed repositories and their scan results. No right to scan, or to manage credentials, policies, repositories or users.

**Reading.** Each repository is read twice with `POST /rest/analysis`: `cumulative` (`State = current`) and `patched` (`State = mitigated`). Accepted risks are included.

- The first call of a run returns no rows and `More = true`. It only fixes the time window in the checkpoint, so every page with rows can be replayed.
- The next window starts `overlapHours` before the end of the last complete one. The API filters by whole days, so COVE asks for more and drops current results outside the window.
- If the record count changes while paging, the pass is read again, at most three times. After that the run ends with `WindowComplete = false` and the watermark stays.
- A scan imported later than the overlap is found only by full reconciliation. Schedule one regularly.
- A changed URL, repository list or allowlist starts from the beginning.
- `RevisionOrder` is `lastSeen` in microseconds. Mitigation orders after the sighting it closes, and a received attachment after its absence.

**Attachments.** COVE tries `/rest/scanResult/{id}/attachment/{attachmentID}`, then `/rest/repository/{id}/attachment/{attachmentID}`. Any failure is recorded as a gap on the scan result and does not fail the page. A later run retries only while the result is inside the overlap.

**Connection test.** It queries every repository and reports `attachmentCollection`: `available`, `unavailable`, `noAttachmentReference` or `noInventoryResults`.

## Unverified

Checked against Tenable's public documentation on 2026-12-22, never against a live system:

| Item | State |
|---|---|
| `x-apikey: accesskey=...; secretkey=...;` | Documented |
| Analysis request: `type`, `sourceType`, `sortField`, `sortDir`, `query.tool = vulndetails`, `query.startOffset`, `query.endOffset` | Documented. Sorting by `lastSeen` is assumed to be allowed |
| Filters `repository`, `pluginID`, `acceptRiskStatus`, `lastSeen`, `lastMitigated` with `0:N` or `0:all` | Documented |
| Response: `totalRecords`, `results[]` with `pluginID`, `pluginName`, `pluginModDate`, `pluginText`, `severity.name`, `ip`, `dnsName`, `hostUUID`, `port`, `protocol`, `lastSeen`, `repository.id`, `repository.name`, `attachment`; `error_code` | In a documented example. `patched` results are assumed to look the same |
| `attachment` when it is not empty | **Unknown.** COVE accepts a numeric ID, or one object with `id` and optional `name` |
| Scan results: `id`, `name`, `repository`, `startTime`, `finishTime`, the `usable` and `manageable` lists, and the time range on creation time | Documented |
| `lastSeen` lies between a scan's `startTime` and `finishTime` | **Assumed** |
| Both attachment routes | Documented. Content type, size and encoding are unknown |
| API keys are 16 to 128 letters and digits | Assumed. The documentation says 64 characters for both together |
| `NessusClientData_v2` names, including the `_TIMESTAMP` properties and `script_version` | From general knowledge, not from a sample |
| An `attachment` element in the export | **Assumed** |
| Layout of `plugin_output` for 277650 and 277653 | **Unknown.** Real output gives no group names today |
| JSON layout of the 277652 attachment | **Unknown.** Real attachments stay pending today |

## Moving a parser from synthetic to verified

1. Get a sample from the installed plugin version with the owner's approval. Replace names, addresses, certificates and identifiers. Record the plugin and scanner version.
2. For `plugin_output`, derive: the start of the group list, separators, exact spelling of names, how several protocols or ports are shown, wrapping, and what 277650 prints. For the attachment, derive: a reliable marker of the layout and version, the item list, which field means which function, identifiers, protocol versions, and host-level or per-port scope.
3. Add a class that implements `IPluginOutputLayout` or `ICipherInventoryLayout`, with a new name and `FormatStatus = "verified"`. It must refuse text it does not fully recognize. `CipherInventoryReader` selects by a leading `layout` property, which a real attachment may not have, so that selection will need to change.
4. Keep `synthetic-1` for the fixtures. Add the sanitized sample as a fixture, with expected values checked by hand.
5. Raise the adapter version, update this page and import the affected files again.
