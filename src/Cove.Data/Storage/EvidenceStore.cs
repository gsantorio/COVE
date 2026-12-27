using System.Security.Cryptography;

namespace Cove.Data.Storage;

public sealed record StagedObject(string Reference, string Sha256, long Length);

public sealed class UploadTooLargeException(long limit) : Exception($"Upload exceeds the {limit} byte limit.")
{
    public long Limit { get; } = limit;
}

/// <summary>
/// Private object storage. Incoming bytes live only in restricted transient staging and are purged after processing;
/// only permitted extracts are kept (in SQL) unless retention of originals is explicitly enabled.
/// </summary>
public interface IEvidenceStore
{
    /// <summary>Streams incoming bytes to transient staging, enforcing the byte limit and computing SHA-256.</summary>
    Task<StagedObject> StageAsync(Guid siteId, Stream content, long maxBytes, CancellationToken ct);
    Task<Stream> OpenStagedAsync(Guid siteId, string reference, CancellationToken ct);
    Task PurgeStagedAsync(Guid siteId, string reference, CancellationToken ct);
    Task<bool> IsAvailableAsync(CancellationToken ct);
}

/// <summary>Single-host adapter backed by a private directory. References are opaque IDs, never client-supplied paths.</summary>
public sealed class DirectoryEvidenceStore : IEvidenceStore
{
    private readonly string _root;

    public DirectoryEvidenceStore(string root)
    {
        _root = Path.GetFullPath(root);
        Directory.CreateDirectory(Path.Combine(_root, "transient"));
    }

    public async Task<StagedObject> StageAsync(Guid siteId, Stream content, long maxBytes, CancellationToken ct)
    {
        var reference = Guid.CreateVersion7().ToString("N");
        var path = PathFor(siteId, reference);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long total = 0;
        var buffer = new byte[81920];
        try
        {
            var fileOptions = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows()) fileOptions.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            await using var file = new FileStream(path, fileOptions);
            int read;
            while ((read = await content.ReadAsync(buffer, ct)) > 0)
            {
                total += read;
                if (total > maxBytes) throw new UploadTooLargeException(maxBytes);
                sha.AppendData(buffer, 0, read);
                await file.WriteAsync(buffer.AsMemory(0, read), ct);
            }
        }
        catch
        {
            TryDelete(path);
            throw;
        }
        return new StagedObject(reference, Convert.ToHexStringLower(sha.GetHashAndReset()), total);
    }

    public Task<Stream> OpenStagedAsync(Guid siteId, string reference, CancellationToken ct) =>
        Task.FromResult<Stream>(new FileStream(PathFor(siteId, reference), FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.SequentialScan | FileOptions.Asynchronous));

    public Task PurgeStagedAsync(Guid siteId, string reference, CancellationToken ct)
    {
        TryDelete(PathFor(siteId, reference));
        return Task.CompletedTask;
    }

    public Task<bool> IsAvailableAsync(CancellationToken ct) => Task.FromResult(Directory.Exists(Path.Combine(_root, "transient")));

    private string PathFor(Guid siteId, string reference)
    {
        if (reference.Length != 32 || !reference.All(Uri.IsHexDigit)) throw new ArgumentException("Invalid staged object reference.", nameof(reference));
        return Path.Combine(_root, "transient", siteId.ToString("N"), reference);
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
