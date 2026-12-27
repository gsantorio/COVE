using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace Cove.Offline;

/// <summary>A file to put in a package.</summary>
public sealed record PackageInput
{
    /// <summary>Relative name inside the package, without the <c>files/</c> prefix.</summary>
    public required string Name { get; init; }
    public required string AdapterKind { get; init; }
    public string? SchemaVersion { get; init; }
    public string? SourceCode { get; init; }
    public required int RecordCount { get; init; }
    /// <summary>Opens the content from the start. Called twice: once to hash it and once to write it.</summary>
    public required Func<Stream> Open { get; init; }
}

public sealed record PackageRequest
{
    public required string Site { get; init; }
    public required PackageOrigin Origin { get; init; }
    public required PackageDestination Destination { get; init; }
    public required IReadOnlyList<PackageInput> Files { get; init; }
}

/// <summary>The request cannot become a valid package. The message is safe to show.</summary>
public sealed class PackageBuildException(string message) : Exception(message);

/// <summary>Writes signed packages at the sending site.</summary>
public sealed class PackageBuilder(IPackageSigner signer, PackageLimits? limits = null, TimeProvider? clock = null)
{
    private readonly PackageLimits _limits = limits ?? PackageLimits.Default;
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <summary>Hashes the inputs, signs the manifest and writes the package. On an exception the output is incomplete and must be discarded.</summary>
    public async Task<PackageManifest> BuildAsync(PackageRequest request, Stream output, CancellationToken ct = default)
    {
        _limits.Validate();
        var files = new List<PackageFile>();
        var compression = new List<CompressionLevel>();
        foreach (var input in request.Files)
        {
            var (length, sha256, level) = await MeasureAsync(input, ct);
            compression.Add(level);
            files.Add(new PackageFile
            {
                Path = PackageRules.FilesPrefix + input.Name,
                AdapterKind = input.AdapterKind,
                SchemaVersion = input.SchemaVersion,
                SourceCode = input.SourceCode,
                RecordCount = input.RecordCount,
                Length = length,
                Sha256 = sha256,
            });
        }
        var manifest = new PackageManifest
        {
            Schema = PackageManifest.SchemaId,
            PackageId = Guid.NewGuid(),
            Site = request.Site,
            Origin = request.Origin,
            Destination = request.Destination,
            CreatedAt = _clock.GetUtcNow(),
            Signing = new PackageSigning { KeyId = signer.KeyId, Algorithm = signer.Algorithm },
            Files = files,
        };
        try { PackageRules.Validate(manifest, _limits); }
        catch (PackageRejectedException ex) { throw new PackageBuildException(ex.Message); }

        var manifestBytes = JsonSerializer.SerializeToUtf8Bytes(manifest, OfflineJson.Options);
        if (manifestBytes.Length > _limits.MaxManifestBytes) throw new PackageBuildException("The manifest is larger than allowed. Split the files over several packages.");
        var signature = await signer.SignAsync(manifestBytes, ct);

        await using var zip = await ZipArchive.CreateAsync(output, ZipArchiveMode.Create, leaveOpen: true, entryNameEncoding: null, ct);
        await WriteAsync(PackageManifest.EntryName, manifestBytes);
        await WriteAsync(PackageManifest.SignatureEntryName, signature);
        for (var i = 0; i < files.Count; i++)
        {
            await using var source = request.Files[i].Open();
            await using var entry = await CreateEntry(files[i].Path, compression[i]).OpenAsync(ct);
            var (length, sha256) = await HashAsync(source, entry, _limits.MaxFileBytes, ct);
            if (length != files[i].Length || sha256 != files[i].Sha256) throw new PackageBuildException($"File '{files[i].Path}' changed while the package was being built.");
        }
        return manifest;

        async Task WriteAsync(string name, byte[] content)
        {
            await using var entry = await CreateEntry(name, CompressionLevel.Optimal).OpenAsync(ct);
            await entry.WriteAsync(content, ct);
        }

        ZipArchiveEntry CreateEntry(string name, CompressionLevel level)
        {
            var entry = zip.CreateEntry(name, level);
            entry.LastWriteTime = manifest.CreatedAt;
            return entry;
        }
    }

    /// <summary>Hashes one input and picks its compression. Data that would trip the receiver's ratio limit is stored instead.</summary>
    private async Task<(long Length, string Sha256, CompressionLevel Level)> MeasureAsync(PackageInput input, CancellationToken ct)
    {
        await using var source = input.Open();
        await using var compressed = new CountingStream();
        long length;
        string sha256;
        await using (var deflate = new DeflateStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
            (length, sha256) = await HashAsync(source, deflate, _limits.MaxFileBytes, ct);
        // Half the limit leaves room for a different compressor version between the two passes.
        var store = _limits.RatioExceeded(length, compressed.Length / 2);
        return (length, sha256, store ? CompressionLevel.NoCompression : CompressionLevel.Optimal);
    }

    private static async Task<(long Length, string Sha256)> HashAsync(Stream source, Stream destination, long maxBytes, CancellationToken ct)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        long length = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, ct)) > 0)
        {
            length += read;
            if (length > maxBytes) throw new PackageBuildException("A file is larger than allowed.");
            hash.AppendData(buffer, 0, read);
            await destination.WriteAsync(buffer.AsMemory(0, read), ct);
        }
        return (length, Convert.ToHexStringLower(hash.GetHashAndReset()));
    }

    /// <summary>Discards what is written and remembers how much it was.</summary>
    private sealed class CountingStream : Stream
    {
        private long _length;
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => _length;
        public override long Position { get => _length; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => _length += count;
        public override void Write(ReadOnlySpan<byte> buffer) => _length += buffer.Length;
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            _length += buffer.Length;
            return ValueTask.CompletedTask;
        }
    }
}
