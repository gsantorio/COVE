#!/usr/bin/env bash
# Loads the made-up Payroll sample into a running COVE through the normal pipeline (API -> queue -> worker),
# as the built-in sample accounts. Nothing is inserted directly into the database and no totals are precomputed.
# 'make demo' runs it after starting the stack; the offline package runs it for the "sample data" choice.
# Needs curl and jq, a COVE with the built-in sign-in and sample data on, and COVE_URL (default http://127.0.0.1:8080).
set -euo pipefail
cd "$(dirname "$0")/.."
# The offline package carries its own jq.
[ ! -d bin ] || PATH="$PWD/bin:$PATH"
for t in curl jq; do command -v "$t" >/dev/null || { echo "sample-data: $t is needed and was not found." >&2; exit 1; }; done
export COVE_URL="${COVE_URL:-http://127.0.0.1:8080}"

# shellcheck source=tools/lib/api.sh
source tools/lib/api.sh
F=fixtures/payroll
echo "== importing synthetic fixtures as the demo integration operator"
cove_login demo:ops
cove_import_file west west-cmdb        "$F/west/cmdb-snapshot.json" true
cove_import_file west west-cipherazzi  "$F/west/cipherazzi-baseline-a.jsonl"
cove_import_file east east-cmdb        "$F/east/cmdb-snapshot.json" true
cove_import_file east east-cipherazzi  "$F/east/cipherazzi-east.jsonl"
cove_import_file west west-cipherazzi  "$F/west/cipherazzi-ambiguous.jsonl"

echo "== sending the custom observation batch as the west-lab machine principal"
token="$(tools/compose.sh exec -T api dotnet /app/api/Cove.Api.dll demo-token --subject west-lab-agent)"
id="$(curl -fsS -H "Authorization: Bearer $token" -H 'Content-Type: application/json' -H 'Idempotency-Key: payroll-west-20261201-01' \
      --data-binary "@$F/west/observations-flow-042.json" "$COVE_URL/api/v1/ingest/observations" | jq -r .id)"
unset token
printf '  %-44s %s %s\n' "west/observations-flow-042.json" "$id" "$(cove_wait_import west "$id" 'succeeded|partial')"

if [ "${COVE_DEMO_REPLAY:-1}" = "1" ]; then
  echo "== replaying: a retransmitted event, an updated snapshot, then the same export again"
  cove_import_file west west-cipherazzi "$F/west/cipherazzi-replay.jsonl"
  cove_import_file west west-cipherazzi "$F/west/cipherazzi-replay.jsonl"
  cove_import_file west west-cipherazzi "$F/west/cipherazzi-baseline-a.jsonl"
fi

echo "== gate G2 evidence: scanner exports, cipher inventory, bill of materials, supplier and certificate context"
cove_ingest_file west nessus west-nessus "$F/west/west-weekly-tls.nessus"
cove_ingest_file west nessus west-nessus "$F/west/west-legacy-tls.nessus"
cove_ingest_file west tenable-attachments west-tenable-attachments fixtures/tenable/payroll/payroll-443.cipher-inventory.json "$(jq -c .attachmentOptions fixtures/tenable/expected.json)"
cove_ingest_file west cbom west-sbom fixtures/cyclonedx/payroll-client-1.6.cdx.json
cove_ingest_file west context west-context fixtures/context/payroll-context-west.json

echo "== gate G3 evidence: owner templates, AD CS issued certificates, Configuration Manager inventory (all synthetic layouts)"
cove_ingest_file west facts west-facts fixtures/facts/west/facts.json
cove_ingest_file west adcs west-adcs fixtures/adcs/west-issuing-ca.json
# This export says the crypto provider class was not collected and one device has no software inventory: the run ends partial on purpose.
cove_ingest_file west sccm west-sccm fixtures/sccm/west-inventory.json

W='from=2026-12-01T00:00:00Z&to=2026-12-02T00:00:00Z'
stage="${COVE_DEMO_STAGE:-a}"
echo "== gate G2 workflow as the synthetic users (stage $stage; every step goes through the API and its authorization)"
cove_login demo:ana.west
lab="$(cove_get west "/api/v1/coverage?$W" | jq -c '.systems[] | select(.name=="Training Lab")')"
if [ "$(echo "$lab" | jq -r .excluded)" = "false" ] && [ "$(cove_get west /api/v1/scope/exclusions | jq '[.items[] | select(.systemName=="Training Lab" and .status=="requested")] | length')" = "0" ]; then
  cove_post west /api/v1/scope/exclusions "{\"systemId\":\"$(echo "$lab" | jq -r .id)\",\"reason\":\"Isolated training environment (synthetic).\",\"expiresAt\":\"$(date -u -d '+300 days' +%Y-%m-%dT00:00:00Z)\"}" >/dev/null
  echo "  Ana requested a scope exclusion for Training Lab"
