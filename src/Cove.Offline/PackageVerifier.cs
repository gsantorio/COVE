using System.IO.Compression;
using System.Security.Cryptography;

namespace Cove.Offline;

/// <summary>
/// Decides whether an offline package may enter COVE. A refused package is a result, not an exception; exceptions mean that the
/// disk, the replay store or the input stream failed. Either way nothing is left in staging.
/// </summary>
public sealed class PackageVerifier(TrustStore trust, IReplayStore? replay, SignatureAlgorithms? algorithms = null, TimeProvider? clock = null)
{
    /// <summary>Prefix of the private working folders inside the staging directory. A crash can leave one behind; it is safe to delete.</summary>
    public const string WorkPrefix = ".incoming-";

    private readonly SignatureAlgorithms _algorithms = algorithms ?? SignatureAlgorithms.Default;
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <summary>Runs every check and, only when all pass, records the package ID and moves the files into staging in one step.</summary>
    public Task<PackageVerification> VerifyAndStageAsync(Stream package, VerifyOptions options, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(options.StagingDirectory)) throw new ArgumentException("A staging directory is required.", nameof(options));
        if (replay is null) throw new InvalidOperationException("A replay store is required to stage packages.");
        return RunAsync(package, options, Path.GetFullPath(options.StagingDirectory), ct);
    }

    /// <summary>Runs the same checks without staging or recording anything. Without a replay store that check is reported as not run.</summary>
    public Task<PackageVerification> VerifyAsync(Stream package, VerifyOptions options, CancellationToken ct = default) => RunAsync(package, options, null, ct);

    private async Task<PackageVerification> RunAsync(Stream package, VerifyOptions options, string? staging, CancellationToken ct)
    {
        options.Limits.Validate();
        if (options.MaxAge <= TimeSpan.Zero || options.MaxClockSkew < TimeSpan.Zero) throw new ArgumentException("The maximum age must be positive and the clock skew not negative.", nameof(options));

        // Inside the staging directory, so the final move is a rename on one file system.
        var parent = staging ?? Path.GetTempPath();
        if (staging is not null) PrivateFiles.CreateDirectory(staging);
        var work = Path.Combine(parent, WorkPrefix + Guid.NewGuid().ToString("N"));
        PrivateFiles.CreateDirectory(work);
        var run = new Run();
        try
        {
            await CheckAsync(run, package, options, work, staging, ct);
        }
        catch (PackageRejectedException ex)
        {
            run.Fail(ex);
        }
        finally
        {
            Directory.Delete(work, recursive: true);
        }
        return run.Result();
    }

    private async Task CheckAsync(Run run, Stream package, VerifyOptions options, string work, string? staging, CancellationToken ct)
    {
        var limits = options.Limits;
        var now = _clock.GetUtcNow();

        run.Begin(CheckNames.Container);
        await using var container = await PackageContainer.OpenAsync(package, Path.Combine(work, "package.zip"), limits, ct);

        run.Begin(CheckNames.EntryNames);
        container.CheckEntryNames();

        run.Begin(CheckNames.ManifestPresent);
        var manifestBytes = await container.ReadSmallAsync(PackageManifest.EntryName, limits.MaxManifestBytes, ct)
            ?? throw new PackageRejectedException(FailureCodes.ManifestMissing, "The package has no manifest.");
        var signature = await container.ReadSmallAsync(PackageManifest.SignatureEntryName, limits.MaxSignatureBytes, ct);
        if (signature is not { Length: > 0 }) throw new PackageRejectedException(FailureCodes.SignatureMissing, "The package is not signed.");

        run.Begin(CheckNames.SigningKey);
        var (key, algorithm) = FindKey(PackageRules.ReadSigning(manifestBytes), now);

        run.Begin(CheckNames.Signature);
        if (!algorithm.Verify(key.PublicKey, manifestBytes, signature))
            throw new PackageRejectedException(FailureCodes.SignatureInvalid, "The signature does not match the manifest.");

        run.Begin(CheckNames.Manifest);
        var manifest = PackageRules.ReadManifest(manifestBytes, limits);
        run.Manifest = manifest;
        run.ManifestSha256 = Convert.ToHexStringLower(SHA256.HashData(manifestBytes));

        run.Begin(CheckNames.Origin);
        if (!key.OriginSites.Contains(manifest.Site, StringComparer.Ordinal))
            throw new PackageRejectedException(FailureCodes.OriginNotAuthorized, "The signing key is not authorized for the origin site.");

        run.Begin(CheckNames.Destination);
        if (!key.Destinations.Contains(manifest.Destination))
            throw new PackageRejectedException(FailureCodes.DestinationNotAuthorized, "The signing key is not authorized for the destination.");
        if (manifest.Destination != options.Identity)
            throw new PackageRejectedException(FailureCodes.DestinationMismatch, "The package is addressed to another instance or site.");

        run.Begin(CheckNames.CreationTime);
        CheckCreationTime(manifest.CreatedAt, key, now, options);

        if (replay is not null)
        {
            run.Begin(CheckNames.Replay);
            if (await replay.IsAcceptedAsync(manifest.PackageId, ct)) throw Replayed();
        }

        run.Begin(CheckNames.FileList);
        var entries = MatchEntries(container, manifest);

        run.Begin(CheckNames.FileContent);
        var payload = Path.Combine(work, "payload");
        long total = 0;
        foreach (var file in manifest.Files)
            total += await CheckFileAsync(entries[file.Path], file, staging is null ? null : Path.Combine(payload, file.Path), total, limits, ct);

        if (staging is null)
        {
            run.Pass();
            return;
        }

        run.Begin(CheckNames.Staging);
        await WriteAsync(Path.Combine(payload, PackageManifest.EntryName), manifestBytes, ct);
        await WriteAsync(Path.Combine(payload, PackageManifest.SignatureEntryName), signature, ct);
        var target = Path.Combine(staging, manifest.PackageId.ToString("D"));
        if (Path.Exists(target)) throw new PackageRejectedException(FailureCodes.StagingConflict, "Staging already holds a package with this ID.");

        // Recording the ID first means that of two concurrent copies only one can be staged.
        if (!await replay!.TryAcceptAsync(new AcceptedPackage(manifest.PackageId, key.KeyId, run.ManifestSha256, now), ct))
        {
            run.ReturnTo(CheckNames.Replay);
            throw Replayed();
        }
        try
        {
            Directory.Move(payload, target);
        }
        catch
        {
            await replay.ReleaseAsync(manifest.PackageId, CancellationToken.None);
            throw;
        }
        run.Pass();
        run.Staged = new StagedPackage(target, [.. manifest.Files.Select(f => new StagedFile(f.Path, Path.Combine(target, f.Path),
            f.SourceCode ?? manifest.Origin.SourceCode, f.AdapterKind, f.SchemaVersion, f.RecordCount, f.Length, f.Sha256))]);
    }

    private (TrustedKey Key, ISignatureAlgorithm Algorithm) FindKey(PackageSigning signing, DateTimeOffset now)
    {
        var algorithm = _algorithms.Find(signing.Algorithm)
            ?? throw new PackageRejectedException(FailureCodes.AlgorithmUnsupported, "The signature algorithm is not supported.");
        var key = trust.Find(signing.KeyId) ?? throw new PackageRejectedException(FailureCodes.KeyUnknown, "The signing key is not in the trust store.");
        if (key.Algorithm != signing.Algorithm) throw new PackageRejectedException(FailureCodes.AlgorithmMismatch, "The signing key is registered for another algorithm.");
        if (key.Revoked) throw new PackageRejectedException(FailureCodes.KeyRevoked, "The signing key is revoked.");
        if (now < key.NotBefore) throw new PackageRejectedException(FailureCodes.KeyNotYetValid, "The signing key is not valid yet.");
        if (now >= key.NotAfter) throw new PackageRejectedException(FailureCodes.KeyExpired, "The signing key has expired.");
        return (key, algorithm);
    }

    private static void CheckCreationTime(DateTimeOffset createdAt, TrustedKey key, DateTimeOffset now, VerifyOptions options)
    {
        if (createdAt - now > options.MaxClockSkew) throw new PackageRejectedException(FailureCodes.CreatedInFuture, "The package states a creation time in the future.");
        if (now - createdAt > options.MaxAge) throw new PackageRejectedException(FailureCodes.PackageTooOld, "The package is older than allowed.");
        if (createdAt < key.NotBefore || createdAt >= key.NotAfter)
            throw new PackageRejectedException(FailureCodes.CreatedOutsideKeyValidity, "The package was created outside the validity period of its signing key.");
    }

    private static Dictionary<string, ZipArchiveEntry> MatchEntries(PackageContainer container, PackageManifest manifest)
    {
        var entries = container.Entries.Where(e => e.FullName is not (PackageManifest.EntryName or PackageManifest.SignatureEntryName))
            .ToDictionary(e => e.FullName, StringComparer.Ordinal);
        if (manifest.Files.FirstOrDefault(f => !entries.ContainsKey(f.Path)) is { } missing)
            throw new PackageRejectedException(FailureCodes.FileMissing, $"Listed file '{missing.Path}' is not in the package.");
        if (entries.Count != manifest.Files.Count)
            throw new PackageRejectedException(FailureCodes.FileNotListed, "The package contains a file that the manifest does not list.");
        return entries;
    }

    private static async Task<long> CheckFileAsync(ZipArchiveEntry entry, PackageFile file, string? path, long totalBefore, PackageLimits limits, CancellationToken ct)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long length = 0;
        if (path is not null) PrivateFiles.CreateDirectory(Path.GetDirectoryName(path)!);
        await using (var output = path is null ? Stream.Null : PrivateFiles.CreateNew(path))
        {
            // The sizes in the ZIP headers are not signed, so only bytes actually produced are counted.
            await PackageContainer.CopyAsync(entry, output, (written, bytes) =>
            {
                if (written > limits.MaxFileBytes) throw new PackageRejectedException(FailureCodes.FileTooLarge, $"File '{file.Path}' is larger than allowed.");
                if (totalBefore + written > limits.MaxTotalBytes) throw new PackageRejectedException(FailureCodes.TotalTooLarge, "The files together are larger than allowed.");
                if (limits.RatioExceeded(written, entry.CompressedLength)) throw new PackageRejectedException(FailureCodes.CompressionRatio, $"File '{file.Path}' expands more than allowed.");
                if (written > file.Length) throw LengthMismatch(file);
                length = written;
                hash.AppendData(bytes.Span);
            }, ct);
            if (output is FileStream disk) disk.Flush(flushToDisk: true);
        }
        if (length != file.Length) throw LengthMismatch(file);
        if (Convert.ToHexStringLower(hash.GetHashAndReset()) != file.Sha256)
            throw new PackageRejectedException(FailureCodes.HashMismatch, $"File '{file.Path}' does not match its SHA-256.");
        return length;
    }

    private static async Task WriteAsync(string path, byte[] bytes, CancellationToken ct)
    {
        await using var file = PrivateFiles.CreateNew(path);
        await file.WriteAsync(bytes, ct);
        file.Flush(flushToDisk: true);
    }

    private static PackageRejectedException LengthMismatch(PackageFile file) => new(FailureCodes.LengthMismatch, $"File '{file.Path}' does not have its listed length.");
    private static PackageRejectedException Replayed() => new(FailureCodes.PackageReplayed, "A package with this ID was already accepted.");

    private sealed class Run
    {
        private readonly Dictionary<string, PackageCheck> _checks = CheckNames.InOrder.ToDictionary(n => n, n => new PackageCheck(n, CheckOutcome.NotRun, "not_run", "Not run."));
        private string? _current;
        private bool _complete;

        public PackageManifest? Manifest { get; set; }
        public string? ManifestSha256 { get; set; }
        public StagedPackage? Staged { get; set; }

        /// <summary>Marks the running check as passed and starts the next one.</summary>
        public void Begin(string check)
        {
            if (_current is not null) Set(_current, CheckOutcome.Passed, "ok", "Passed.");
            _current = check;
        }

        /// <summary>Goes back to an earlier check that turned out to fail, leaving the running one as not run.</summary>
        public void ReturnTo(string check) => _current = check;

        public void Pass()
        {
            Set(_current!, CheckOutcome.Passed, "ok", "Passed.");
            _complete = true;
        }

        public void Fail(PackageRejectedException ex) => Set(_current!, CheckOutcome.Failed, ex.Code, ex.Message);

        public PackageVerification Result() => new()
        {
            Accepted = _complete,
            Checks = [.. CheckNames.InOrder.Select(n => _checks[n])],
            Manifest = Manifest,
            ManifestSha256 = ManifestSha256,
            Staged = Staged,
        };

        private void Set(string check, CheckOutcome outcome, string code, string message) => _checks[check] = new PackageCheck(check, outcome, code, message);
    }
}
