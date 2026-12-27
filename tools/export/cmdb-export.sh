#!/usr/bin/env bash
# Writes a ServiceNow CMDB snapshot in COVE's layout (cove.cmdb-snapshot/1). It only reads.
# STATUS: UNTESTED against a real ServiceNow instance.
#
#   bash cmdb-export.sh example.service-now.com cove_reader > cmdb.json
#
# Needs curl and jq. The account needs read access to the tables below; the password is asked for and not stored.
# The snapshot says "complete": false, so COVE never takes a missing record as removed.
set -euo pipefail
instance=${1:?instance name, such as example.service-now.com} user=${2:?read-only account}
read -rsp "Password for $user: " password </dev/tty; echo >&2
export LC_ALL=C.UTF-8
page=1000

# COVE's name for the table = the ServiceNow table it is read from. Remove a line your instance does not have.
tables='
cmdb_ci_business_app=cmdb_ci_business_app
cmdb_ci_service=cmdb_ci_service
cmdb_ci=cmdb_ci_computer
cmdb_ci=cmdb_ci_lb
cmdb_sam_sw_install=cmdb_sam_sw_install
cmdb_rel_ci=cmdb_rel_ci
'
fields=sys_id,name,sys_class_name,used_for,install_status,business_criticality,busines_criticality,owned_by,support_group
fields+=,fqdn,ip_address,os,location,installed_on,display_name,version,publisher,parent,child,type,sys_updated_on,sys_mod_count
# COVE's own optional columns, if your instance has them. ServiceNow leaves out a name it does not know.
fields+=,u_business_app,u_high_value,u_data_sensitivity_end_date,u_client_group

# A reference keeps its id and its name. A choice keeps the words people see. Every other field keeps the stored value,
# which is UTC for times. Empty fields are left out.
shape='.result[] | with_entries(select(.value.value != "" and .value.value != null) |
  if .key | IN("owned_by", "support_group", "installed_on", "parent", "child", "type", "location", "u_business_app") then .
  elif .key | IN("install_status", "used_for", "business_criticality", "busines_criticality") then .value = .value.display_value
  else .value = .value.value end)'

for pair in $tables; do
  offset=0
  while :; do
    # The password goes to curl on its standard input, so it never appears in the list of running programs.
    answer=$(printf 'user = "%s:%s"\n' "$user" "$(sed 's/["\\]/\\&/g' <<<"$password")" | curl -fsS -K - -H 'Accept: application/json' \
      "https://$instance/api/now/table/${pair#*=}?sysparm_query=ORDERBYsys_id&sysparm_display_value=all&sysparm_exclude_reference_link=true&sysparm_limit=$page&sysparm_offset=$offset&sysparm_fields=$fields")
    [ "$(jq '.result | length' <<<"$answer")" -gt 0 ] || break
    jq -c --arg table "${pair%%=*}" "{table: \$table, row: ($shape)}" <<<"$answer"
    offset=$((offset + page))
  done
done | jq -n --arg instance "$instance" --arg at "$(date -u +%Y-%m-%dT%H:%M:%SZ)" '
  reduce inputs as $line ({schema: "cove.cmdb-snapshot/1", instance: $instance, exportedAt: $at, complete: false, tables: {}};
    .tables[$line.table] += [$line.row])'
