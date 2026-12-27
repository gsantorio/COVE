using System.Text.Json;

namespace Cove.Offline;

/// <summary>Raised inside the library when a package breaks a rule. Messages are safe to show and to log.</summary>
internal sealed class PackageRejectedException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>Syntax rules for names and manifests, shared by the builder and the verifier.</summary>
internal static class PackageRules
{
    public const string FilesPrefix = "files/";
    private const int MaxPathLength = 240;

    /// <summary>Letters, digits, '-' and '_', as COVE requires of source codes.</summary>
    public static bool IsCode(string? value) =>
        value is { Length: > 0 and <= 64 } && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    public static bool IsKeyId(string? value) => IsToken(value, 128);

    /// <summary>A name for an adapter kind, algorithm or schema version.</summary>
    public static bool IsToken(string? value, int maxLength) =>
        value is { Length: > 0 } && value.Length <= maxLength && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '/');

    /// <summary>
    /// Accepts only names that mean the same file on every platform. A narrow character set rules out separators, drive letters,
    /// alternate streams, control characters and Unicode look-alikes in one step.
    /// </summary>
    public static void RequireSafeEntryName(string name)
    {
        var safe = name.Length is > 0 and <= MaxPathLength && name.Split('/').All(IsSafeSegment);
        if (!safe) throw new PackageRejectedException(FailureCodes.PathUnsafe, "An entry name is absolute, leaves its folder or uses characters that are not allowed.");
    }

    public static void RequireSafeFilePath(string path)
    {
        RequireSafeEntryName(path);
        if (!path.StartsWith(FilesPrefix, StringComparison.Ordinal))
            throw new PackageRejectedException(FailureCodes.EntryOutsideFiles, "An entry lies outside the files folder.");
    }

    /// <summary>Refuses names that differ only by case, and a name that is also the folder of another.</summary>
    public static void RequireDistinct(IEnumerable<string> names)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in names)
            if (!seen.Add(name)) throw Duplicate();
        foreach (var name in seen)
            for (var slash = name.IndexOf('/'); slash > 0; slash = name.IndexOf('/', slash + 1))
                if (seen.Contains(name[..slash])) throw Duplicate();

        static PackageRejectedException Duplicate() => new(FailureCodes.DuplicateName, "Two entries have the same name, ignoring case.");
    }

    /// <summary>Reads only the key ID and algorithm. This is all that is taken from a manifest before its signature is checked.</summary>
    public static PackageSigning ReadSigning(byte[] manifest)
    {
        try
        {
            using var document = JsonDocument.Parse(manifest, new JsonDocumentOptions { MaxDepth = OfflineJson.Options.MaxDepth, AllowDuplicateProperties = false });
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("signing", out var signing)
                && signing.Deserialize<PackageSigning>(OfflineJson.Options) is { } value
                && IsKeyId(value.KeyId) && IsToken(value.Algorithm, 64))
                return value;
        }
        catch (JsonException) { }
        throw Invalid("The manifest does not name a signing key and algorithm.");
    }

    public static PackageManifest ReadManifest(byte[] bytes, PackageLimits limits)
    {
        PackageManifest? manifest;
        try
        {
            using (var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = OfflineJson.Options.MaxDepth, AllowDuplicateProperties = false }))
            {
                if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("schema", out var schema)
                    || schema.ValueKind != JsonValueKind.String || schema.GetString() != PackageManifest.SchemaId)
                    throw new PackageRejectedException(FailureCodes.SchemaUnsupported, "The manifest is not a cove.offline-package/1 document.");
            }
            manifest = JsonSerializer.Deserialize<PackageManifest>(bytes, OfflineJson.Options);
        }
        catch (JsonException)
        {
            // The parser's message can quote the document, so it is not passed on.
            throw Invalid("The manifest does not match its schema.");
        }
        if (manifest is null) throw Invalid("The manifest is empty.");
        Validate(manifest, limits);
        return manifest;
    }

    public static void Validate(PackageManifest manifest, PackageLimits limits)
    {
        if (manifest.PackageId == Guid.Empty) throw Invalid("The package ID is empty.");
        if (!IsCode(manifest.Site)) throw Invalid("The site code is not valid.");
        if (!IsCode(manifest.Origin.SourceCode)) throw Invalid("The origin source code is not valid.");
        if (manifest.Origin.Label.Length is 0 or > 200 || manifest.Origin.Label.Any(char.IsControl)) throw Invalid("The origin label is not valid.");
        if (!IsCode(manifest.Destination.Instance) || !IsCode(manifest.Destination.Site)) throw Invalid("The destination is not valid.");
        if (!IsKeyId(manifest.Signing.KeyId) || !IsToken(manifest.Signing.Algorithm, 64)) throw Invalid("The signing key ID or algorithm is not valid.");
        if (manifest.Files.Count == 0 || manifest.Files.Any(f => f is null)) throw Invalid("The manifest lists no files.");
        if (manifest.Files.Count > limits.MaxFiles) throw new PackageRejectedException(FailureCodes.TooManyFiles, "The manifest lists more files than allowed.");

        long total = 0;
        foreach (var file in manifest.Files)
        {
            RequireSafeFilePath(file.Path);
            if (!IsToken(file.AdapterKind, 100)) throw Invalid("A file has no valid adapter kind.");
            if (file.SchemaVersion is not null && !IsToken(file.SchemaVersion, 100)) throw Invalid("A file has an invalid schema version.");
            if (file.SourceCode is not null && !IsCode(file.SourceCode)) throw Invalid("A file has an invalid source code.");
            if (file.RecordCount < 0 || file.Length < 0) throw Invalid("A file has a negative count or length.");
            if (file.Sha256.Length != 64 || !file.Sha256.All(char.IsAsciiHexDigitLower)) throw Invalid("A file has an invalid SHA-256.");
            if (file.Length > limits.MaxFileBytes) throw new PackageRejectedException(FailureCodes.FileTooLarge, "A file is larger than allowed.");
            total += file.Length;
            if (total > limits.MaxTotalBytes) throw new PackageRejectedException(FailureCodes.TotalTooLarge, "The files together are larger than allowed.");
        }
        RequireDistinct(manifest.Files.Select(f => f.Path));
    }

    private static PackageRejectedException Invalid(string message) => new(FailureCodes.ManifestInvalid, message);

    private static bool IsSafeSegment(string segment)
    {
        // A leading dot covers "." and "..". Windows drops trailing dots and spaces, which would create a second name for one file.
        if (segment.Length == 0 || segment[0] is '.' or ' ' || segment[^1] is '.' or ' ') return false;
        if (!segment.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' or ' ')) return false;
        var stem = segment.Split('.')[0].TrimEnd().ToUpperInvariant();
        return !(stem is "CON" or "PRN" or "AUX" or "NUL"
            || (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) && char.IsAsciiDigit(stem[3])));
    }
}
