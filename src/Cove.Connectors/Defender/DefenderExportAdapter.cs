using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Cove.Connectors.Abstractions;
using Cove.Connectors.Endpoints;
using Cove.Connectors.Parsing;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;

namespace Cove.Connectors.Defender;

/// <summary>
/// Reads software and certificates from Microsoft Defender Vulnerability Management: an advanced hunting result saved as CSV, or the
/// JSON of its export APIs. See docs/connectors/defender.md.
/// </summary>
public sealed partial class DefenderExportAdapter : IFileAdapter
{
    public const string Kind = "defender.vulnerability-export";
    private const string ExportedAt = "exportedAt";

    /// <summary>The columns as Microsoft documents them, with the spellings its own response examples use.</summary>
    private static readonly HashSet<string> Wanted = new(StringComparer.OrdinalIgnoreCase)
    {
        "DeviceName", "OSPlatform", "OSVersion", "OSDistribution", "SoftwareName", "SoftwareVersion",
        "Thumbprint", "SerialNumber", "SignatureAlgorithm", "KeySize", "keyLength", "IssueDate", "notBefore", "ExpirationDate", "notAfter", "SubjectType",
        // Looked at to leave a person's own certificates out. Never kept.
        "Path",
    };

    private static readonly AdapterDescriptor Descriptor = new()
    {
        Kind = Kind,
        AdapterVersion = "1.0.0",
        SupportedSchemaVersions = ["Advanced hunting CSV", "SoftwareInventoryByMachine JSON", "certificateAssessmentByMachine JSON"],
        AcceptedContentTypes = ["text/csv", "application/json"],
        RecordKinds = [RecordKinds.Asset, RecordKinds.Deployment, RecordKinds.EvidenceFact],
        EvidenceStates = [EvidenceState.Installed],
        IdStrategy = "DeviceName, then the product or the certificate's thumbprint. Revision is a digest of the kept fields.",
        DeletionSemantics = "none",
        MinimumPrivileges = "Read access to Defender Vulnerability Management, for the export only. Nothing connects to Defender.",
        HealthCheck = "Column check of every file. Freshness follows from exportedAt, which the person states.",
        FieldAllowlist = [.. Wanted.Except(["Path"])],
    };

    /// <summary>"WindowsServer2019" is written as one word in the export and as three everywhere else.</summary>
    [GeneratedRegex(@"(?<=[a-z])(?=[A-Z0-9])", RegexOptions.CultureInvariant)]
    private static partial Regex WordStart();

