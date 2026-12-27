using System.Globalization;

namespace Cove.Reporting.Writers;

/// <summary>The metadata as readable lines for people, shared by the PDF closing section and the first XLSX sheet.</summary>
internal static class ReportText
{
    internal static IReadOnlyList<(string Label, string Value)> About(ReportMetadata m)
    {
        static string When(DateTimeOffset? t) => t is { } v ? ReportWords.Time(v) : "none recorded";
        var lines = new List<(string, string)> { ("Report", $"{m.Title} ({m.ReportId})") };
        if (m.Notice is not null) lines.Add(("Notice", m.Notice));
        lines.AddRange(
        [
            ("Site", $"{m.Site.Name} ({m.Site.Code})"),
            ("Period", $"{When(m.Window.From)} to {When(m.Window.To)}, end not included"),
            ("Data known by", ReportWords.Time(m.DataCutoff)),
            ("Timezone", m.Window.Timezone),
            ("Newest connection known", When(m.LatestObservationAt)),
            ("Newest delivery known", When(m.LatestIngestAt)),
        ]);
        if (m.BaselineSnapshotId is not null) lines.Add(("Baseline snapshot", m.BaselineSnapshotId));
        if (m.SnapshotId is not null) lines.Add(("Snapshot", m.SnapshotId));
        lines.Add(("Filters applied", m.Filters.Count == 0 ? "none" : string.Join("; ", m.Filters.Select(f => f.Key + " = " + f.Value))));
        lines.Add(("Level of detail", m.Audience == ReportAudience.Aggregate ? "Summary, no single records" : "Single records"));
        lines.Add(("Version of the method list", m.RegistryVersion));
        if (m.Policies.Count == 0) lines.Add(("Policy", "No policy is switched on."));
        foreach (var p in m.Policies) lines.Add(("Policy", $"{p.Name} ({p.Profile}) version {p.Version.ToString(CultureInfo.InvariantCulture)}{(p.Fictional ? ", an example, not a real obligation" : "")}"));
        if (m.Exclusions.Count == 0) lines.Add(("System taken out", "none"));
        foreach (var e in m.Exclusions) lines.Add(("System taken out", $"{e.System}, approval {e.ApprovalReference ?? "not recorded"}, expires {When(e.ExpiresAt)}"));
        lines.Add(("Which date the figures are from", m.StateBasis));
        foreach (var t in m.Truncated) lines.Add(("Incomplete table", t));
        lines.Add(("Requested by", $"{m.RequestedBy} at {ReportWords.Time(m.RequestedAt)}"));
        lines.Add(("Generated", $"{ReportWords.Time(m.GeneratedAt)} by {m.Generator}"));
        return lines;
    }

    /// <summary>The last part of every report for people: where the figures came from.</summary>
    internal static TableSection Sources(ReportMetadata m) => new("dataSources", "Appendix: data sources", "Every data source of the site, as it stood when the report was made. Tested with says whether the reader for that product was tried on the live product or only on sample files.",
        [new("name", "Data source", 2.6), new("status", "Status", 1), new("lastGoodRunAt", "Last good run", 1.3), new("mapping", "Read as", 1.9), new("verification", "Tested with", 1.1), new("sourceCode", "Code", 1.9)],
        [.. m.Sources.Select(s => new object?[] { s.Name, s.Status, s.LastGoodRunAt is { } t ? t : "Never", $"{s.AdapterKind} {s.AdapterVersion}", s.Verification, s.Code })], m.Sources.Count);

    internal static string Cut(string title, int shown, int total) => string.Create(CultureInfo.InvariantCulture, $"{title}: {shown} of {total} rows are included.");
}
