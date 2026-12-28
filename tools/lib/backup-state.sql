-- The state a backup and its restore must agree on, one '|' separated line per fact. Read only.
-- Runs as the server's administrator (postgres), whom row-level security does not filter: a row outside every known
-- site still counts in 'total'. Tables are found in the catalogue, so a new table is counted without a change here.
SET search_path = public;
SELECT 'migration|' || max("MigrationId") FROM "__EFMigrationsHistory";

SELECT format('SELECT ''total|%s|'' || count(*) FROM %I', c.relname, c.relname)
  FROM pg_class c WHERE c.relnamespace = 'public'::regnamespace AND c.relkind IN ('r', 'p') AND NOT c.relispartition ORDER BY c.relname \gexec
SELECT format('SELECT ''count|'' || s."Code" || ''|%s|'' || count(t."SiteId") FROM "Sites" s LEFT JOIN %I t ON t."SiteId" = s."Id" GROUP BY s."Code"', c.relname, c.relname)
  FROM pg_class c JOIN pg_attribute a ON a.attrelid = c.oid AND a.attname = 'SiteId' AND NOT a.attisdropped
  WHERE c.relnamespace = 'public'::regnamespace AND c.relkind IN ('r', 'p') AND NOT c.relispartition ORDER BY c.relname \gexec

-- Every file the database points at, with the digest recorded when it was written.
SELECT 'reference|report|reports/' || replace("SiteId"::text, '-', '') || '/' || "ObjectRef" || '|' || "Sha256" FROM "ReportJobs" WHERE "ObjectRef" IS NOT NULL;
SELECT 'reference|staged|transient/' || replace("SiteId"::text, '-', '') || '/' || "StagedObjectRef" || '|' || "ContentDigest" FROM "ImportRuns" WHERE "StagedObjectRef" IS NOT NULL;
-- With the files in the database: every complete one, under the path a folder would give it. A backup of a version before this has no such table.
SELECT $q$SELECT 'stored|' || f."Area" || '|' || CASE f."Area" WHEN 'report' THEN 'reports/' ELSE 'transient/' END || replace(f."SiteId"::text, '-', '') || '/' || replace(f."Id"::text, '-', '') || '|' || f."Sha256"
  FROM "StoredFiles" f WHERE f."Sha256" IS NOT NULL AND f."Length" = (SELECT coalesce(sum(octet_length(p."Content")), 0) FROM "StoredFilePieces" p WHERE p."SiteId" = f."SiteId" AND p."FileId" = f."Id")$q$
  WHERE to_regclass('public."StoredFiles"') IS NOT NULL \gexec

-- Unfinished work. The queue is a table of this database, so it is part of the backup and goes on after a restore.
SELECT 'open|' || s."Code" || '|importsNotFinal|' || count(t."Id") FROM "Sites" s LEFT JOIN "ImportRuns" t ON t."SiteId" = s."Id" AND t."Status" IN ('queued', 'running') GROUP BY s."Code";
SELECT 'open|' || s."Code" || '|reportsNotFinal|' || count(t."Id") FROM "Sites" s LEFT JOIN "ReportJobs" t ON t."SiteId" = s."Id" AND t."Status" IN ('queued', 'running') GROUP BY s."Code";
SELECT 'open|' || s."Code" || '|noticesUndelivered|' || count(t."Id") FROM "Sites" s LEFT JOIN "Notices" t ON t."SiteId" = s."Id" AND t."Status" IN ('pending', 'failed') GROUP BY s."Code";
SELECT 'open|' || s."Code" || '|jobsWaiting|' || count(t."Id") FROM "Sites" s LEFT JOIN "Outbox" t ON t."SiteId" = s."Id" AND t."DoneAt" IS NULL AND t."DeadAt" IS NULL GROUP BY s."Code";