fi
cove_login demo:review.west
cove_get west /api/v1/scope/exclusions | jq -c '.items[] | select(.status=="requested")' | while read -r e; do
  cove_post west "/api/v1/scope/exclusions/$(echo "$e" | jq -r .id)/decisions" "{\"decision\":\"approve\",\"approvalReference\":\"FICTIONAL-EXC-014\",\"version\":\"$(echo "$e" | jq -r .version)\"}" >/dev/null
  echo "  Riley approved it (FICTIONAL-EXC-014)"
done

if [ "$(cove_get west /api/v1/policies | jq '[.items[] | select(.key=="fictional-pq-transition")] | length')" = "0" ]; then
  cove_login demo:steward.west
  draft="$(cove_post west /api/v1/policies "$(cat "$F/west/policy-fictional.json")" | jq -c '.versions[] | select(.status=="draft")')"
  echo "  Jordan drafted the fictional policy"
  cove_login demo:review.west
  vid="$(echo "$draft" | jq -r .id)"
  approved="$(cove_post west "/api/v1/policies/$vid/approve" "{\"version\":\"$(echo "$draft" | jq -r .version)\"}")"
  cove_post west "/api/v1/policies/$vid/activate" "{\"version\":\"$(echo "$approved" | jq -r .version)\",\"effectiveFrom\":\"2026-11-01T00:00:00Z\"}" >/dev/null
  echo "  Riley approved and activated it"
fi
# Evaluating the same window again is harmless: it records an assessment and never raises a second finding.
cove_login demo:ana.west
vid="$(cove_get west /api/v1/policies | jq -r '.items[] | select(.key=="fictional-pq-transition") | .versions[] | select(.status=="active") | .id')"
cove_post west "/api/v1/policies/$vid/evaluate" '{"from":"2026-12-01T00:00:00Z","to":"2026-12-02T00:00:00Z"}' | jq -r '.assessments[] | "  Baseline A  \(.ruleKey): \(.result)"'

item_version() { cove_get west "/api/v1/work-items/$1" | jq -r .version; }
if [ "$stage" != "a" ]; then
  cove_login demo:owner.west
  fid="$(cove_get west /api/v1/findings | jq -r '.items[0].publicId // empty')"
  [ -n "$fid" ] || { echo "demo: Baseline A raised no finding, so there is no change to record." >&2; exit 1; }
  wid="$(cove_post west "/api/v1/findings/$fid/work-items" '{"type":"configurationChange","title":"Enable the hybrid group on Java 17 payroll clients","requestKey":"demo-payroll-1"}' | jq -r .publicId)"
  if [ "$(cove_get west "/api/v1/work-items/$wid" | jq -r .status)" = "open" ] && [ "$(cove_get west "/api/v1/findings/$fid" | jq -r .summary.reopenCount)" = "0" ]; then
    cove_post west "/api/v1/work-items/$wid/transitions" "{\"to\":\"assigned\",\"assignee\":\"demo:owner.west\",\"assigneeName\":\"Dana Whitfield\",\"dueDate\":\"2027-01-15\",\"version\":\"$(item_version "$wid")\"}" >/dev/null
    cove_post west "/api/v1/work-items/$wid/transitions" "{\"to\":\"inProgress\",\"version\":\"$(item_version "$wid")\"}" >/dev/null
    cove_post west "/api/v1/work-items/$wid/transitions" "{\"to\":\"awaitingVerification\",\"changeReference\":\"CHG-FICTIONAL-0042\",\"changeRecordedAt\":\"2026-12-02T08:00:00Z\",\"version\":\"$(item_version "$wid")\"}" >/dev/null
    echo "  Dana recorded change CHG-FICTIONAL-0042 on $wid for $fid"
    cove_login demo:ops
    cove_import_file west west-cipherazzi "$F/west/cipherazzi-change-b.jsonl"
    cove_login demo:review.west
    cove_post west "/api/v1/work-items/$wid/transitions" "{\"to\":\"verifiedClosed\",\"note\":\"Three confirmed hybrid selections after the change.\",\"version\":\"$(item_version "$wid")\"}" | jq -r '"  Change B    \(.publicId): \(.status), verified by \(.verifiedBy)"'
  fi
