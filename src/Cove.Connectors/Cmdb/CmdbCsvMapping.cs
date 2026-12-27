using System.Buffers;
using System.Text.Json;
using Cove.Connectors.Parsing;

namespace Cove.Connectors.Cmdb;

/// <param name="Column">Exact CSV header.</param>
/// <param name="Field">Native field of the JSON row, or "field.value" / "field.display_value" for a reference.</param>
/// <param name="Type">text, list (semicolon separated) or endpoints (semicolon separated host:port/transport/protocol).</param>
public sealed record CsvColumn(string Column, string Field, string Type = "text", bool Required = false);

/// <summary>
/// Version 1 of the CSV column mapping. The published copy is contracts/csv/cove.cmdb-csv-1.mapping.json, and a
/// contract test keeps the two identical. Mappings are data; nothing in a CSV file is ever evaluated.
/// </summary>
public static class CmdbCsvMapping
{
    public const string Version = "cove.cmdb-csv/1";

    private static readonly CsvColumn[] Revision = [new("sys_updated_on", "sys_updated_on"), new("sys_mod_count", "sys_mod_count")];
    private static readonly CsvColumn[] Ownership =
    [
        new("owned_by", "owned_by.value"), new("owned_by_name", "owned_by.display_value"),
        new("support_group", "support_group.value"), new("support_group_name", "support_group.display_value"),
    ];
    private static readonly CsvColumn[] Site = [new("location", "location"), new("u_site", "u_site")];

    public static readonly IReadOnlyDictionary<string, IReadOnlyList<CsvColumn>> Tables = new Dictionary<string, IReadOnlyList<CsvColumn>>(StringComparer.Ordinal)
    {
        ["cmdb_ci_business_app"] =
        [
            new("sys_id", "sys_id", Required: true), new("name", "name", Required: true), new("sys_class_name", "sys_class_name"),
            new("used_for", "used_for"), new("install_status", "install_status"), new("business_criticality", "business_criticality"),
            new("u_high_value", "u_high_value"), new("u_data_sensitivity_end_date", "u_data_sensitivity_end_date"),
            .. Ownership, .. Site, .. Revision,
        ],
        ["cmdb_ci_service"] =
        [
            new("sys_id", "sys_id", Required: true), new("name", "name", Required: true), new("u_business_app", "u_business_app"),
            new("used_for", "used_for"), new("install_status", "install_status"), new("business_criticality", "business_criticality"),
            .. Ownership, .. Site, .. Revision,
        ],
        ["cmdb_ci"] =
        [
            new("sys_id", "sys_id", Required: true), new("name", "name", Required: true), new("sys_class_name", "sys_class_name"),
            new("fqdn", "fqdn"), new("ip_address", "ip_address"), new("os", "os"), new("u_client_group", "u_client_group"),
            new("u_business_app", "u_business_app"), new("u_endpoints", "u_endpoints", "endpoints"), .. Site, .. Revision,
        ],
        ["cmdb_sam_sw_install"] =
        [
            new("sys_id", "sys_id", Required: true), new("installed_on", "installed_on", Required: true),
            new("display_name", "display_name", Required: true), new("version", "version"), new("publisher", "publisher"),
            new("u_process_names", "u_process_names", "list"), new("u_artifact_sha256", "u_artifact_sha256", "text"), .. Revision,
        ],
        ["cmdb_rel_ci"] =
        [
            new("sys_id", "sys_id", Required: true), new("parent", "parent", Required: true), new("child", "child", Required: true),
            new("type", "type", Required: true), .. Revision,
        ],
        ["service_segments"] =
        [
            new("service", "service", Required: true), new("sequence", "sequence", Required: true), new("name", "name", Required: true),
            new("initiator_ci", "initiator_ci"), new("initiator_client_group", "initiator_client_group"),
            new("target_ci", "target_ci", Required: true), new("target_hostname", "target_hostname"),
            new("target_port", "target_port", Required: true), new("target_transport", "target_transport", Required: true),
            new("target_protocol", "target_protocol"), new("customer_responsibility", "customer_responsibility"),
            new("provider_responsibility", "provider_responsibility"), .. Revision,
        ],
    };

    /// <summary>Rebuilds the JSON row shape from one CSV record, so both formats share one validated mapping.</summary>
    internal static JsonDocument ToRow(IReadOnlyList<(CsvColumn Column, int Index)> positions, IReadOnlyList<string> fields)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            foreach (var group in positions.GroupBy(p => p.Column.Field.Split('.')[0], StringComparer.Ordinal))
            {
                var cells = group.Select(p => (p.Column, Text: fields[p.Index].Trim())).Where(c => c.Text.Length > 0).ToList();
                if (cells.Count == 0) continue;
                json.WritePropertyName(group.Key);
                if (cells[0].Column.Field.Contains('.'))
                {
                    json.WriteStartObject();
                    foreach (var (column, text) in cells) json.WriteString(column.Field[(group.Key.Length + 1)..], text);
                    json.WriteEndObject();
                }
                else if (cells[0].Column.Type == "text") json.WriteStringValue(cells[0].Text);
                else
                {
                    json.WriteStartArray();
                    foreach (var item in cells[0].Text.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                        if (cells[0].Column.Type == "list") json.WriteStringValue(item);
                        else WriteEndpoint(json, item, cells[0].Column.Column);
                    json.WriteEndArray();
                }
            }
            json.WriteEndObject();
        }
        return JsonDocument.Parse(buffer.WrittenMemory);
    }

    private static void WriteEndpoint(Utf8JsonWriter json, string item, string field)
    {
        var parts = item.Split('/');
        var colon = parts[0].LastIndexOf(':');
        if (parts.Length is < 2 or > 3 || colon < 0) throw RowRejectedException.Invalid(field, "is not host:port/transport/protocol");
        json.WriteStartObject();
        json.WriteString("hostname", parts[0][..colon]);
        json.WriteString("port", parts[0][(colon + 1)..]);
        json.WriteString("transport", parts[1]);
        if (parts.Length == 3) json.WriteString("protocol", parts[2]);
        json.WriteEndObject();
    }
}
