# ADR 0001 — Foundation choices

Date: 2026-12-22 · Status: accepted; decisions 3 and 4, and the roles in decision 2, are replaced by [ADR 0002](0002-postgresql-for-data-and-queue.md)

## Context
COVE-Build.md §2 fixes the stack defaults and allows equivalent substitutions recorded with consequences and tests.

## Decisions
1. **.NET 10 LTS** (SDK 10.0.405, runtime/package line 10.0.16). .NET 11 packages exist on NuGet but the brief names .NET 10 LTS; Microsoft packages are pinned to the 10.0.x line.
2. **One modular backend, one worker executable** with selectable roles (`import`, `correlation`, `assessment`, `report`, `delivery`, `outbox`) chosen by configuration, so a single host runs one worker and a cluster scales roles independently.
3. **SQL Server 2022** with EF Core migrations. Site isolation is enforced twice: by the application access layer and by SQL Server row-level security keyed on `SESSION_CONTEXT('site_id')`, set on every connection checkout and cleared on return.
4. **RabbitMQ 4** with a SQL transactional outbox and worker inbox. Messages carry opaque references only.
5. **Evidence store**: local directory adapter for single host; S3-compatible adapter for clusters.
6. **Identity**: OIDC authorization-code + PKCE with a backend-managed cookie session. For the isolated demo only, a synthetic sign-in and locally signed machine tokens replace the enterprise issuer; configuration validation refuses these outside `Development`/`Demo`.
7. **Console**: React + TypeScript + Vite + Tailwind, built to static assets and served same-origin by the API.
8. **CI definitions are stored in `deploy/ci/github/`**, not `.github/workflows/`, because the owner chose to keep CI out of GitHub for now (the push credential lacks the `workflow` scope). All checks run locally through `make verify`.
9. **Transitive pin**: `Microsoft.Bcl.Cryptography` is referenced explicitly at 10.0.16 in `Cove.Data` because the version pulled in transitively (10.0.2) has a published high-severity advisory (GHSA-jhxf-6qff-p2jg).

## Consequences
- GitHub-hosted CI results are **pending** until the owner authorizes workflows; local `make verify` output is the evidence meanwhile.
- The SQL Server container profile requires x86-64 and the operator's explicit license acceptance (`make setup`). An external SQL Server is supported by configuration.
