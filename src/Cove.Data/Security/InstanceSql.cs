using System.Text;

namespace Cove.Data.Security;

/// <summary>
/// What belongs to the whole installation and to no site: accounts, how people sign in, and the keys that protect sessions. A statement that
/// runs with a site in scope is one that serves a page, a report or an import of that site, and it has no business there. So the policies turn
/// the site rule round: these tables can be read and written only while <b>no</b> site is in scope. They are forced, so they hold the owner of the tables too.
/// A site's pages show who did what, so two things answer in a site as well, both with the rights of the owner: the view AccountNames, which has a person's
/// name and nothing else that matters, and the function GroupRolesLost.
/// </summary>
public static class InstanceSql
{
    public const string Policy = "instance_only";
    internal const string NoSite = "(SELECT NULLIF(current_setting('cove.site_id', true), '')) IS NULL";

    /// <summary>People with their addresses, groups and session stamps, password hashes, two-step secrets, recovery codes, the setup code's hash, client secrets, and the key ring that encrypts some of them.</summary>
    public static readonly string[] Hidden = ["Accounts", "AccountSecrets", "SignInWaits", "EndedSessions", "InstanceState", "SignInProviders", "ProtectionKeys"];

    /// <summary>The same rule for a table of a later migration.</summary>
    public static string Hide(string table) => $"""
        ALTER TABLE public."{table}" ENABLE ROW LEVEL SECURITY;
        ALTER TABLE public."{table}" FORCE ROW LEVEL SECURITY;
        CREATE POLICY {Policy} ON public."{table}" FOR ALL USING ({NoSite}) WITH CHECK ({NoSite});
        """;

    public static string Create
    {
        get
        {
            var sb = new StringBuilder();
            foreach (var table in Hidden)
            {
                sb.AppendLine($"ALTER TABLE public.\"{table}\" ENABLE ROW LEVEL SECURITY;");
                sb.AppendLine($"ALTER TABLE public.\"{table}\" FORCE ROW LEVEL SECURITY;");
                sb.AppendLine($"CREATE POLICY {Policy} ON public.\"{table}\" FOR ALL USING ({NoSite}) WITH CHECK ({NoSite});");
            }
            sb.AppendLine(InSites);
            sb.AppendLine(RoleBindingsOf);
            return sb.ToString();
        }
    }

    /// <summary>
    /// CURRENT_USER is the role that runs the migration and so owns the table, the view and the function (as in <see cref="CrossSiteSql"/>). The view and the function
    /// look at the accounts as that role, whoever asks. The function is asked by the worker, about roles in its own site that someone was given through a group.
    /// </summary>
    private static string InSites => $"""
        CREATE POLICY owner_reads ON public."Accounts" FOR SELECT TO CURRENT_USER USING (true);
        CREATE VIEW public."AccountNames" WITH (security_barrier) AS
            SELECT "Id", "Subject", "DisplayName", "Username", "Disabled", "LastSignInAt" FROM public."Accounts";
        REVOKE ALL ON public."AccountNames" FROM cove_app;
        GRANT SELECT ON public."AccountNames" TO cove_app;

        CREATE FUNCTION public."GroupRolesLost"(subject text, bindings uuid[]) RETURNS TABLE ("Value" uuid)
        LANGUAGE sql STABLE SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
            SELECT b."Id" FROM public."RoleBindings" AS b JOIN public."Accounts" AS a ON a."Subject" = $1 COLLATE "C"
            WHERE b."SiteId" = nullif(current_setting('cove.site_id', true), '')::uuid AND b."Id" = ANY ($2) AND b."SubjectKind" = 'group'
                AND NOT (b."Provider" = a."Provider" AND EXISTS (SELECT 1 FROM jsonb_array_elements_text(coalesce(a."GroupsJson", '[]')::jsonb) AS g(name)
                    WHERE {SameName("g.name")}));
        $$;
        REVOKE ALL ON FUNCTION public."GroupRolesLost"(text, uuid[]) FROM PUBLIC;
        GRANT EXECUTE ON FUNCTION public."GroupRolesLost"(text, uuid[]) TO cove_app;
        """;

