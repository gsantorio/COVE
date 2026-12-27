namespace Cove.Data.Security;

/// <summary>
/// Makes the audit trail append-only for the application's own database role: it holds no right to change or delete an entry, so a
/// flaw in the application cannot rewrite one. The one way to delete is the retention function below: it runs with its
/// owner's rights, takes only entries of the site in scope that are at least a year old, never a record of an earlier deletion,
/// and writes its own record of what it deleted. Every name in it is written out in full, and its search path is fixed.
/// </summary>
public static class AuditTrailSql
{
    /// <summary>CoveOptionsValidator refuses a period shorter than 365 days as well.</summary>
    public const string PurgeFunction = """
        CREATE OR REPLACE FUNCTION public."PurgeAuditEvents"(days integer, take integer, actor text) RETURNS integer
        LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
        DECLARE
            site uuid := nullif(current_setting('cove.site_id', true), '')::uuid;
            before timestamptz;
            deleted integer;
        BEGIN
            IF days IS NULL OR days < 365 THEN RAISE EXCEPTION 'Audit entries are kept for at least 365 days.' USING ERRCODE = 'check_violation'; END IF;
            IF site IS NULL THEN RETURN 0; END IF;
            before := now() - make_interval(days => days);
            DELETE FROM public."AuditEvents" WHERE "Id" IN (
                SELECT e."Id" FROM public."AuditEvents" AS e
                WHERE e."SiteId" = site AND e."At" < before AND e."Action" <> 'retention.purged' ORDER BY e."At" LIMIT greatest(take, 0));
            GET DIAGNOSTICS deleted = ROW_COUNT;
            IF deleted > 0 THEN
                INSERT INTO public."AuditEvents" ("Id", "SiteId", "Actor", "ActorKind", "Action", "ResourceKind", "ResourceId", "At", "DetailsJson")
                VALUES (gen_random_uuid(), site, actor, 'system', 'retention.purged', 'retention', 'auditEvents', now(),
                    json_build_object('dataClass', 'auditEvents', 'olderThan', before, 'retentionDays', days, 'deleted', deleted, 'activeHolds', 0)::text);
            END IF;
            RETURN deleted;
        END $$;
        """;

    public const string AppendOnly = """
        REVOKE UPDATE, DELETE, TRUNCATE ON public."AuditEvents" FROM cove_app;
        REVOKE ALL ON FUNCTION public."PurgeAuditEvents"(integer, integer, text) FROM PUBLIC;
        GRANT EXECUTE ON FUNCTION public."PurgeAuditEvents"(integer, integer, text) TO cove_app;
        """;
}
