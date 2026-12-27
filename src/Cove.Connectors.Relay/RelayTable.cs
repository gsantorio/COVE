using System.Globalization;
using System.Text;

namespace Cove.Connectors.Relay;

/// <summary>One column of a table's full key.</summary>
internal sealed record RelayKeyColumn(string Name, string Expression, bool Numeric = false);

/// <summary>
/// One upstream table with the only statement COVE runs against it. Statements are constants; every value is a
/// parameter. Column names are upstream facts for schema version 6.
/// </summary>
internal sealed class RelayTable
{
    /// <summary>Upstream reads at most this much collector JSON. Longer metadata is treated as unavailable.</summary>
    public const int MaxJsonCharacters = 65_536;
    /// <summary>One more than the longest accepted text, so an oversized value is noticed but never loaded.</summary>
    private const int TextProbe = 4_097;

    private const string Changed = "change_revision>@after AND {0}.change_revision<=@upper";

    public required string Name { get; init; }
    public required IReadOnlyList<RelayKeyColumn> Keys { get; init; }
    /// <summary>Revision that orders the row. For a joined row it is the later of the joined revisions.</summary>
    public required string Revision { get; init; }
    public required string Select { get; init; }
    public required string From { get; init; }
    /// <summary>Rows changed after <c>@after</c>, plus older rows that a changed row refers to.</summary>
    public required string Where { get; init; }

    /// <summary>Reading order. A parent table comes before the tables whose rows refer to it.</summary>
    public static readonly IReadOnlyList<RelayTable> All =
    [
        new()
        {
            Name = "capture_sessions",
            Keys = [new("id", "s.id")],
            Revision = "s.change_revision",
            Select = $"""
                s.id,s.started_us,s.updated_us,s.stopped_us,{Text("s", "source", "process_status", "status", "computer_name")},
                s.packets,s.bytes,s.capture_lost,s.queue_lost,s.storage_lost,s.process_events_lost,s.telemetry_lost,
                s.truncated,s.malformed,s.unsupported,s.flow_limit,s.reassembly_limit,s.active_flows,s.buffered_bytes
                """,
            From = "cipherazzi.capture_sessions s",
            Where = $"""
                s.change_revision>@after
                OR EXISTS (SELECT 1 FROM cipherazzi.connections c WHERE c.run_id=s.id AND {In("c")})
                OR EXISTS (SELECT 1 FROM cipherazzi.endpoint_events e WHERE e.run_id=s.id AND {In("e")})
                """,
        },
        new()
        {
            Name = "certificates",
            Keys = [new("sha256", "p.sha256")],
            Revision = "p.change_revision",
            // The table also holds the certificate bytes. They are never selected.
            Select = $"p.sha256,{Json("p", "metadata_json")}",
            From = "cipherazzi.certificates p",
            Where = $"""
                p.change_revision>@after
                OR EXISTS (SELECT 1 FROM cipherazzi.connection_certificates l
                    JOIN cipherazzi.connections c ON c.run_id=l.run_id AND c.flow_id=l.flow_id
                    WHERE l.sha256=p.sha256 AND ({In("l")} OR {In("c")}))
                OR EXISTS (SELECT 1 FROM cipherazzi.endpoint_certificates x
                    JOIN cipherazzi.endpoint_events e ON e.id=x.event_id
                    WHERE x.sha256=p.sha256 AND {In("e")})
                """,
        },
        new()
        {
            Name = "connections",
            Keys = [new("id", "c.id", Numeric: true)],
            Revision = "c.change_revision",
            Select = $"""
                c.id,c.run_id,c.flow_id,{Text("s", "computer_name")},c.first_us,c.last_us,
                {Text("c", "source_address")},c.source_port,{Text("c", "destination_address")},c.destination_port,
                c.tls_version,{Text("c", "tls_name")},c.cipher_id,{Text("c", "cipher_name")},c.sni,{Text("c", "selected_alpn", "state", "group_name",
                "key_exchange", "encryption")},c.key_bits,{Text("c", "authentication", "certificate_sha256", "alert")},
                c.source_pid,{Text("c", "source_process", "source_path")},
                c.destination_pid,{Text("c", "destination_process", "destination_path")},
                {Text("c", "transport", "handshake_confirmation")},{Json("c", "crypto_json")}
                """,
            From = "cipherazzi.connections c LEFT JOIN cipherazzi.capture_sessions s ON s.id=c.run_id",
            Where = "c.change_revision>@after",
        },
        new()
        {
            Name = "endpoint_events",
            Keys = [new("id", "e.id")],
            Revision = "e.change_revision",
            Select = $"""
                e.id,e.run_id,{Text("s", "computer_name")},e.timestamp_us,{Text("e", "provider", "kind", "result", "peer")},e.port,
                {Text("e", "protocol", "cipher")},{Json("e", "detail_json")}
                """,
            From = "cipherazzi.endpoint_events e LEFT JOIN cipherazzi.capture_sessions s ON s.id=e.run_id",
            Where = "e.change_revision>@after",
        },
        new()
        {
            Name = "connection_certificates",
            Keys = [new("run_id", "l.run_id"), new("flow_id", "l.flow_id", Numeric: true), new("role", "l.role"), new("chain_index", "l.chain_index", Numeric: true)],
            // The record also carries the flow's server name and port, so a later flow change is a later revision of the use.
            Revision = "CASE WHEN c.change_revision>l.change_revision THEN c.change_revision ELSE l.change_revision END",
            Select = $"""
                l.run_id,l.flow_id,l.role,l.chain_index,l.sha256,c.first_us,c.sni,c.destination_port,
                CASE WHEN l.chain_index>0 THEN LEFT(p.metadata_json,{MaxJsonCharacters + 1}) END AS metadata_json
                """,
            From = """
                cipherazzi.connection_certificates l
                LEFT JOIN cipherazzi.connections c ON c.run_id=l.run_id AND c.flow_id=l.flow_id
                LEFT JOIN cipherazzi.certificates p ON p.sha256=l.sha256
                """,
            Where = "l.change_revision>@after OR c.change_revision>@after",
        },
        new()
        {
            Name = "endpoint_certificates",
            Keys = [new("event_id", "x.event_id"), new("sha256", "x.sha256")],
            // This table has no revision of its own. The Relay replaces the links whenever it replaces the report.
            Revision = "e.change_revision",
            Select = $"x.event_id,x.sha256,e.run_id,e.timestamp_us,{Text("e", "peer")},e.port,{Json("e", "detail_json")}",
            From = "cipherazzi.endpoint_certificates x JOIN cipherazzi.endpoint_events e ON e.id=x.event_id",
            Where = "e.change_revision>@after",
        },
    ];

