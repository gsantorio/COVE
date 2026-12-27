namespace Cove.Offline;

public enum CheckOutcome { NotRun, Passed, Failed }

/// <summary>
/// One line of the verification report. <paramref name="Check"/> names the check; <paramref name="Code"/> is <c>ok</c>, <c>not_run</c>
/// or one of <see cref="FailureCodes"/>. Messages never quote file contents.
/// </summary>
public sealed record PackageCheck(string Check, CheckOutcome Outcome, string Code, string Message);

/// <summary>Stable check names, in the order they run.</summary>
public static class CheckNames
{
    public const string Container = "container";
    public const string EntryNames = "entry_names";
    public const string ManifestPresent = "manifest_present";
    public const string SigningKey = "signing_key";
    public const string Signature = "signature";
    public const string Manifest = "manifest";
    public const string Origin = "origin";
    public const string Destination = "destination";
    public const string CreationTime = "creation_time";
    public const string Replay = "replay";
    public const string FileList = "file_list";
    public const string FileContent = "file_content";
    public const string Staging = "staging";

    public static IReadOnlyList<string> InOrder { get; } =
        [Container, EntryNames, ManifestPresent, SigningKey, Signature, Manifest, Origin, Destination, CreationTime, Replay, FileList, FileContent, Staging];
}

/// <summary>Stable failure codes. Do not rename one; callers and audit records depend on them.</summary>
public static class FailureCodes
{
    public const string PackageTooLarge = "package_too_large";
    public const string PackageMalformed = "package_malformed";
    public const string TooManyFiles = "too_many_files";
    public const string PathUnsafe = "path_unsafe";
    public const string EntryOutsideFiles = "entry_outside_files";
    public const string DuplicateName = "duplicate_name";
    public const string LinkEntry = "link_entry";
    public const string ManifestMissing = "manifest_missing";
    public const string ManifestTooLarge = "manifest_too_large";
    public const string SignatureMissing = "signature_missing";
    public const string KeyUnknown = "key_unknown";
    public const string KeyRevoked = "key_revoked";
    public const string KeyExpired = "key_expired";
    public const string KeyNotYetValid = "key_not_yet_valid";
    public const string AlgorithmUnsupported = "algorithm_unsupported";
    public const string AlgorithmMismatch = "algorithm_mismatch";
    public const string SignatureInvalid = "signature_invalid";
    public const string SchemaUnsupported = "schema_unsupported";
    public const string ManifestInvalid = "manifest_invalid";
    public const string OriginNotAuthorized = "origin_not_authorized";
    public const string DestinationNotAuthorized = "destination_not_authorized";
    public const string DestinationMismatch = "destination_mismatch";
    public const string CreatedInFuture = "created_in_future";
    public const string PackageTooOld = "package_too_old";
    public const string CreatedOutsideKeyValidity = "created_outside_key_validity";
    public const string PackageReplayed = "package_replayed";
    public const string FileNotListed = "file_not_listed";
    public const string FileMissing = "file_missing";
    public const string FileTooLarge = "file_too_large";
    public const string TotalTooLarge = "total_too_large";
    public const string CompressionRatio = "compression_ratio";
    public const string LengthMismatch = "length_mismatch";
    public const string HashMismatch = "hash_mismatch";
    public const string StagingConflict = "staging_conflict";
}

public sealed record VerifyOptions
{
    /// <summary>What this instance is, from its own configuration and the caller's site scope. Never take it from the package.</summary>
    public required PackageDestination Identity { get; init; }
    /// <summary>Accepted packages appear here as <c>{package ID}/</c>. Required to stage.</summary>
    public string? StagingDirectory { get; init; }
    public PackageLimits Limits { get; init; } = PackageLimits.Default;
    public TimeSpan MaxAge { get; init; } = TimeSpan.FromDays(30);
    public TimeSpan MaxClockSkew { get; init; } = TimeSpan.FromMinutes(5);
}

/// <summary>A verified file in staging, with what the import path needs to route it.</summary>
/// <param name="Path">Name in the manifest, below <c>files/</c>.</param>
/// <param name="FullPath">Where the verified bytes are now.</param>
/// <param name="RecordCount">The sender's count. Compare it with the rows read.</param>
public sealed record StagedFile(string Path, string FullPath, string SourceCode, string AdapterKind, string? SchemaVersion, int RecordCount, long Length, string Sha256);

/// <summary><paramref name="Directory"/> holds the files, and the manifest with its signature as evidence of origin.</summary>
public sealed record StagedPackage(string Directory, IReadOnlyList<StagedFile> Files);

public sealed record PackageVerification
{
    /// <summary>True only when every check that applies to the call passed.</summary>
    public required bool Accepted { get; init; }
    /// <summary>All checks in order. The first failure stops the run; later ones are reported as not run.</summary>
    public required IReadOnlyList<PackageCheck> Checks { get; init; }
    /// <summary>Set once the signature is verified, so it can be recorded for a package refused later on.</summary>
    public PackageManifest? Manifest { get; init; }
    /// <summary>SHA-256 of the signed bytes, lower-case hex. Set with <see cref="Manifest"/>.</summary>
    public string? ManifestSha256 { get; init; }
    public StagedPackage? Staged { get; init; }

    public PackageCheck? Failure => Checks.FirstOrDefault(c => c.Outcome == CheckOutcome.Failed);
}