-- The stored digest of a dated snapshot next to one recomputed from its frozen rows, as SnapshotService builds it.
SELECT 'snapshot|' || c."Code" || '|snp-' || lpad(s."Number"::text, 6, '0') || '|' || s."ContentDigest" || '|' || encode(sha256(convert_to(coalesce(b.body, ''), 'UTF8')), 'hex')
  FROM "Snapshots" s JOIN "Sites" c ON c."Id" = s."SiteId" CROSS JOIN LATERAL (
    SELECT string_agg(concat_ws('|', replace(f."FlowId"::text, '-', ''), replace(r."SourceRevisionId"::text, '-', ''), coalesce(replace(f."SegmentId"::text, '-', ''), ''), coalesce(f."KeyClass"::text, ''), coalesce(f."Completion"::text, '')), E'\n' ORDER BY f."FlowId") AS body
    FROM "SnapshotFlows" f JOIN "FlowRevisions" r ON r."Id" = f."FlowRevisionId" WHERE f."SnapshotId" = s."Id") b;

-- What keeps sites apart and the audit trail append-only: row security, policies, triggers, owners, and who may do what.
-- A function that runs with its owner's rights (SECURITY DEFINER) works only while the owner is the right one.
SELECT 'security|rowSecurity|' || relname || '|' || relrowsecurity || '|' || relforcerowsecurity || '|' || relowner::regrole FROM pg_class WHERE relnamespace = 'public'::regnamespace AND relkind IN ('r', 'p');
SELECT 'security|policy|' || tablename || '|' || policyname || '|' || permissive || '|' || array_to_string(roles, ',') || '|' || cmd || '|' || md5(coalesce(qual, '') || '#' || coalesce(with_check, '')) FROM pg_policies;
SELECT 'security|trigger|' || c.relname || '|' || t.tgname || '|' || t.tgenabled::text || '|' || md5(pg_get_triggerdef(t.oid)) FROM pg_trigger t JOIN pg_class c ON c.oid = t.tgrelid WHERE NOT t.tgisinternal;
SELECT 'security|grant|' || n.nspname || '.' || c.relname || '|' || coalesce(nullif(a.grantee, 0)::regrole::text, 'public') || '|' || a.privilege_type
  FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace CROSS JOIN LATERAL aclexplode(coalesce(c.relacl, acldefault(CASE c.relkind WHEN 'S' THEN 's'::"char" ELSE 'r'::"char" END, c.relowner))) a
  WHERE n.nspname NOT IN ('pg_catalog', 'information_schema') AND n.nspname !~ '^pg_' AND c.relkind IN ('r', 'p', 'v', 'm', 'S') AND a.grantee <> c.relowner;
SELECT 'security|columnGrant|' || n.nspname || '.' || c.relname || '.' || t.attname || '|' || coalesce(nullif(a.grantee, 0)::regrole::text, 'public') || '|' || a.privilege_type
  FROM pg_attribute t JOIN pg_class c ON c.oid = t.attrelid JOIN pg_namespace n ON n.oid = c.relnamespace CROSS JOIN LATERAL aclexplode(t.attacl) a
  WHERE n.nspname NOT IN ('pg_catalog', 'information_schema') AND n.nspname !~ '^pg_' AND NOT t.attisdropped;
SELECT 'security|schemaGrant|' || n.nspname || '|' || coalesce(nullif(a.grantee, 0)::regrole::text, 'public') || '|' || a.privilege_type
  FROM pg_namespace n CROSS JOIN LATERAL aclexplode(coalesce(n.nspacl, acldefault('n', n.nspowner))) a WHERE n.nspname <> 'information_schema' AND n.nspname !~ '^pg_' AND a.grantee <> n.nspowner;
SELECT 'security|function|' || p.oid::regprocedure || '|' || p.proowner::regrole || '|' || p.prosecdef || '|' || coalesce(array_to_string(p.proconfig, ','), '') || '|' || md5(coalesce(p.prosrc, '')) || '|' || coalesce(nullif(a.grantee, 0)::regrole::text, 'public')
  FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace CROSS JOIN LATERAL aclexplode(coalesce(p.proacl, acldefault('f', p.proowner))) a
  WHERE n.nspname NOT IN ('pg_catalog', 'information_schema') AND n.nspname !~ '^pg_';
