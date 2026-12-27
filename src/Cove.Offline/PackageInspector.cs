namespace Cove.Offline;

/// <summary>What a package says about itself. Nothing here has been verified.</summary>
public sealed record PackageInspection(PackageManifest? Manifest, bool HasSignature, string? ProblemCode, string? Problem);

/// <summary>Reads a manifest without checking the signature or any file, for people who need to know what a package claims to be.</summary>
public static class PackageInspector
{
    public static async Task<PackageInspection> InspectAsync(Stream package, PackageLimits? limits = null, CancellationToken ct = default)
    {
        limits ??= PackageLimits.Default;
        limits.Validate();
        var work = Path.Combine(Path.GetTempPath(), PackageVerifier.WorkPrefix + Guid.NewGuid().ToString("N"));
        PrivateFiles.CreateDirectory(work);
        try
        {
            await using var container = await PackageContainer.OpenAsync(package, Path.Combine(work, "package.zip"), limits, ct);
            container.CheckEntryNames();
            var bytes = await container.ReadSmallAsync(PackageManifest.EntryName, limits.MaxManifestBytes, ct)
                ?? throw new PackageRejectedException(FailureCodes.ManifestMissing, "The package has no manifest.");
            var signature = await container.ReadSmallAsync(PackageManifest.SignatureEntryName, limits.MaxSignatureBytes, ct);
            return new PackageInspection(PackageRules.ReadManifest(bytes, limits), signature is { Length: > 0 }, null, null);
        }
        catch (PackageRejectedException ex)
        {
            return new PackageInspection(null, false, ex.Code, ex.Message);
        }
        finally
        {
            Directory.Delete(work, recursive: true);
        }
    }
}