    /// <summary>
    /// When the name in a role binding is the one the provider sent. The database's own comparison is loose: it does not see invisible characters and takes full-width
    /// letters for ordinary ones, so whoever may name groups at the provider could make one that passes for another. So it has to be the same character for character.
    /// Only for the provider in the settings file does letter case not matter, as in 0.2.0, so that nobody loses a role that was typed in another case.
    /// </summary>
    private static string SameName(string sent) => $"""
        CASE WHEN b."Provider" = 'settings' THEN lower(b."Subject" COLLATE "und-x-icu") COLLATE "C" = lower({sent} COLLATE "und-x-icu") COLLATE "C" ELSE b."Subject" COLLATE "C" = {sent} COLLATE "C" END
        """;

    /// <summary>
    /// The question of <see cref="CrossSiteSql"/>, now for one provider. The function with three arguments stays for replicas of COVE 0.2.0 that still
    /// run while this version is rolled out; they know the settings provider only, so it answers for that one only. A later version may drop it.
    /// The loose comparison stands first because the index serves it.
    /// </summary>
    private static string RoleBindingsOf => $"""
        CREATE FUNCTION public."RoleBindingsOf"(kind text, subject text, groups text[], provider text) RETURNS SETOF public."RoleBindings"
        LANGUAGE sql STABLE SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
            SELECT b.* FROM public."RoleBindings" AS b
            WHERE nullif(current_setting('cove.site_id', true), '') IS NULL AND b."Provider" = $4
                AND ((b."SubjectKind" = $1 AND b."Subject" = $2 AND {SameName("$2")})
                    OR (b."SubjectKind" = 'group' AND b."Subject" = ANY ($3) AND EXISTS (SELECT 1 FROM unnest($3) AS g(name) WHERE {SameName("g.name")})));
        $$;
        CREATE OR REPLACE FUNCTION public."RoleBindingsOf"(kind text, subject text, groups text[]) RETURNS SETOF public."RoleBindings"
        LANGUAGE sql STABLE SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
            SELECT b.* FROM public."RoleBindingsOf"($1, $2, $3, 'settings') AS b;
        $$;
        REVOKE ALL ON FUNCTION public."RoleBindingsOf"(text, text, text[], text) FROM PUBLIC;
        GRANT EXECUTE ON FUNCTION public."RoleBindingsOf"(text, text, text[], text) TO cove_app;
        """;

    /// <summary>Before the tables and the new column go. COVE 0.2.0 cannot tell providers apart, so it would give the roles of any other provider to the wrong people.</summary>
    public const string Drop = """
        ALTER TABLE public."RoleBindings" NO FORCE ROW LEVEL SECURITY;
        DELETE FROM public."RoleBindings" WHERE "Provider" <> 'settings';
        ALTER TABLE public."RoleBindings" FORCE ROW LEVEL SECURITY;
        DROP FUNCTION IF EXISTS public."GroupRolesLost"(text, uuid[]);
        DROP VIEW IF EXISTS public."AccountNames";
        DROP FUNCTION IF EXISTS public."RoleBindingsOf"(text, text, text[], text);
        CREATE OR REPLACE FUNCTION public."RoleBindingsOf"(kind text, subject text, groups text[]) RETURNS SETOF public."RoleBindings"
        LANGUAGE sql STABLE SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
            SELECT b.* FROM public."RoleBindings" AS b
            WHERE nullif(current_setting('cove.site_id', true), '') IS NULL
                AND ((b."SubjectKind" = $1 AND b."Subject" = $2) OR (b."SubjectKind" = 'group' AND b."Subject" = ANY ($3)));
        $$;
        DROP POLICY IF EXISTS instance_only ON public."ProtectionKeys";
        ALTER TABLE public."ProtectionKeys" NO FORCE ROW LEVEL SECURITY;
        ALTER TABLE public."ProtectionKeys" DISABLE ROW LEVEL SECURITY;
        """;
}
