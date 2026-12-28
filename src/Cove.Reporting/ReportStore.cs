using System.Security.Cryptography;
using Cove.Data.Storage;
using Cove.Domain.Configuration;
using Cove.Domain.Entities;

namespace Cove.Reporting;

public sealed record StoredReport(string Reference, string Sha256, long Length);

/// <summary>Private storage for finished reports, kept per site. References are server-generated.</summary>
public interface IReportStore
{
    Task<StoredReport> SaveAsync(Guid siteId, byte[] content, CancellationToken ct);
    /// <summary>The stored bytes, or null when the file no longer exists.</summary>
    Task<byte[]?> ReadAsync(Guid siteId, string reference, CancellationToken ct);
    Task DeleteAsync(Guid siteId, string reference, CancellationToken ct);
}

/// <summary>Single-host adapter: <c>{evidence root}/reports/{site id}/{random id}</c>, readable by the service account only.</summary>
public sealed class DirectoryReportStore(string root) : IReportStore
{
    private readonly string _root = Path.Combine(Path.GetFullPath(root), "reports");

    /// <summary>Opens the report store that goes with the configured evidence store.</summary>
    public static IReportStore Open(CoveOptions options, IServiceProvider services) => options.EvidenceStore.Kind switch
    {
        "Directory" => new DirectoryReportStore(options.EvidenceStore.DirectoryPath!),
        "S3" => new S3ReportStore((S3Client)services.GetService(typeof(S3Client))!),
        "Database" => new DatabaseReportStore((DatabaseFiles)services.GetService(typeof(DatabaseFiles))!),
        _ => throw new NotSupportedException("Unknown evidence store kind."),
    };

    public async Task<StoredReport> SaveAsync(Guid siteId, byte[] content, CancellationToken ct)
    {
        var reference = Guid.CreateVersion7().ToString("N");
        var path = PathFor(siteId, reference);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        try
        {
            await using var file = new FileStream(path, options);
            await file.WriteAsync(content, ct);
        }
        catch
        {
            Delete(path);
            throw;
        }
        return new StoredReport(reference, Convert.ToHexStringLower(SHA256.HashData(content)), content.LongLength);
    }

    public async Task<byte[]?> ReadAsync(Guid siteId, string reference, CancellationToken ct)
    {
        try { return await File.ReadAllBytesAsync(PathFor(siteId, reference), ct); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    public Task DeleteAsync(Guid siteId, string reference, CancellationToken ct)
    {
        Delete(PathFor(siteId, reference));
        return Task.CompletedTask;
    }

    private string PathFor(Guid siteId, string reference)
    {
        if (reference.Length != 32 || !reference.All(char.IsAsciiHexDigitLower)) throw new ArgumentException("Invalid report reference.", nameof(reference));
        return Path.Combine(_root, siteId.ToString("N"), reference);
    }

    private static void Delete(string path)
    {
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

/// <summary>Finished reports in the private bucket under <c>reports/{site id}/{random id}</c>, so no report lives on one node.</summary>
public sealed class S3ReportStore(S3Client client) : IReportStore
{
    public async Task<StoredReport> SaveAsync(Guid siteId, byte[] content, CancellationToken ct)
    {
        var reference = Guid.CreateVersion7().ToString("N");
        var hash = Convert.ToHexStringLower(SHA256.HashData(content));
        using var stream = new MemoryStream(content, writable: false);
        await client.PutAsync(KeyFor(siteId, reference), stream, content.LongLength, hash, ct);
        return new StoredReport(reference, hash, content.LongLength);
    }

    public async Task<byte[]?> ReadAsync(Guid siteId, string reference, CancellationToken ct)
    {
        await using var stream = await client.GetAsync(KeyFor(siteId, reference), ct);
        if (stream is null) return null;
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, ct);
        return buffer.ToArray();
    }

    public Task DeleteAsync(Guid siteId, string reference, CancellationToken ct) => client.DeleteAsync(KeyFor(siteId, reference), ct);

    private static string KeyFor(Guid siteId, string reference)
    {
        if (reference.Length != 32 || !reference.All(char.IsAsciiHexDigitLower)) throw new ArgumentException("Invalid report reference.", nameof(reference));
        return $"reports/{siteId:N}/{reference}";
    }
}

/// <summary>Finished reports as rows of COVE's own database, so every machine has them. See <see cref="DatabaseFiles"/>.</summary>
public sealed class DatabaseReportStore(DatabaseFiles files) : IReportStore
{
    public async Task<StoredReport> SaveAsync(Guid siteId, byte[] content, CancellationToken ct)
    {
        using var stream = new MemoryStream(content, writable: false);
        var saved = await files.SaveAsync(siteId, StoredFile.Report, Guid.CreateVersion7().ToString("N"), stream, long.MaxValue, ct);
        return new StoredReport(saved.Reference, saved.Sha256, saved.Length);
    }

    public async Task<byte[]?> ReadAsync(Guid siteId, string reference, CancellationToken ct)
    {
        if (await files.FindAsync(siteId, StoredFile.Report, reference, ct) is not { } file) return null;
        var content = new byte[file.Length];
        await using var stream = files.Open(siteId, file);
        await stream.ReadExactlyAsync(content, ct);
        return content;
    }

    public Task DeleteAsync(Guid siteId, string reference, CancellationToken ct) => files.DeleteAsync(siteId, StoredFile.Report, reference, ct);
}
