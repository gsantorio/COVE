namespace Cove.Offline;

/// <summary>Bounds applied while a package is read. The builder applies the same ones, so it cannot write a package the defaults refuse.</summary>
public sealed record PackageLimits
{
    public static PackageLimits Default { get; } = new();

    /// <summary>Size of the container itself. ZIP64 is not accepted, so this stays below 4 GiB.</summary>
    public long MaxPackageBytes { get; init; } = 576L << 20;
    /// <summary>Sum of the uncompressed files.</summary>
    public long MaxTotalBytes { get; init; } = 512L << 20;
    /// <summary>One uncompressed file. Matches the default upload limit of COVE.</summary>
    public long MaxFileBytes { get; init; } = 64L << 20;
    public int MaxFiles { get; init; } = 1000;
    /// <summary>Uncompressed to compressed size, applied once a file has produced more than <see cref="CompressionRatioFloorBytes"/>.</summary>
    public int MaxCompressionRatio { get; init; } = 100;
    public long CompressionRatioFloorBytes { get; init; } = 1L << 20;
    public int MaxManifestBytes { get; init; } = 1 << 20;
    /// <summary>Room for post-quantum signatures, which are several kilobytes long.</summary>
    public int MaxSignatureBytes { get; init; } = 64 << 10;

    internal void Validate()
    {
        if (MaxPackageBytes is <= 0 or >= uint.MaxValue || MaxTotalBytes <= 0 || MaxFileBytes <= 0 || MaxFiles is <= 0 or > 65_000
            || MaxCompressionRatio <= 0 || CompressionRatioFloorBytes < 0 || MaxManifestBytes <= 0 || MaxSignatureBytes <= 0)
            throw new ArgumentException("Package limits must be positive, below 4 GiB for the container and at most 65000 files.");
    }

    internal bool RatioExceeded(long written, long compressed) =>
        written > CompressionRatioFloorBytes && written / Math.Max(1, compressed) >= MaxCompressionRatio;
}
