# ADR 0002 — Assessment, finding and scope rules chosen at gate G2

Status: accepted by the build facilitator, 2026-12-22. Each rule below is a default the owner may change; none comes
from a live policy, and the only policy loaded anywhere is the fictional one in `fixtures/payroll/west/policy-fictional.json`.

## Policy rules are data
`cove.policy-rules/1` (`contracts/schemas/cove.policy-rules-1.schema.json`). A rule names a purpose (key establishment or
handshake authentication), a scope (services, client groups), the algorithms accepted **by name**, the completion it
requires, a minimum sample count and optional freshness, deadline and lead time. Unknown properties are refused and
nothing in a rule is executed. Being classified hybrid or post-quantum never makes an algorithm acceptable on its own.

Later purposes (certificates, TLS version, cipher strength, and since loop 2 the SSH lists) use the same document:

| Purpose | Judged by | A scan can |
|---|---|---|
| `handshakeAuthentication` | the handshake signature of connections, and of the test connection a scan completed | meet and break the rule, as one sample |
| `certificateSubjectKey`, `issuerSignature` | the certificate a server presented | meet and break it |
| `protocolVersion`, `dataProtection` | what connections used | only break it: what a server accepts is not what was used |
| `sshHostKeys`, `sshCiphers`, `sshMacs` | the whole list an SSH server sends before login; a connection can break the rule and never prove the list | meet and break it |

An SSH rule names every method that may be on the list: `{"key":"ssh-ciphers","title":"SSH ciphers","purpose":"sshCiphers",
"acceptedAlgorithms":["aes256-gcm@openssh.com","chacha20-poly1305@openssh.com"],"deadline":"2027-06-30"}`. Names are compared
without the part from the `@` on; `hmac-sha2-256` and `hmac-sha2-256-etm` are two methods. A path step that speaks something
else is `notApplicable`; an SSH server whose lists no scan read is `insufficientEvidence`. A deadline works as in every rule.

## Results
| Result | When |
|---|---|
| `fail` | At least one evidenced selection on the path is not accepted and its handshake did not fail. An unconfirmed selection counts. |
| `pass` | No contradicting selection, and at least `minimumSamples` accepted samples that are fresh and (unless the rule says `any`) endpoint-confirmed. |
| `insufficientEvidence` | Anything short of that: no samples, unknown selections, too few, stale, or unconfirmed. Missing evidence is never a pass. |
| `conflictingEvidence` | A source sent two different contents under one revision for a flow on the path, and no clean contradicting sample exists. Neither version is used until reviewed. |
| `notApplicable` / `applicabilityPending` | The scope matches nothing / names a service the site's inventory does not hold. |

Only `fail` raises a finding. Key establishment and authentication are separate rules with separate results.

## One finding per rule, purpose and path
Key: profile, rule family, rule key, purpose and service segment (the segment carries the client group). A regression
therefore reopens the same finding and the same work item; a second import of the same file creates nothing.

## Verification
Recording a change stores its time as the finding's evidence floor. Verification re-evaluates the window from that time
to now and needs `pass`. The reviewer needs the reviewer role and the approval entitlement and must be neither the
implementer nor the assignee; three database CHECK constraints hold the same rule for any writer. After closure, only
endpoint-confirmed contradicting evidence **observed after the floor** reopens the finding. A record observed earlier
that arrives late is added to the history as late evidence and changes nothing.

## Discovery coverage
The dated population is every non-retired system in inventory. Required collection areas are `scanner` and
`observation`; inventory defines the population and is not an area. Requirements are rows (`CoverageRequirements`) by
system class and criticality with a freshness limit measured against the end of the window. Full: every required area
current with no gap. Partial: at least one current area and an outstanding gap. Stale: historical evidence, nothing
current. Unseen: no accepted evidence. A system with no applicable requirement is unseen, never silently covered.
Approved, unexpired exclusions leave the denominator and stay listed with their approval reference.

The demo seeds one fictional rule set: every system needs a scanner result within 14 days; criticality 1 systems also
need observed traffic on every declared segment.

## PQC service capability
Eligible endpoints are the targets of service segments initiated by a client group, for systems that are not
excluded. Untested endpoints stay in the denominator. An endpoint is `offered` only on current positive scanner
evidence; scans that disagree are `conflicting` and both are listed. Capability is never merged with observed adoption.

## Complete snapshots
A complete authoritative snapshot states presence as well as absence. Rows it carries unchanged are present; rows it
omits are retired with a dated tombstone; a retired row it carries again is active again. A partial batch retires nothing.

## Demo limits accepted for now
- The fictional policy sets no `freshnessHours`: fixture dates are fixed and the demo runs later. Verification still
  only counts evidence observed after the recorded change, and the freshness rule itself is unit-tested.
- The single-host demo connects to SQL Server with `TrustServerCertificate=true` inside the Compose network. Production
  settings require a validated certificate (gate G4).
