using System.Text;
using System.Text.Json;
using Cove.Connectors.Abstractions;
using Cove.Connectors.Cipherazzi;
using Cove.Connectors.Cmdb;
using Cove.Connectors.Observations;
using Cove.Domain.Normalized;

namespace Cove.ConnectorTests;

internal static class Repo
{
    public static string Root { get; } = Find();
    public static string Fixture(string path) => Path.Combine(Root, "fixtures", path);

    private static string Find()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Cove.sln"))) directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}

internal static class Adapters
{
    public static IFileAdapter For(string path) => path switch
    {
        _ when path.Contains("cipherazzi", StringComparison.Ordinal) => new PublisherJsonlAdapter(),
        _ when path.Contains("cmdb", StringComparison.Ordinal) => new CmdbSnapshotAdapter(),
        _ => new ObservationBatchAdapter(),
    };

    public static FileManifest Manifest(string? options = null) => new()
    {
        SourceCode = "test",
        Options = options is null ? null : JsonDocument.Parse(options).RootElement,
    };

    public static async Task<List<AdapterRow>> ReadAll(this IFileAdapter adapter, Stream content, FileManifest? manifest = null,
        AdapterLimits? limits = null, long? resumeAfter = null)
    {
        var rows = new List<AdapterRow>();
        await foreach (var row in adapter.ReadAsync(content, manifest ?? Manifest(), limits ?? AdapterLimits.Default, resumeAfter))
            rows.Add(row);
        return rows;
    }

    public static Task<List<AdapterRow>> ReadText(this IFileAdapter adapter, string content, FileManifest? manifest = null,
        AdapterLimits? limits = null, long? resumeAfter = null) =>
        adapter.ReadAll(new MemoryStream(Encoding.UTF8.GetBytes(content)), manifest, limits, resumeAfter);

    public static async Task<List<AdapterRow>> ReadFixture(string path, FileManifest? manifest = null, long? resumeAfter = null)
    {
        await using var file = File.OpenRead(Repo.Fixture(path));
        return await For(path).ReadAll(file, manifest, resumeAfter: resumeAfter);
    }

    public static async Task<string> DocumentError(Func<Task> read) => (await Assert.ThrowsAsync<AdapterDocumentException>(read)).Code;

    public static T Single<T>(this List<AdapterRow> rows) where T : NormalizedRecord => Assert.IsType<T>(Assert.Single(rows).Record);
}

/// <summary>Serves a few bytes per read and records how far the reader has got.</summary>
internal sealed class TrickleStream(byte[] content, int chunk) : Stream
{
    public int Served { get; private set; }
    public int LargestRequest { get; private set; }
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        LargestRequest = Math.Max(LargestRequest, buffer.Length);
        var count = Math.Min(Math.Min(chunk, buffer.Length), content.Length - Served);
        content.AsSpan(Served, count).CopyTo(buffer.Span);
        Served += count;
        return ValueTask.FromResult(count);
    }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException("Adapters read asynchronously.");
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
