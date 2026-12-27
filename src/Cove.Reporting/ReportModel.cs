using System.Text.Encodings.Web;
using System.Text.Json;
using Cove.Data.Queries;

namespace Cove.Reporting;

public sealed record ReportSource(string Code, string Name, string AdapterKind, string AdapterVersion, string Status, string Verification, DateTimeOffset? LastGoodRunAt);
public sealed record ReportPolicy(string Profile, string Name, int Version, Guid VersionId, bool Fictional);
public sealed record ReportExclusion(string System, string? ApprovalReference, DateTimeOffset? EffectiveFrom, DateTimeOffset? ExpiresAt);

/// <summary>What a reader needs to judge and reproduce a report. Written into every file and into the job row.</summary>
public sealed record ReportMetadata
{
    public const string SchemaId = "cove.report-metadata/1";
    public string Schema { get; init; } = SchemaId;
    public required string ReportId { get; init; }
    public required string Kind { get; init; }
    public required string Title { get; init; }
    public required string Format { get; init; }
    public required SiteRef Site { get; init; }
    /// <summary>Observation window (from inclusive, to exclusive), the as-of instant of the scope, and the timezone.</summary>
    public required WindowDto Window { get; init; }
    public required DateTimeOffset DataCutoff { get; init; }
    public DateTimeOffset? LatestObservationAt { get; init; }
    public DateTimeOffset? LatestIngestAt { get; init; }
    public string? SnapshotId { get; init; }
    public string? BaselineSnapshotId { get; init; }
    public required string Audience { get; init; }
    public required IReadOnlyDictionary<string, string> Filters { get; init; }
    /// <summary>Every registered source with its adapter (mapping) version and last good run.</summary>
    public required IReadOnlyList<ReportSource> Sources { get; init; }
    public required IReadOnlyList<ReportPolicy> Policies { get; init; }
    public required string RegistryVersion { get; init; }
    public required IReadOnlyList<ReportExclusion> Exclusions { get; init; }
    /// <summary>Which parts are reproduced as of the cutoff and which show the state when the report was generated.</summary>
    public required string StateBasis { get; init; }
    public required string RequestedBy { get; init; }
    public required DateTimeOffset RequestedAt { get; init; }
    public required DateTimeOffset GeneratedAt { get; init; }
    public string Generator { get; init; } = GeneratorName;
    /// <summary>"synthetic demo data" in a demo environment; null otherwise.</summary>
    public string? Notice { get; init; }
    /// <summary>Tables that reached a row limit. Empty when nothing was left out.</summary>
    public IReadOnlyList<string> Truncated { get; init; } = [];

    public static string GeneratorName { get; } = "Cove.Reporting " + (typeof(ReportMetadata).Assembly.GetName().Version?.ToString(3) ?? "0.0.0");
}

/// <param name="Below">Long text: a PDF prints it under the row, over the full width, and only when there is some.</param>
public sealed record ReportColumn(string Key, string Header, double Weight = 1, bool Below = false);
/// <param name="Text">Shown to people in place of the value when the value alone would mislead.</param>
public sealed record ReportMetric(string Key, string Label, object? Value, string? Text = null);

public abstract record ReportSection(string Key, string Title, string? Note);
/// <summary>Named numbers of one metric. Different metrics are different sections; nothing is blended.</summary>
public sealed record MetricSection(string Key, string Title, string? Note, IReadOnlyList<ReportMetric> Metrics) : ReportSection(Key, Title, Note);
/// <summary>Rows of one list. <paramref name="Total"/> exceeds the row count when a limit cut the list; that is always stated.</summary>
public sealed record TableSection(string Key, string Title, string? Note, IReadOnlyList<ReportColumn> Columns, IReadOnlyList<object?[]> Rows, int Total) : ReportSection(Key, Title, Note);

/// <summary>The one page a leader reads. Everything on it is already worded; the figures behind it are in the sections that follow.</summary>
public sealed record FrontPageSection(string Key, string Title, string? Note, string Headline, string HeadlineNote, IReadOnlyList<FrontPagePart> Parts, IReadOnlyList<FrontPageItem> Items, IReadOnlyList<string> NotKnown, IReadOnlyList<string> Limits)
    : ReportSection(Key, Title, Note);
public sealed record FrontPagePart(string Label, int Count);
public sealed record FrontPageItem(string Key, string Label, string Value, IReadOnlyList<string> Details);

/// <summary><paramref name="RowCount"/> counts the rows of the report's principal list, or is null for a summary.</summary>
public sealed record ReportDocument(ReportMetadata Metadata, IReadOnlyList<ReportSection> Sections, int? RowCount);

public static class ReportJson
{
    /// <summary>Nulls are written, so an absent value is visibly unknown. LF line endings on every platform.</summary>
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.Default,
    };
}