fi
if [ "$stage" = "c" ]; then
  cove_login demo:ops
  cove_import_file west west-cipherazzi "$F/west/cipherazzi-late-before-change.jsonl"
  cove_import_file west west-cipherazzi "$F/west/cipherazzi-regression-c.jsonl"
  cove_login demo:ana.west
  cove_get west /api/v1/findings | jq -r '.items[] | "  Regression C \(.publicId): \(.status), result \(.currentResult), reopened \(.reopenCount) time(s)"'
fi
echo "== gate G3 plan as the synthetic users"
cove_login demo:ana.west
if [ "$(cove_get west /api/v1/milestones | jq '[.milestones[] | select(.key=="demo-tls-gateway")] | length')" = 0 ]; then
  payroll="$(cove_get west "/api/v1/services?$W" | jq -r '.items[] | select(.name=="Payroll") | .id')"
  hr="$(cove_get west "/api/v1/services?$W" | jq -r '.items[] | select(.name=="HR Portal") | .id')"
  ms() { cove_post west /api/v1/milestones "$1" | jq -r .id; }
  tls="$(ms '{"key":"demo-tls-gateway","title":"Gateway on TLS 1.3 only (fictional)","track":"tls","targetDate":"2027-03-01","durationDays":0,"ownerName":"demo:owner.west"}')"
  kx="$(ms "{\"key\":\"demo-kx-clients\",\"title\":\"Payroll clients use quantum-safe key exchange (fictional)\",\"track\":\"keyEstablishment\",\"targetDate\":\"2027-04-15\",\"durationDays\":20,\"ownerName\":\"demo:owner.west\",\"serviceId\":\"$payroll\"}")"
  sig="$(ms '{"key":"demo-sig-chain","title":"Issuing CA chain on an approved signature (fictional)","track":"signature","targetDate":"2027-09-01","durationDays":30,"ownerName":"demo:steward.west"}')"
  ms "{\"key\":\"demo-close-payroll\",\"title\":\"Close the Payroll migration (fictional)\",\"track\":\"serviceClosure\",\"targetDate\":\"2027-10-01\",\"durationDays\":0,\"serviceId\":\"$payroll\"}" >/dev/null
  cove_post west "/api/v1/milestones/$kx/prerequisites" "{\"prerequisiteId\":\"$tls\",\"lagDays\":10}" >/dev/null
  cove_post west "/api/v1/milestones/$sig/prerequisites" "{\"prerequisiteId\":\"$kx\",\"lagDays\":0}" >/dev/null
  up="$(cove_post west /api/v1/upgrades '{"key":"demo-gateway-upgrade","title":"Gateway TLS library upgrade (fictional)","product":"Example Gateway Appliance","targetRelease":"12.0"}' | jq -r .id)"
  curl -fsS -b "$JAR" -X PUT -H "X-Cove-Site: west" -H "X-CSRF-Token: $(cove_csrf)" -H 'Content-Type: application/json' -d "{\"serviceId\":\"$payroll\",\"windowStart\":\"2027-02-06T22:00:00Z\",\"windowEnd\":\"2027-02-07T02:00:00Z\"}" "$COVE_URL/api/v1/upgrades/$up/consumers" >/dev/null
  curl -fsS -b "$JAR" -X PUT -H "X-Cove-Site: west" -H "X-CSRF-Token: $(cove_csrf)" -H 'Content-Type: application/json' -d "{\"serviceId\":\"$hr\",\"windowStart\":\"2027-02-13T22:00:00Z\",\"windowEnd\":\"2027-02-14T02:00:00Z\"}" "$COVE_URL/api/v1/upgrades/$up/consumers" >/dev/null
  cove_post west /api/v1/budget/lines "{\"key\":\"demo-up-labour\",\"period\":\"2027-02\",\"category\":\"labour\",\"description\":\"Upgrade labor (fictional)\",\"hours\":40,\"rate\":100,\"currency\":\"USD\",\"upgradeId\":\"$up\",\"basis\":\"Two engineers, one weekend (fictional).\"}" >/dev/null
  cove_post west /api/v1/budget/lines "{\"key\":\"demo-up-license\",\"period\":\"2027-02\",\"category\":\"purchase\",\"description\":\"Library license (fictional)\",\"amount\":5000,\"currency\":\"USD\",\"upgradeId\":\"$up\"}" >/dev/null
  cove_post west /api/v1/budget/lines "{\"key\":\"demo-payroll-test\",\"period\":\"2027-03\",\"category\":\"labour\",\"description\":\"Payroll client testing (fictional)\",\"hours\":12.5,\"rate\":80,\"currency\":\"USD\",\"serviceId\":\"$payroll\"}" >/dev/null
  cove_post west /api/v1/obligations/scope "{\"obligationKey\":\"demo-fictional-directive\",\"subjectKind\":\"service\",\"subjectId\":\"$payroll\"}" >/dev/null 2>&1 || true
  echo "  Ana planned four milestones on three tracks, one shared upgrade with two consumers and three budget lines"