    public static RelayTable? Find(string? name) => All.FirstOrDefault(t => t.Name == name);

    /// <summary>
    /// The page query. With <paramref name="resume"/> it continues strictly after the last row, compared on the
    /// revision and the full key, so rows that share a revision are neither skipped nor repeated.
    /// </summary>
    public string PageSql(bool resume)
    {
        var sql = new StringBuilder(2048);
        sql.Append("SELECT TOP (@take) ").Append(Revision).Append(" AS page_revision,").Append(Select)
            .Append("\nFROM ").Append(From)
            .Append("\nWHERE (").Append(Where).Append(")\nAND ").Append(Revision).Append("<=@upper");
        if (resume)
        {
            sql.Append("\nAND (").Append(Revision).Append(">@lastRevision");
            var equal = $"{Revision}=@lastRevision";
            for (var i = 0; i < Keys.Count; i++)
            {
                sql.Append(CultureInfo.InvariantCulture, $"\n OR ({equal} AND {Keys[i].Expression}>@key{i})");
                equal += string.Create(CultureInfo.InvariantCulture, $" AND {Keys[i].Expression}=@key{i}");
            }
            sql.Append(')');
        }
        // The plan must suit the actual window: a first read and an idle poll differ by orders of magnitude.
        return sql.Append("\nORDER BY page_revision,").AppendJoin(',', Keys.Select(k => k.Expression)).Append("\nOPTION (RECOMPILE)").ToString();
    }

    private static string In(string alias) => alias + "." + string.Format(CultureInfo.InvariantCulture, Changed, alias);
    private static string Text(string alias, params string[] columns) =>
        string.Join(',', columns.Select(c => string.Create(CultureInfo.InvariantCulture, $"LEFT({alias}.{c},{TextProbe}) AS {c}")));
    private static string Json(string alias, string column) =>
        string.Create(CultureInfo.InvariantCulture, $"LEFT({alias}.{column},{MaxJsonCharacters + 1}) AS {column}");
}
