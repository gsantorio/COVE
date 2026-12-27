using System.Buffers.Binary;

namespace Cove.Connectors.CodeScan;

/// <summary>
/// Counts the entries of a zip without building them. <see cref="System.IO.Compression.ZipArchive"/> makes an object for every entry before
/// anyone can ask how many there are, and a small file can hold a million empty ones. The headers are walked in the order .NET walks them.
/// </summary>
internal static class ZipDirectory
{
    private const uint End = 0x06054B50, Locator64 = 0x07064B50, End64 = 0x06064B50, Header = 0x02014B50;
    private const int EndSize = 22, LocatorSize = 20, HeaderSize = 46;

    /// <summary>False when this is not a zip that can be walked. <paramref name="tooMany"/> is true as soon as more than <paramref name="max"/> are stated or found.</summary>
    public static bool TryCount(Stream zip, int max, out long stated, out bool tooMany)
    {
        (stated, tooMany) = (0, false);
        // The end record is the last thing in the file, before a comment of 64 KB at most.
        var tail = new byte[(int)Math.Min(zip.Length, ushort.MaxValue + EndSize + LocatorSize * 2 + 4)];
        var start = zip.Length - tail.Length;
        Read(zip, start, tail);
        var end = LastIndex(tail, End, tail.Length - EndSize, 0);
        if (end < 0) return false;
        stated = BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(end + 10));
        long offset = BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(end + 16));
        if ((stated == ushort.MaxValue || offset == uint.MaxValue || BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(end + 4)) == ushort.MaxValue)
            && LastIndex(tail, Locator64, end - LocatorSize, end - LocatorSize * 2) is var locator and >= 0)
        {
            var record = new byte[56];
            if (!Read(zip, BinaryPrimitives.ReadInt64LittleEndian(tail.AsSpan(locator + 8)), record) || BinaryPrimitives.ReadUInt32LittleEndian(record) != End64) return false;
            stated = BinaryPrimitives.ReadInt64LittleEndian(record.AsSpan(32));
            offset = BinaryPrimitives.ReadInt64LittleEndian(record.AsSpan(48));
        }
        if (stated < 0 || offset < 0 || offset > zip.Length) return false;
        if (stated > max) { tooMany = true; return true; }

        var header = new byte[HeaderSize];
        for (var found = 0; Read(zip, offset, header) && BinaryPrimitives.ReadUInt32LittleEndian(header) == Header;)
        {
            if (++found > max) { tooMany = true; return true; }
            offset += HeaderSize + BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(28)) + BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(30)) + BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(32));
        }
        zip.Position = 0;
        return true;
    }

    private static bool Read(Stream zip, long at, byte[] into)
    {
        if (at < 0 || at > zip.Length - into.Length) return false;
        zip.Position = at;
        zip.ReadExactly(into);
        return true;
    }

    private static int LastIndex(byte[] bytes, uint signature, int from, int to)
    {
        for (var i = from; i >= Math.Max(to, 0); i--)
            if (BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(i)) == signature) return i;
        return -1;
    }
}
