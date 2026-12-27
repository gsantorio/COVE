using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Cove.Offline;

/// <summary>The registered source the evidence came from, and a free-text label for people.</summary>
public sealed record PackageOrigin
{
    /// <summary>Source instance code. Applies to every file that does not state its own.</summary>
    public required string SourceCode { get; init; }
    public required string Label { get; init; }
}

/// <summary>One COVE instance and the site in it. Compared exactly, without wildcards.</summary>
public sealed record PackageDestination
{
    public required string Instance { get; init; }
    public required string Site { get; init; }
}

public sealed record PackageSigning
{
    public required string KeyId { get; init; }
    public required string Algorithm { get; init; }
}

public sealed record PackageFile
{
    /// <summary>Entry name in the container, always below <c>files/</c>.</summary>
    public required string Path { get; init; }
    public required string AdapterKind { get; init; }
    /// <summary>Schema of the file, for example <c>cove.cmdb-snapshot/1</c>, when the sender knows it.</summary>
    public string? SchemaVersion { get; init; }
    /// <summary>Overrides <see cref="PackageOrigin.SourceCode"/> for this file.</summary>
    public string? SourceCode { get; init; }
    /// <summary>What the sender counted. The verifier does not parse files, so the importer must compare it.</summary>
    public required int RecordCount { get; init; }
    public required long Length { get; init; }
    /// <summary>Lower-case hex.</summary>
    public required string Sha256 { get; init; }
}

/// <summary>The signed statement about a package: <c>contracts/schemas/cove.offline-package-1.schema.json</c>.</summary>
public sealed record PackageManifest
{
    public const string SchemaId = "cove.offline-package/1";
    public const string EntryName = "manifest.json";
    public const string SignatureEntryName = "manifest.sig";

    public required string Schema { get; init; }
    public required Guid PackageId { get; init; }
    /// <summary>Code of the site the evidence was collected at.</summary>
    public required string Site { get; init; }
    public required PackageOrigin Origin { get; init; }
    public required PackageDestination Destination { get; init; }
    [JsonConverter(typeof(UtcTimestampConverter))]
    public required DateTimeOffset CreatedAt { get; init; }
    public required PackageSigning Signing { get; init; }
    public required IReadOnlyList<PackageFile> Files { get; init; }
}

/// <summary>ISO 8601 with a literal <c>Z</c>, so a local time or an offset is never mistaken for UTC.</summary>
public sealed class UtcTimestampConverter : JsonConverter<DateTimeOffset>
{
    public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType == JsonTokenType.String && reader.GetString() is { } text && text.EndsWith('Z')
        && DateTimeOffset.TryParseExact(text, "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var value)
            ? value
            : throw new JsonException("A UTC timestamp is required.");

    public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", CultureInfo.InvariantCulture));
}

internal static class OfflineJson
{
    /// <summary>Unknown members, duplicate members, nulls and missing members are errors.</summary>
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerOptions.Strict)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        MaxDepth = 8,
        WriteIndented = true,
    };
}
