# ADR 0003 — Facts, plan and offline rules chosen at gate G3

Status: accepted by the build facilitator, 2026-12-22. Each rule below is a default the owner may change. Everything was
verified against synthetic fixtures only.

## One record kind for owner- and inventory-supplied facts
The brief lists a dozen templates (storage and backup protection, HSM references, signing and verification, module
validation, lifecycle, supplier responses, pilot tests, training and others). They share one shape: a statement about
one subject, in one evidence state, from one source. COVE stores them as `EvidenceFactRecord` with a **fixed attribute
allowlist per kind** (`FactKinds.Attributes`). An unknown kind or attribute is refused by the adapter and again by the
publisher; a name that looks like a secret refuses the whole file.

- Consequence: adding a template is a contract change in one place, not a new table. Attributes are text; typed checks
  live in the adapter and in the queries that read them.
- Consequence: facts are not typed columns, so SQL reporting over them needs the documented views, not ad hoc joins.
- Tests: `FactContractTests` (templates and schema cannot drift from the allowlist), `G3EvidenceTests`.

## Facts are tied to inventory by exact name
A fact names its subject as the source does. One active match in the site ties it; none or several leave it untied with
the reason shown. A segment may be named alone when unique in the site, or as `Service / Segment`. Nothing is guessed.

## Installed is not in use
Software inventory is `installed` evidence. Every row of `/installed-software` carries `runtimeUse: notEstablished`.
An inventory class that was not collected is a rejected row and a partial run, never "nothing installed".

## Obligations
An approved version is never edited: a change is the next version, and approving it retires the one before. The author
cannot approve. Scope entries are `pending` until someone with the approval entitlement decides them, and can be
confirmed only against an approved version. Approving an obligation confirms no scope.

## Responsibility
Reassignment closes the current assignment at the effective date and adds the next one; nothing is overwritten.
Service, technical and program responsibility are independent. A service-closure milestone cannot be marked done while
any segment of the service lacks a customer or a provider responsibility.

## Ordering and overrides
The published ordering from ADR 0002 stands. An override places one finding first or last, with a reason, the person
and the time; one is in force per finding; ending it needs a reason. The factors stay visible under an override.

## Exposure
COVE assumes no threat date of its own. For each data-lifetime fact it sets "protect until" against "as-of date plus replacement
lead time" and reports the margin. Any missing input yields no verdict and is listed as missing.

**Changed 2026-12-24: a threat date per site.** Someone with `plan.write` may state from when the site assumes that a
quantum computer can read traffic recorded today, as a year (counted from its first day) or a day, with an optional
reason. There is no default. `ThreatExposure.Judge` then gives each data set one of three states:

| State | When |
|---|---|
| `safe` | The data stops being secret on or before the threat date, or its path is stated as `none` |
| `exposed` | It must still be secret after the threat date and travels an exposed path. The exposure lasts from the threat date until the end of secrecy, for traffic recorded before the fix |
| `cannotSay` | The threat date, the end of secrecy, the fix date or the path is missing; each is named |

The fix date decides which traffic is exposed (what is recorded until then), not how long: old recordings stay readable.
Because one threat date applies to a whole site, the longest exposure belongs to the exposed data with the latest end of
secrecy. Every change adds a row to `ThreatDates` and none is edited, so a past view, report or snapshot shows the date
that applied then. Statements and lead times keep no past values; a past view says that those are today's.

## Schedule
A milestone is reached no earlier than its own forecast and no earlier than each prerequisite's earliest date plus lag
plus its own duration (`PlanSchedule.Compute`). A forecast change **never** moves a target date; a target moves only
when stated, with a reason, and is logged. TLS, key establishment and signature are separate tracks and are never
folded into one date. Cycles are refused.

## Budget
A line is labor (hours × rate) or a purchase (amount), in one currency, in one calendar month. Currencies are never
added together. A line belongs to a shared upgrade **or** to one service. Shared-upgrade lines are in the site total
once; each consuming service is shown the shared figure for information and it is not added to that service.

## Portable plan
`cove.plan/1` refers to inventory as `sourceCode:nativeKey`, to plan items by key and to findings by public ID. It holds
no database identifier. `PlanReader.ServiceView` rebuilds a service from the document alone.

## Notices
Notices (exposure, missing inputs, due dates) are addressed to the owner of the subject, exist once per subject,
recipient and period, and are delivered through a sink that receives the dedupe key. **Only a mock sink exists.**
Delivery runs when asked through the API; there is no timer and no real channel.

## Offline packages
A ZIP with a manifest, a detached signature and the files. The signature algorithm is a named field; the one
implemented is ECDSA P-384 with SHA-384, which is **classical**. The format admits another algorithm without change;
none is implemented. Verification order and limits are in `docs/offline-packages.md`. The destination is this
instance's configured name and the caller's server-resolved site, never a value from the package. Replay memory is a
site-scoped table. Intake is off until an instance name and a trust store are configured.
