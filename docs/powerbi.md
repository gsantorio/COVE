# Reporting views for Power BI Report Server

COVE publishes read-only SQL views in the schema `bi`. They are defined in `src/Cove.Data/Reporting/BiViewsSql.cs`.

**Verification:** the views, their site filter and the role's rights are tested against PostgreSQL 18 with synthetic data. No Power BI Report Server has been used. Everything below about configuring one is guidance to check on your server first.

## Who sees what
A view shows the rows of one site: the site in the session setting `cove.site_id`. Each view filters by it, and the row-level security on the tables does the same.

| Session | Rows |
|---|---|
| `cove.site_id` set to a site | That site only |
| `cove.site_id` not set | None |
| `cove.site_id` set to an unknown ID | None |

A shared dataset identity that sets no site therefore gets an empty report, not every site.

**The site setting is a filter, not a login check.** PostgreSQL lets any connected account choose the value, and has no way to lock it for a session. Someone who can run their own SQL as the report account can select each site in turn. To keep sites apart:
- Use one data source and one stored account per site, and give report readers access to their site's folder only.
- Let only trusted authors edit data sources and dataset queries. Do not give the account to readers.
- Store the site on the account, as shown below. A query that forgets to set it then gets its own site, and not nothing. It is a default, not a lock.

## Role
`cove_reporting` holds `SELECT` on the schema `bi` and nothing else. It cannot read a base table, write, or change the security policy. The application role `cove_app` cannot read the views. A database administrator creates the account; COVE does not. The role exists when it was created with the others in [The database](operations/database.md); otherwise `migrate` creates it, if its login may create roles:

```sql
CREATE ROLE bi_west LOGIN PASSWORD '<password>' IN ROLE cove_reporting;
ALTER ROLE bi_west SET cove.site_id = '<site ID>';
```

If the role did not exist when `migrate` first ran, create it as an administrator and give it its rights in the database `cove`:

```sql
CREATE ROLE cove_reporting NOLOGIN;
GRANT CONNECT ON DATABASE cove TO cove_reporting;
GRANT USAGE ON SCHEMA bi TO cove_reporting;
GRANT SELECT ON ALL TABLES IN SCHEMA bi TO cove_reporting;
```

Never add a report account to `cove_app` or `cove_migrator`, and never make it a superuser.

## Setting the site
`<site ID>` is the column `Id` of the table `Sites`; an administrator looks it up once per site. With the site stored on the account, a query needs nothing more. To name the site in the query as well, put it in front, in the same batch:

```sql
SET cove.site_id = '<site ID>';
SELECT "ServiceId", "ServiceName", "OwnerName" FROM bi."Services";
```

Names of views and columns need the double quotes. A setting made in a query can outlive it when the driver reuses the connection, so do not let one account serve two sites.

Power BI and its report server reach PostgreSQL through their own connector or through ODBC. Which driver your version needs was not checked.

- **Paginated reports:** put the query in the dataset's query text. Do not make the site a report parameter: a reader could change it.
- **Power BI reports, import mode:** put the query in the SQL statement box of the PostgreSQL source.
- **Power BI reports, DirectQuery:** not tested. Power BI writes its own queries there, so only an account with a stored site can show anything.

Roles defined in a Power BI model do not reach PostgreSQL, and COVE's user roles do not reach the report server. An imported dataset is a copy: anyone who can open the report can see the rows it imported. Restrict it with report server folder permissions.

## Views
Every view has `SiteId` and `SiteCode`.

| View | Population | Useful filters | Notes |
|---|---|---|---|
| `bi."Services"` | Services in the current inventory; retired ones are left out | `Environment`, `BusinessImpact`, `OwnerName` | Owner is the service owner in force now |
| `bi."Findings"` | Every finding, closed ones included | `IsActive`, `Status`, `CurrentResult`, `Purpose`, `ServiceId` | `FictionalPolicy` marks development profiles; show it |
| `bi."CoverageInputs"` | One row per current system and required area. A system with no requirement has one row with an empty `Area` | `IsExcluded`, `Area`, `Criticality` | Count systems with `COUNT(DISTINCT "SystemId")` |
| `bi."Milestones"` | Every milestone, cancelled ones included | `Track`, `Status`, `ServiceId` | Keep `Track` in every visual; tracks have separate schedules |
| `bi."BudgetLines"` | Every line, withdrawn ones included | `"IsWithdrawn" = false`, `Period`, `Currency` | A shared upgrade is one line. Never add different currencies together |
| `bi."FlowSummary"` | Flow counts by UTC day, service, segment, key class and completion, at each flow's newest revision | `ObservedOn`, `"ServiceId" IS NOT NULL` for in-scope flows, `KeyClass` | A selection is not a completed handshake |

The views leave out credentials, connector settings, evidence extracts, addresses, host and process names, justifications, notes and the basis text of budget lines. They do contain service, system and owner names, titles, amounts and labour rates. Treat them as sensitive.

## Differences from COVE reports
- The views show the state now. They have no `asOf`. Use a COVE report or snapshot for a dated figure.
- `bi."CoverageInputs"` gives inputs, not the full, partial, stale and unseen status. Take that from `GET /api/v1/coverage`.
- `bi."Milestones"` has target and forecast dates. The earliest date depends on all prerequisites; take it from `GET /api/v1/milestones`.
- A rate with no denominator must show N/A. In DAX, `DIVIDE(a, b, "N/A")` does this; plain division does not.

## Refresh
A view reads committed rows when it is queried. An imported dataset is as old as its last refresh, so print the refresh time on the report. A refresh during an import can show part of its effect; schedule refreshes after imports.
