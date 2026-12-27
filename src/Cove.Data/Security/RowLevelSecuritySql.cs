using System.Text;

namespace Cove.Data.Security;

/// <summary>
/// Row-level security for site isolation. Every site-scoped table gets one policy for all commands, bound to the session setting
/// <c>cove.site_id</c>, which the application writes on each connection checkout. An unset or empty setting is NULL, and NULL
/// matches no row. FORCE puts the owner of the tables under the policy as well; only a superuser or a role with BYPASSRLS is
/// outside it, and COVE never works as one.
/// </summary>
public static class RowLevelSecuritySql
{
    public const string Policy = "site_scope";
    /// <summary>The site in scope. As a subquery it is worked out once per statement, not once per row.</summary>
    public const string CurrentSite = "(SELECT NULLIF(current_setting('cove.site_id', true), '')::uuid)";

    /// <summary>Puts each table under the policy. A later migration calls it for the tables it adds.</summary>
    public static string Protect(params IEnumerable<string> tables) => Protect(tables, $"\"SiteId\" = {CurrentSite}");

    /// <summary>For a table whose rows can belong to no site (a sign-in in the audit trail): those are visible in every site and without one.</summary>
    public static string ProtectWithShared(params IEnumerable<string> tables) => Protect(tables, $"\"SiteId\" IS NULL OR \"SiteId\" = {CurrentSite}");

    private static string Protect(IEnumerable<string> tables, string rule)
    {
        var sb = new StringBuilder();
        foreach (var table in tables)
        {
            var name = Checked(table);
            sb.AppendLine($"ALTER TABLE public.\"{name}\" ENABLE ROW LEVEL SECURITY;");
            sb.AppendLine($"ALTER TABLE public.\"{name}\" FORCE ROW LEVEL SECURITY;");
            sb.AppendLine($"CREATE POLICY {Policy} ON public.\"{name}\" FOR ALL USING ({rule}) WITH CHECK ({rule});");
        }
        return sb.ToString();
    }

    private static string Checked(string table) =>
        table.All(c => char.IsAsciiLetterOrDigit(c) || c == '_') ? table : throw new ArgumentException("Unexpected table name.", nameof(table));
}