    /// <summary>The system, and not a program with its name such as an update assistant.</summary>
    [GeneratedRegex(@"^windows (server )?\d+( r2)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture)]
    private static partial Regex WindowsItself();

    public AdapterDescriptor Describe() => Descriptor;

    public IReadOnlyList<ConfigIssue> ValidateConfig(JsonElement? config) => ConfigCheck.Object(config, [ExportedAt], (_, value) =>
        Time(value) is null ? new ConfigIssue(ExportedAt, ErrorCodes.InvalidValue, "exportedAt must be a UTC time such as 2026-12-01T04:30:00Z.") : null);

    private static DateTimeOffset? Time(JsonElement value) =>
        value.ValueKind == JsonValueKind.String && SourceTime.TryParseIso(value.GetString()!, out var utc, out var offset) && offset is null ? utc : null;

    public async IAsyncEnumerable<AdapterRow> ReadAsync(Stream content, FileManifest manifest, AdapterLimits limits,
        long? resumeAfterOffset = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        // Neither form of the export says when it was made, and without that an old file could undo a new one.
        var at = manifest.Options is { ValueKind: JsonValueKind.Object } options && options.TryGetProperty(ExportedAt, out var stated) ? Time(stated) : null;
        if (at is null) throw new AdapterDocumentException(ErrorCodes.MissingField, "State when the file was exported: the option 'exportedAt', a UTC time ending in Z.");
        var csv = string.Equals(manifest.Format, "csv", StringComparison.OrdinalIgnoreCase) || (manifest.Format is null && manifest.ContentType?.StartsWith("text/csv", StringComparison.OrdinalIgnoreCase) == true);
        using var source = new BoundedByteSource(content, limits, manifest.ExpectedSha256);
        var run = new DocumentRun(manifest with { ExpectedRecords = null }, limits, resumeAfterOffset);
        var inventory = new MachineInventory("fingerprint: Defender gives a SHA-1 thumbprint and no SHA-256, so the certificate is recognized by its serial number and end date");
        long rows = 0;
        await foreach (var (row, locator, problem) in (csv ? CsvAsync(source, limits, cancellationToken) : JsonAsync(source, limits, cancellationToken)).ConfigureAwait(false))
        {
            rows++;
            if (MachineInventory.Take(run, locator, () => { if (problem is not null) throw problem; Read(inventory, row!, at.Value, locator); }) is { } refused) yield return refused;
        }
        if (manifest.ExpectedRecords is { } expected && rows < expected)
            throw new AdapterDocumentException(ErrorCodes.InterruptedTransfer, "The file contains fewer rows than its manifest states. The transfer was interrupted.");
        run.Complete(source);
        foreach (var row in MachineInventory.Give(run, inventory.Records())) yield return row;
    }

    /// <summary>The response of an export API with its rows under "value", several of them after each other, or the rows alone, one on each line.</summary>
    private static async IAsyncEnumerable<(Cells? Row, string Locator, RowRejectedException? Problem)> JsonAsync(BoundedByteSource source, AdapterLimits limits, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var cursor = new JsonStreamCursor(source, limits, severalDocuments: true);
        var recognized = false;
        for (var document = 1; await cursor.PeekAsync(cancellationToken).ConfigureAwait(false) is { } first; document++)
        {
            if (first != (byte)'{') throw Unknown();
            await cursor.ExpectAsync(JsonTokenType.StartObject, cancellationToken).ConfigureAwait(false);
            var alone = new Cells();
            var isResponse = false;
            while (await cursor.NextPropertyAsync(cancellationToken).ConfigureAwait(false) is { } property)
            {
                if (property == "value")
                {
                    isResponse = recognized = true;
                    await cursor.ExpectAsync(JsonTokenType.StartArray, cancellationToken).ConfigureAwait(false);
                    for (var index = 1; await cursor.NextValueAsync(cancellationToken).ConfigureAwait(false) is { } item; index++)
                        using (item)
                        {
                            Cells.RefusePrivateKey(item.RootElement.GetRawText());
                            var row = new Cells();
                            row.Add(item.RootElement, Wanted);
                            if (!Fits(row)) throw Unknown();
                            yield return (row, FormattableString.Invariant($"document:{document}/value[{index - 1}]"), null);
                        }
                    continue;
                }
                using var value = await cursor.NextValueAsync(cancellationToken).ConfigureAwait(false);
                Cells.RefusePrivateKey(value!.RootElement.GetRawText());
                alone.Add(property, value.RootElement.ValueKind switch { JsonValueKind.String => value.RootElement.GetString(), JsonValueKind.Number => value.RootElement.GetRawText(), _ => null }, Wanted);
            }
            if (isResponse) continue;
            if (!Fits(alone)) throw Unknown();
            recognized = true;
            yield return (alone, FormattableString.Invariant($"document:{document}"), null);
        }
        if (!recognized) throw Unknown();
    }

    private static async IAsyncEnumerable<(Cells? Row, string Locator, RowRejectedException? Problem)> CsvAsync(BoundedByteSource source, AdapterLimits limits, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var reader = new BoundedCsvReader(source, limits);
        var header = await reader.ReadRecordAsync(cancellationToken).ConfigureAwait(false);
        var names = header?.Fields.Select(f => f.Trim()).ToList() ?? [];
        var shape = new Cells();
        foreach (var name in names) shape.Add(name, null, Wanted);
        if (header?.ErrorCode is not null || !Fits(shape)) throw Unknown();
        if (shape.Columns.Count != names.Count) throw new AdapterDocumentException(ErrorCodes.MalformedDocument, "The CSV header repeats a column.");
        while (await reader.ReadRecordAsync(cancellationToken).ConfigureAwait(false) is { } record)
        {
            if (record.IsBlank) continue;
            var locator = $"line:{record.Line}";
            if (record.ErrorCode is null && record.Fields.Count != names.Count && !record.Terminated)
                throw new AdapterDocumentException(ErrorCodes.InterruptedTransfer, "The final CSV record is incomplete. The transfer was interrupted.");
            if (record.ErrorCode is not null || record.Fields.Count != names.Count)
            {
                yield return (null, locator, new RowRejectedException(record.ErrorCode ?? ErrorCodes.MalformedRow, "The CSV record cannot be read, or does not have the same number of columns as the header."));
                continue;
            }
            var row = new Cells();
            for (var i = 0; i < names.Count; i++)
            {
                Cells.RefusePrivateKey(record.Fields[i]);
                row.Add(names[i], record.Fields[i], Wanted);
            }
            yield return (row, locator, null);
        }
    }

    private static bool Fits(Cells row) => row.Columns.Contains("DeviceName") && (row.Columns.Contains("OSPlatform") || row.Columns.Contains("SoftwareName") || row.Columns.Contains("Thumbprint"));

    private static AdapterDocumentException Unknown() =>
        new(ErrorCodes.MalformedDocument, "The file is not one of the exports in the guide. It needs the column DeviceName, with SoftwareName, OSPlatform or Thumbprint.");

    private static void Read(MachineInventory inventory, Cells row, DateTimeOffset at, string locator)
    {
        var device = row["DeviceName"];
        inventory.Note(device, at, row, locator);
        if (row["Thumbprint"] is { } print)
        {
            // Authorities come with the system by the hundred, and a certificate in a person's own store is about the person.
            if (row["SubjectType"] == "CA" || row["Path"]?.StartsWith("LocalMachine", StringComparison.OrdinalIgnoreCase) == false) return;
            var size = row["KeySize", "keyLength"];
            inventory.Certificate(device, at, row, locator, print,
            [
                ("serialNumber", MachineInventory.Serial(row["SerialNumber"])),
                ("notBefore", Date(row["IssueDate", "notBefore"])), ("notAfter", Date(row["ExpirationDate", "notAfter"])),
                // Defender names the method of the issuer's signature. It does not name the method of the certificate's own key.
                ("keyAlgorithm", null), ("keySize", size == "0" ? null : size), ("signatureAlgorithm", row["SignatureAlgorithm"]),
            ]);
            return;
        }
        // On Linux the platform is only "Linux"; the distribution names the system.
        if ((row["OSDistribution"] ?? row["OSPlatform"]) is { } system)
            inventory.Install(device, at, row, locator, "os", new Software(WordStart().Replace(system, " "), "os", System: true), row["OSVersion"]);
        if (row["SoftwareName"] is not { } name) return;
        // The names follow the CPE list: lower case, with underscores for spaces.
        var plain = name.Replace('_', ' ');
        var known = MachineInventory.Known(plain == "http server" ? "Apache HTTP Server" : plain);
        if (known is { System: true } && !WindowsItself().IsMatch(plain)) known = null;
        inventory.Install(device, at, row, locator, known?.System == true ? "os" : $"{name}/{row["SoftwareVersion"]}", known, row["SoftwareVersion"]);
    }

    /// <summary>The start of the calendar stands for "not stated". A time without a zone is not guessed.</summary>
    private static string? Date(string? text) => text is not null && SourceTime.TryParseIso(text, out var utc, out _) && utc.Year > 1 ? MachineInventory.Utc(utc) : null;
}