fi
if [ "$(cove_get west /api/v1/obligations | jq '[.items[] | select(.key=="demo-fictional-directive")] | length')" = 0 ]; then
  cove_login demo:steward.west
  ob="$(cove_post west /api/v1/obligations '{"key":"demo-fictional-directive","title":"Fictional key exchange directive","authority":"Fictional Review Board","contractBasis":"Fictional policy FP-1","effectiveFrom":"2027-01-01","fictional":true}')"
  cove_login demo:review.west
  cove_post west "/api/v1/obligations/$(echo "$ob" | jq -r .id)/decisions" "{\"action\":\"approve\",\"approvalReference\":\"FICTIONAL-APP-1\",\"version\":\"$(echo "$ob" | jq -r .rowVersion)\"}" >/dev/null
  cove_login demo:ana.west
  payroll="$(cove_get west "/api/v1/services?$W" | jq -r '.items[] | select(.name=="Payroll") | .id')"
  cove_post west /api/v1/obligations/scope "{\"obligationKey\":\"demo-fictional-directive\",\"subjectKind\":\"service\",\"subjectId\":\"$payroll\"}" >/dev/null
  echo "  Jordan drafted a fictional obligation, Riley approved it, and Ana proposed Payroll as in scope (left pending)"
fi
cove_login demo:ana.west
cove_get west /api/v1/milestones | jq -r '.tracks[] | select(.milestones>0) | "  Track \(.track): \(.milestones) milestone(s), last target \(.lastTargetDate), earliest \(.lastEarliestDate)"'
cove_get west /api/v1/budget | jq -r '.totals[] | "  Budget: \(.total) \(.currency) (labor \(.labour), purchases \(.purchases)); a shared upgrade is counted once"'
cove_get west /api/v1/training | jq -r '"  Training: \(.withMissingCourses) of \(.people) people are missing a required course"'

cove_login demo:ana.west
# The code is Payroll's, so its cryptography list shows what was seen, what its code names and what its supplier declares.
payroll_system="$(cove_get west "/api/v1/code-scans/systems" | jq -r 'first(.items[] | select(.name=="Payroll") | .id)')"
# An older demo, or a load that stopped half way, has a review of this name that is not the newest sample, or is tied to no system.
if ! cove_get west "/api/v1/code-scans?systemId=$payroll_system" | cove_has_review 'Example payroll (synthetic)' "$(cove_sample_commit fixtures/code/example-payroll.zip)"; then
  # Two versions of one project, so the page can say what changed. The repository is made up: its links lead nowhere.
  for zip in fixtures/code/example-payroll-earlier.zip fixtures/code/example-payroll.zip; do
    curl -fsS -b "$JAR" -H "X-Cove-Site: west" -H "X-CSRF-Token: $(cove_csrf)" --form-string 'name=Example payroll (synthetic)' --form-string "systemId=$payroll_system" \
      --form-string 'repository=https://github.com/example/payroll' -F "file=@$zip" "$COVE_URL/api/v1/code-scans" \
      | jq -r '"  Ana uploaded made-up source code: \(.filesRead) files read, \(.counts.total) uses of cryptography and \(.libraries | add) libraries that do cryptography found"'
  done
fi
cove_get west "/api/v1/coverage?$W" | jq -r '"  Discovery coverage: \(.full) of \(.eligible) eligible systems fully covered (partial \(.partial), stale \(.stale), unseen \(.unseen), excluded \(.excluded))"'
cove_get west "/api/v1/capability?$W" | jq -r '"  PQC service capability: \(.offered) of \(.total) eligible endpoints offer PQC (negative \(.negative), untested \(.untested))"'
