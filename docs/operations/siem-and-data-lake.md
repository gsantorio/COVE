# Findings and changes for a SIEM or data lake

For whoever feeds a SIEM or a data lake. COVE hands out findings and changes as JSON lines: one JSON object in each line. **It is a pull only.** COVE sends nothing, holds no address of your SIEM and opens no connection to it.

## Read this first: what is missing

**A program has no key for this yet.** Only a signed-in person reads the lines, with the roles and the right below.

- A pipeline key opens only the upload of source code. A machine account is bound to one connection and may not read findings. Both get `403` or `401` here.
- Do not put a person's session in a scheduled job. It ends after 12 hours, and it can do everything that person can.

So today the supported way is the download: Reports, "Findings and changes for a SIEM or data lake", **Download JSON lines**. It covers everything recorded since the start of the time window at the top of the page. Your collector then reads the file. The API below is what a program will use once a key exists.

## Who may read it

Analysts, service owners, data stewards, reviewers and auditors who also have the right to create reports. The lines name machines, so a role that may not see single machines gets no line at all. The site is the one selected in the session. The audit trail records each answer that held lines.

## The request

`GET /api/v1/events`, with the header `X-Cove-Site`.

| Parameter | Meaning |
|---|---|
| `since` | First call only. What was recorded after this time, as ISO 8601 with a zone. Without it: everything on record |
| `after` | Every later call. The `X-Cove-Cursor` of the last answer |
| `limit` | Lines in one answer, 1 to 1000. 1000 when absent |

| Header of the answer | Meaning |
|---|---|
| `X-Cove-Cursor` | Where to go on. Store it after you have stored the lines |
| `X-Cove-More` | `true`: ask again at once. `false`: you have everything there is for now; come back later with the cursor |

An empty answer means nothing new, and its cursor is as good as any other. The cursor belongs to one site and opens nothing in another.

    # A person, by hand. The file holds the line: header = "Cookie: <the session cookie>"
    # Remove the file when you are done.
    CURSOR=$(cat cursor 2>/dev/null)
    while :; do
      curl -fsS -K "$COVE_SESSION_CONFIG" -H 'X-Cove-Site: west' -G \
        ${CURSOR:+--data-urlencode "after=$CURSOR"} \
        -D headers -o page.jsonl https://cove.example.test/api/v1/events || exit 1
      cat page.jsonl >> events.jsonl
      CURSOR=$(tr -d '\r' < headers | sed -n 's/^x-cove-cursor: //Ip')
      printf '%s' "$CURSOR" > cursor
      tr -d '\r' < headers | grep -qi '^x-cove-more: true$' || break
    done

This example was written from the code. It was not run against a real installation.

## One line

Shown here on several lines. In the file it is one.

    {
      "schema": "cove.event/1",
      "id": "finding:0b7e6f0e-0000-4000-8000-000000000001",
      "at": "2026-12-01T18:00:04.120000+00:00",
      "site": "west",
      "type": "finding",
      "event": "detected",
      "recordId": "0b7e6f0e-0000-4000-8000-000000000002",
      "name": "Payroll: key exchange is not quantum-safe",
      "detail": "7 connections were seen on this path step in the window; 2 of them use a key exchange method the rule does not accept (X25519).",
      "findingId": "fnd-000001",
      "status": "open",
      "previousStatus": null,
      "currentResult": "fail",
      "purpose": "keyEstablishment",
      "policy": "example-pqc",
      "rule": "kx-clients",
      "service": "Payroll",
      "pathStep": "Clients to payroll.example.test",
      "clientGroup": "payroll-clients",
      "by": "system"
    }

Every field is in every line. What does not apply is `null`; from `findingId` on, that is so for every change. Fields may be added under `cove.event/1`. None is renamed or removed under that name.

| Field | Meaning |
|---|---|
| `id` | The same when you read a line twice. Use it to drop the second one |
| `at` | When COVE recorded it, in UTC. For `serverGotWorse`, when the server was tested |
| `type` | `finding` or `change` |
| `event` | See below |
| `recordId` | The finding, system, server address or certificate |
| `name`, `detail` | Its name, and what there is to say about it. `detail` can hold what a person wrote |
| `status`, `previousStatus` | The status of the finding after and before the event |
| `currentResult` | The result of the finding **when you read the line**, not when the event happened. The name, service and path step are of that moment too |
| `by` | The account that acted, or the program |

| `event` | When |
|---|---|
| `detected`, `assessed`, `statusChanged`, `verified`, `reopened`, `lateEvidence`, `exception…` | What the history on the page of a finding shows |
| `systemFirstSeen`, `serverAddressFirstSeen`, `certificateFirstSeen` | COVE put it on record for the first time |
| `serverGotWorse` | Quantum-safe key exchange was found before, and the newest test does not find it, or the tests disagree |

Accept an `event` you do not know: more can come.

## What to know before you rely on it

- **Lines appear two minutes after they were recorded.** While an import or a policy run is being saved, the answer waits for it, up to 20 seconds, and is then `409 import_running`. Try again later with the same cursor. A policy run can take longer than two minutes: its lines carry the time it saved them, not the time it began. This is why no line is missed.
- `serverGotWorse` compares the time of your last cursor with now. A server that got worse and better again in between has no line. A first call without `since` has nothing to compare with, so it has none.
- New programs, outside destinations and quiet connections are on Home and not here. They are worked out from connections, which can arrive late and would then be missed.
- A finding whose connection was removed is left out, as in the list of findings. What was retired before you read it is left out too.
- The download in the console holds up to 100,000 lines and says when there are more.
