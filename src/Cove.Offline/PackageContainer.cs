using System.Buffers.Binary;
using System.IO.Compression;

namespace Cove.Offline;

/// <summary>
/// A bounded private copy of a package, opened as a ZIP. Working on a copy means the bytes checked are the bytes used,
/// and that a stream which cannot seek is never buffered in memory.
/// </summary>
internal sealed class PackageContainer : IAsyncDisposable
{
    private const int EndRecordLength = 22;
    private const uint EndRecordSignature = 0x06054b50;
    private const int MaxDirectoryBytesPerEntry = 1024;

    private readonly FileStream _copy;
    private readonly ZipArchive _zip;

    private PackageContainer(FileStream copy, ZipArchive zip)
    {
        _copy = copy;
        _zip = zip;
        Entries = zip.Entries;
    }

    public IReadOnlyList<ZipArchiveEntry> Entries { get; }

    public static async Task<PackageContainer> OpenAsync(Stream package, string copyPath, PackageLimits limits, CancellationToken ct)
    {
        var copy = PrivateFiles.CreateNew(copyPath);
        try
        {
            var buffer = new byte[81920];
            int read;
            while ((read = await package.ReadAsync(buffer, ct)) > 0)
            {
                if (copy.Length + read > limits.MaxPackageBytes) throw new PackageRejectedException(FailureCodes.PackageTooLarge, "The package is larger than allowed.");
                await copy.WriteAsync(buffer.AsMemory(0, read), ct);
            }
            CheckEndRecord(copy, limits);
            var container = Guard(() => new PackageContainer(copy, new ZipArchive(copy, ZipArchiveMode.Read, leaveOpen: true)));

            // Entries that share compressed data let a small archive claim any amount of output.
            long compressed = 0;
            foreach (var entry in container.Entries)
                if (entry.CompressedLength > copy.Length || (compressed += entry.CompressedLength) > copy.Length) throw Malformed();
            return container;
        }
        catch
        {
            await copy.DisposeAsync();
            throw;
        }
    }

    public void CheckEntryNames()
    {
        foreach (var entry in Entries)
        {
            var isManifest = entry.FullName is PackageManifest.EntryName or PackageManifest.SignatureEntryName;
            if (!isManifest) PackageRules.RequireSafeFilePath(entry.FullName);
            // Upper half: Unix mode. Anything but "unset" or a regular file is a link, folder or device. 0x10 is the DOS folder flag.
            var type = (entry.ExternalAttributes >> 16) & 0xF000;
            if (type is not (0 or 0x8000) || (entry.ExternalAttributes & 0x10) != 0)
                throw new PackageRejectedException(FailureCodes.LinkEntry, "An entry is a link, folder or device instead of a regular file.");
        }
        PackageRules.RequireDistinct(Entries.Select(e => e.FullName));
    }

    /// <summary>Reads a small entry into memory, or returns null when there is none.</summary>
    public async Task<byte[]?> ReadSmallAsync(string name, int maxBytes, CancellationToken ct)
    {
        var entry = Entries.FirstOrDefault(e => e.FullName == name);
        if (entry is null) return null;
        using var content = new MemoryStream();
        await CopyAsync(entry, content, (read, _) =>
        {
            if (read > maxBytes) throw new PackageRejectedException(FailureCodes.ManifestTooLarge, "The manifest or its signature is larger than allowed.");
        }, ct);
        return content.ToArray();
    }

    /// <summary>Streams an entry out. <paramref name="check"/> sees the running total and the new bytes before they are written.</summary>
    public static async Task CopyAsync(ZipArchiveEntry entry, Stream destination, Action<long, ReadOnlyMemory<byte>> check, CancellationToken ct)
    {
        await using var source = Guard(entry.Open);
        var buffer = new byte[81920];
        long total = 0;
        while (true)
        {
            int read;
            try { read = await source.ReadAsync(buffer, ct); }
            catch (Exception ex) when (IsBadData(ex)) { throw Malformed(); }
            if (read == 0) return;
            total += read;
            check(total, buffer.AsMemory(0, read));
            await destination.WriteAsync(buffer.AsMemory(0, read), ct);
        }
    }

    public async ValueTask DisposeAsync()
    {
        _zip.Dispose();
        await _copy.DisposeAsync();
    }

    /// <summary>
    /// Bounds the central directory before the ZIP reader loads it. The end record must be the last 22 bytes and follow the directory
    /// directly, so this check and the reader look at the same directory.
    /// </summary>
    private static void CheckEndRecord(FileStream copy, PackageLimits limits)
    {
        if (copy.Length < EndRecordLength) throw Malformed();
        Span<byte> record = stackalloc byte[EndRecordLength];
        copy.Position = copy.Length - EndRecordLength;
        copy.ReadExactly(record);
        copy.Position = 0;
        var entriesOnDisk = BinaryPrimitives.ReadUInt16LittleEndian(record[8..]);
        var entries = BinaryPrimitives.ReadUInt16LittleEndian(record[10..]);
        long size = BinaryPrimitives.ReadUInt32LittleEndian(record[12..]);
        long offset = BinaryPrimitives.ReadUInt32LittleEndian(record[16..]);
        if (BinaryPrimitives.ReadUInt32LittleEndian(record) != EndRecordSignature
            || BinaryPrimitives.ReadUInt32LittleEndian(record[4..]) != 0 // disk numbers
            || BinaryPrimitives.ReadUInt16LittleEndian(record[20..]) != 0 // comment length
            || entriesOnDisk != entries || offset + size != copy.Length - EndRecordLength)
            throw Malformed();
        var allowed = limits.MaxFiles + 2; // the manifest and its signature
        if (entries > allowed || size > (long)allowed * MaxDirectoryBytesPerEntry)
            throw new PackageRejectedException(FailureCodes.TooManyFiles, "The package has more entries than allowed.");
    }

    private static T Guard<T>(Func<T> open)
    {
        try { return open(); }
        catch (Exception ex) when (IsBadData(ex)) { throw Malformed(); }
    }

    private static bool IsBadData(Exception ex) => ex is InvalidDataException or EndOfStreamException or NotSupportedException or ArgumentException or OverflowException;

    private static PackageRejectedException Malformed() => new(FailureCodes.PackageMalformed, "The package is not a readable ZIP container of the expected form.");
}
