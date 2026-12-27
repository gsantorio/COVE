# CMDB snapshot (`cmdb.snapshot`)

Reads `cove.cmdb-snapshot/1`, a COVE-owned envelope around ServiceNow-native rows. JSON carries all tables in one document; CSV carries one table per file.

**Verification: fixture only.** The format is COVE's own. No ServiceNow instance has been read; live verification is pending.

## Privileges

Read-only export of the tables below. The exporting account's ACLs must cover the whole declared scope. If they do not, the export must state `"complete": false`.

## Export from ServiceNow

`tools/export/cmdb-export.sh` writes this file through the ServiceNow Table API. The console offers it under Connections, ServiceNow CMDB. It only reads, asks for the password, and always states `"complete": false`. **It has not been run against a real instance.** The shape it writes is tested with `fixtures/cmdb/table-api-export.json`.

It reads `cmdb_ci_computer` and `cmdb_ci_lb` into the table `cmdb_ci`. It does not write `service_segments`, which is an owner template.

## JSON envelope

`schema`, `instance`, `exportedAt`, `complete` and the optional `site` must all come before `tables`, so that rows can be streamed. Schema: `contracts/schemas/cove.cmdb-snapshot-1.schema.json`. A table the schema does not define is refused rather than skipped.

| Table | COVE record | Main fields |
|---|---|---|
| `cmdb_ci_business_app` | system | `name`, `sys_class_name`, `used_for`, `install_status`, `business_criticality`, `u_high_value`, `u_data_sensitivity_end_date`, `owned_by`, `support_group` |
| `cmdb_ci_service` | service | `name`, `u_business_app`, `used_for`, `install_status`, `business_criticality` (or native `busines_criticality`), `owned_by`, `support_group` |
| `cmdb_ci` | asset | `name`, `sys_class_name`, `fqdn`, `ip_address`, `os`, `u_client_group`, `u_business_app`, `u_endpoints` |
| `cmdb_sam_sw_install` | deployment, state `installed` | `installed_on`, `display_name`, `version`, `publisher`, `u_process_names`, `u_artifact_sha256` (optional SHA-256 of the installed artifact; lets a BOM be matched to the deployed release) |
| `cmdb_rel_ci` | relationship | `parent`, `child`, `type` |
| `service_segments` | service segment | `service`, `sequence`, `name`, one of `initiator_ci` or `initiator_client_group`, `target_ci`, `target_hostname`, `target_port`, `target_transport`, `target_protocol`, responsibilities |

`u_` columns are COVE conventions, not ServiceNow defaults. `service_segments` is an owner template, not a ServiceNow table.

- **References** are a `sys_id`, or `{"value": sys_id, "display_value": name}`.
- **Identity** is the `sys_id`. A segment's key is `{service sys_id}/segment/{sequence}`, so renumbering a segment creates a new one.
- **Revision** is `sys_mod_count`. Without it, the revision is the digest of the mapped fields.
- **Observation time** is `sys_updated_on`, in UTC as `yyyy-MM-dd HH:mm:ss`, or ISO 8601 with a zone. A time without a stated zone in ISO form is rejected.
- **Site** is only reported: `u_site`, then the envelope `site`, then the location name. The pipeline compares it with the registered source.
- **Asset class**: computer classes become `workstation`, server classes `server`, `u_cmdb_ci_gateway` `gateway`, load balancer classes `loadBalancer`, `cmdb_ci_db_*` `database`. Anything else is `other`, with a reason.
- An installed product never implies that it was used.

## CSV

Set `Format` to `csv` (or content type `text/csv`) and pass manifest options `{"table": "...", "mapping": "cove.cmdb-csv/1", "site": "..."}`. Columns are listed in `contracts/csv/cove.cmdb-csv-1.mapping.json`. Files are UTF-8, RFC 4180, with a header row. Lists use semicolons; endpoints are written `host:port/transport/protocol`.

## Complete snapshots

Deletion semantics are `fullSnapshotTombstone`, but the adapter itself never retires anything.

- A manifest that declares a complete snapshot is refused when the JSON export says `"complete": false`.
- CSV has no completeness statement. A CSV snapshot covers its one table only.
- An export older than the last complete one retires nothing, and the import says so. `exportedAt` decides. A CSV file states no such time, so it is older when it holds an earlier state of a record than an import before it did. A CSV file in which no record changed since cannot be recognized as older.
- If any row was rejected, its record is missing from the output. The pipeline must not read that as a deletion.
