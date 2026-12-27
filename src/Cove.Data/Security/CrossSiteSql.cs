namespace Cove.Data.Security;

/// <summary>
/// The two questions COVE has to ask before it knows the site: which roles does this person have (sign-in), and which job is next
/// (the worker). Both tables have the same policy as every other one. Each question is one function that runs with its owner's
/// rights, and a second policy lets the owner, and nobody else, look past the site. Both functions answer only while no site is in
/// scope, so work for one site cannot call them, and neither returns more than its question needs. Every name in them is written out in full,
/// and the search path is fixed.
/// </summary>
public static class CrossSiteSql
{
    /// <summary>CURRENT_USER is the role that runs the migration and so owns the tables and the functions. A policy for a role that owns nothing of COVE's would be of no use to it.</summary>
    public const string Create = """
        CREATE POLICY owner_reads ON public."RoleBindings" FOR SELECT TO CURRENT_USER USING (true);
        CREATE POLICY owner_claims_read ON public."Outbox" FOR SELECT TO CURRENT_USER USING (true);
        CREATE POLICY owner_claims ON public."Outbox" FOR UPDATE TO CURRENT_USER USING (true) WITH CHECK (true);

        CREATE FUNCTION public."RoleBindingsOf"(kind text, subject text, groups text[]) RETURNS SETOF public."RoleBindings"
        LANGUAGE sql STABLE SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
            SELECT b.* FROM public."RoleBindings" AS b
            WHERE nullif(current_setting('cove.site_id', true), '') IS NULL
                AND ((b."SubjectKind" = $1 AND b."Subject" = $2) OR (b."SubjectKind" = 'group' AND b."Subject" = ANY ($3)));
        $$;

        CREATE FUNCTION public."ClaimJob"(topic text, token uuid, lease_seconds double precision)
        RETURNS TABLE ("Id" uuid, "SiteId" uuid, "PayloadJson" text, "Attempt" integer)
        LANGUAGE sql VOLATILE SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
            UPDATE public."Outbox" AS j SET "Attempts" = j."Attempts" + 1, "LeasedBy" = $2, "LeaseUntil" = now() + make_interval(secs => $3)
            WHERE nullif(current_setting('cove.site_id', true), '') IS NULL AND j."Id" = (
                SELECT o."Id" FROM public."Outbox" AS o
                WHERE o."Topic" = $1 AND o."DoneAt" IS NULL AND o."DeadAt" IS NULL
                    AND (o."NextAttemptAt" IS NULL OR o."NextAttemptAt" <= now()) AND (o."LeaseUntil" IS NULL OR o."LeaseUntil" <= now())
                ORDER BY o."CreatedAt", o."Id" LIMIT 1 FOR UPDATE SKIP LOCKED)
            RETURNING j."Id", j."SiteId", j."PayloadJson"::text, j."Attempts";
        $$;

        REVOKE ALL ON FUNCTION public."RoleBindingsOf"(text, text, text[]) FROM PUBLIC;
        REVOKE ALL ON FUNCTION public."ClaimJob"(text, uuid, double precision) FROM PUBLIC;
        GRANT EXECUTE ON FUNCTION public."RoleBindingsOf"(text, text, text[]) TO cove_app;
        GRANT EXECUTE ON FUNCTION public."ClaimJob"(text, uuid, double precision) TO cove_app;
        """;

    /// <summary>Before the tables go: one function returns their row type.</summary>
    public const string Drop = """
        DROP FUNCTION IF EXISTS public."RoleBindingsOf"(text, text, text[]);
        DROP FUNCTION IF EXISTS public."ClaimJob"(text, uuid, double precision);
        """;
}
