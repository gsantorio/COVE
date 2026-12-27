using System.Text;

namespace Cove.Data.Security;

/// <summary>
/// The private keys of COVE's own certificates, and whom COVE trusts. They belong to the whole installation, so they follow the rule of
/// <see cref="InstanceSql"/>: these tables can be read and written only while no site is in scope, by the owner of the tables too.
/// </summary>
public static class ServerCertificateSql
{
    public static readonly string[] Hidden = ["ServerCertificates", "TrustedAuthorities"];

    public static string Protect
    {
        get
        {
            var sb = new StringBuilder();
            foreach (var table in Hidden)
            {
                sb.AppendLine($"ALTER TABLE public.\"{table}\" ENABLE ROW LEVEL SECURITY;");
                sb.AppendLine($"ALTER TABLE public.\"{table}\" FORCE ROW LEVEL SECURITY;");
                sb.AppendLine($"CREATE POLICY {InstanceSql.Policy} ON public.\"{table}\" FOR ALL USING ({InstanceSql.NoSite}) WITH CHECK ({InstanceSql.NoSite});");
            }
            return sb.ToString();
        }
    }
}
