namespace Cove.Connectors.CycloneDx;

/// <summary>What the caller decides about a derived BOM.</summary>
/// <param name="TargetSpecVersion">"1.6" or "1.7".</param>
/// <param name="IdentitySeed">Unique per export, for example the export job ID. The same seed and source give the same serial number.</param>
/// <param name="CreatedAt">Creation time of the derived BOM.</param>
/// <param name="Places">By bom-ref, where COVE itself found a component. An imported BOM has none: its own evidence is not kept.</param>
/// <param name="Tool">What wrote the document, when it is COVE's own and not derived from an imported one.</param>
public sealed record ExportOptions(string TargetSpecVersion, string IdentitySeed, DateTimeOffset CreatedAt, IReadOnlyDictionary<string, IReadOnlyList<BomPlace>>? Places = null, string? Tool = null);

/// <summary>One place of a component: a file, with a line and a few words where they are known. Written as evidence.occurrences.</summary>
public sealed record BomPlace(string Location, int? Line = null, string? Context = null);

/// <summary>One difference between the source and the derived BOM. <paramref name="Loss"/> marks content that is gone.</summary>
public sealed record ExportNote(string Code, bool Loss, string? BomRef, string Detail);

public static class ExportCodes
{
    /// <summary>The derived BOM has its own serial number and starts at version 1.</summary>
    public const string IdentityMinted = "identityMinted";
    public const string SignatureDropped = "signatureDropped";
    /// <summary>Noted by the import: left out then, or uncertain.</summary>
    public const string NotedAtImport = "notedAtImport";
    /// <summary>Fewer components or dependency entries are available than the source document had.</summary>
    public const string RecordsMissing = "recordsMissing";
    public const string BomRefMinted = "bomRefMinted";
    public const string ParentMissing = "parentMissing";
    public const string RootMissing = "rootMissing";
    public const string UnresolvedReference = "unresolvedReference";
    /// <summary>The component had no permitted JSON and was rebuilt from its record fields.</summary>
    public const string RebuiltFromFields = "rebuiltFromFields";
    public const string FieldNotInTarget = "fieldNotInTarget";
    public const string ValueChanged = "valueChanged";
    public const string DeprecatedInTarget = "deprecatedInTarget";
}

public sealed record ExportReport
{
    public required string SourceSpecVersion { get; init; }
    public required string TargetSpecVersion { get; init; }
    public required string SerialNumber { get; init; }
    public required int ComponentCount { get; init; }
    public required int DependencyCount { get; init; }
    public required IReadOnlyList<ExportNote> Notes { get; init; }
    public IEnumerable<ExportNote> Losses => Notes.Where(n => n.Loss);
}

/// <summary>A schema-valid CycloneDX JSON document in UTF-8, and what changed on the way.</summary>
public sealed record BomExport(byte[] Json, ExportReport Report);

/// <summary>The records cannot be exported. The message is safe to show.</summary>
public sealed class BomExportException(string safeMessage) : Exception(safeMessage);
