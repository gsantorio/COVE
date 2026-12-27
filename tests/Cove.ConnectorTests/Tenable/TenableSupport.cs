using System.Net;
using System.Text;
using System.Text.Json;
using Cove.Connectors.Abstractions;
using Cove.Connectors.Tenable;
using Cove.Domain.Normalized;

namespace Cove.ConnectorTests.Tenable;

internal static class TenableFixtures
{
    public const string Planted = "PLANTED";
    public static readonly JsonElement Expected = JsonDocument.Parse(Text("expected.json")).RootElement;
    public static readonly string ScanId = Expected.GetProperty("scanId").GetString()!;
    public static readonly DateTimeOffset ScanStart = new(2026, 12, 1, 3, 0, 0, TimeSpan.Zero);

    public static string Text(string path) => File.ReadAllText(Repo.Fixture("tenable/" + path));
    public static bool IsAttachment(string path) => path.EndsWith(".json", StringComparison.Ordinal);

    public static FileManifest Association() => new() { SourceCode = "test", Options = Expected.GetProperty("attachmentOptions") };

    public static async Task<List<AdapterRow>> Read(string path, FileManifest? manifest = null, long? resumeAfter = null)
    {
        await using var file = File.OpenRead(Repo.Fixture("tenable/" + path));
        IFileAdapter adapter = IsAttachment(path) ? new CipherInventoryAttachmentAdapter() : new NessusXmlAdapter();
        return await adapter.ReadAll(file, manifest ?? (IsAttachment(path) ? Association() : null), resumeAfter: resumeAfter);
    }

    /// <summary>A minimal report with one host. Property and item markup is inserted as given.</summary>
    public static string Report(string items, string? properties = null, string? name = "scan", string policy = "") =>
        $"<NessusClientData_v2>{policy}<Report{(name is null ? "" : $" name=\"{name}\"")}><ReportHost name=\"198.51.100.9\"><HostProperties>" +
        (properties ?? "<tag name=\"HOST_START_TIMESTAMP\">1796094000</tag>") + $"</HostProperties>{items}</ReportHost></Report></NessusClientData_v2>";

    public static string Item(string plugin, string body = "", string port = "443") =>
        $"<ReportItem port=\"{port}\" svc_name=\"www\" protocol=\"tcp\" severity=\"0\" pluginID=\"{plugin}\" pluginName=\"n\" pluginFamily=\"General\">{body}</ReportItem>";

    public static List<T> Records<T>(this IEnumerable<AdapterRow> rows) where T : NormalizedRecord => [.. rows.Select(r => r.Record).OfType<T>()];

    /// <summary>Everything the pipeline could store or show for these rows.</summary>
    public static string Dump(IEnumerable<AdapterRow> rows) => string.Concat(rows.Select(r =>
        (r.Record is null ? "" : Canonical.Serialize(r.Record)) + JsonSerializer.Serialize(r.Rejection, Canonical.Json) + r.RowLocator));
}

/// <summary>A Security Center stand-in. It honors paging, records every request and can be told to misbehave.</summary>
internal sealed class SecurityCenterStub : HttpMessageHandler
{
    public const string AccessKey = "0000synthetic0access0key00000000";
    public const string SecretKey = "0000synthetic0secret0key00000000";

    public sealed record Request(HttpMethod Method, string PathAndQuery, string? ApiKey, JsonElement? Body);

    public List<Request> Requests { get; } = [];
    public Dictionary<string, List<JsonElement>> Results { get; } = new()
    {
        ["cumulative"] = Rows("cumulative"),
        ["patched"] = Rows("patched"),
    };
    public string ScanResults { get; set; } = TenableFixtures.Text("security-center/scan-results.json");
    /// <summary>Runs first. A non-null answer replaces the normal one.</summary>
    public Func<Request, HttpResponseMessage?> Intercept { get; set; } = _ => null;
    public Func<string, HttpResponseMessage> Attachment { get; set; } = _ => Ok(TenableFixtures.Text("payroll/payroll-443.cipher-inventory.json"));

    public static HttpResponseMessage Ok(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    public static List<JsonElement> Rows(string kind) =>
        [.. JsonDocument.Parse(TenableFixtures.Text($"security-center/analysis-{kind}.json")).RootElement.GetProperty("response").GetProperty("results").EnumerateArray()];

    public static JsonElement Change(JsonElement row, params (string Name, object? Value)[] changes)
    {
        var copy = JsonSerializer.Deserialize<Dictionary<string, object?>>(row.GetRawText())!;
        foreach (var (name, value) in changes) copy[name] = value;
        return JsonSerializer.SerializeToElement(copy);
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage message, CancellationToken cancellationToken)
    {
        var body = message.Content is null ? (JsonElement?)null
            : JsonDocument.Parse(await message.Content.ReadAsStringAsync(cancellationToken)).RootElement;
        var request = new Request(message.Method, message.RequestUri!.PathAndQuery,
            message.Headers.TryGetValues("x-apikey", out var key) ? string.Join(',', key) : null, body);
        Requests.Add(request);
        if (Intercept(request) is { } replacement) return replacement;
        if (request.ApiKey != $"accesskey={AccessKey}; secretkey={SecretKey};") return new HttpResponseMessage(HttpStatusCode.Forbidden);
        if (request.PathAndQuery.Contains("/attachment/", StringComparison.Ordinal)) return Attachment(request.PathAndQuery);
        if (request.PathAndQuery.StartsWith("/rest/scanResult?", StringComparison.Ordinal)) return Ok(ScanResults);
        if (request.PathAndQuery != "/rest/analysis" || request.Method != HttpMethod.Post) return new HttpResponseMessage(HttpStatusCode.NotFound);

        var query = body!.Value.GetProperty("query");
        var filters = query.GetProperty("filters").EnumerateArray().ToDictionary(f => f.GetProperty("filterName").GetString()!, f => f.GetProperty("value"));
        var repository = filters["repository"].GetProperty("id").GetInt64().ToString();
        var plugins = filters["pluginID"].GetString()!.Split(',');
        var rows = Results[query.GetProperty("sourceType").GetString()!]
            .Where(r => plugins.Contains(r.GetProperty("pluginID").GetString()) && r.GetProperty("repository").GetProperty("id").GetString() == repository).ToList();
        int start = query.GetProperty("startOffset").GetInt32(), end = query.GetProperty("endOffset").GetInt32();
        var page = rows.Skip(start).Take(end - start).ToList();
        return Ok(JsonSerializer.Serialize(new
        {
            type = "regular",
            response = new { totalRecords = rows.Count.ToString(), returnedRecords = page.Count, startOffset = $"{start}", endOffset = $"{end}", results = page },
            error_code = 0,
            error_msg = "",
        }));
    }
}

internal sealed class FixedClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;
    public override DateTimeOffset GetUtcNow() => Now;
}
