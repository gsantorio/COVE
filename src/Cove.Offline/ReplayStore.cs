using System.Collections.Concurrent;
using System.Text.Json;

namespace Cove.Offline;

public sealed record AcceptedPackage(Guid PackageId, string KeyId, string ManifestSha256, DateTimeOffset AcceptedAt);

/// <summary>Remembers accepted package IDs. Every process that can stage into one COVE instance must share one store.</summary>
public interface IReplayStore
{
    Task<bool> IsAcceptedAsync(Guid packageId, CancellationToken ct);
    /// <summary>Records the ID in one atomic step. False when it is already recorded.</summary>
    Task<bool> TryAcceptAsync(AcceptedPackage package, CancellationToken ct);
    /// <summary>Undoes <see cref="TryAcceptAsync"/> when the files could not be moved into staging.</summary>
    Task ReleaseAsync(Guid packageId, CancellationToken ct);
}

/// <summary>Forgets everything on restart. For tests and single runs.</summary>
public sealed class InMemoryReplayStore : IReplayStore
{
    private readonly ConcurrentDictionary<Guid, AcceptedPackage> _accepted = new();

    public Task<bool> IsAcceptedAsync(Guid packageId, CancellationToken ct) => Task.FromResult(_accepted.ContainsKey(packageId));
    public Task<bool> TryAcceptAsync(AcceptedPackage package, CancellationToken ct) => Task.FromResult(_accepted.TryAdd(package.PackageId, package));
    public Task ReleaseAsync(Guid packageId, CancellationToken ct)
    {
        _accepted.TryRemove(packageId, out _);
        return Task.CompletedTask;
    }
}

/// <summary>
/// One small file per accepted package. Exclusive creation is the atomic step, so processes on one host can share the directory.
/// The presence of the file is what counts: a record cut short by a crash still blocks the package.
/// </summary>
public sealed class DirectoryReplayStore : IReplayStore
{
    private readonly string _root;

    public DirectoryReplayStore(string root)
    {
        _root = Path.GetFullPath(root);
        PrivateFiles.CreateDirectory(_root);
    }

    public Task<bool> IsAcceptedAsync(Guid packageId, CancellationToken ct) => Task.FromResult(File.Exists(PathFor(packageId)));

    public async Task<bool> TryAcceptAsync(AcceptedPackage package, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var path = PathFor(package.PackageId);
        FileStream file;
        try { file = PrivateFiles.CreateNew(path); }
        catch (IOException) when (File.Exists(path)) { return false; }
        try
        {
            await using (file)
            {
                await JsonSerializer.SerializeAsync(file, package, OfflineJson.Options, CancellationToken.None);
                file.Flush(flushToDisk: true);
            }
        }
        catch
        {
            File.Delete(path);
            throw;
        }
        return true;
    }

    public Task ReleaseAsync(Guid packageId, CancellationToken ct)
    {
        File.Delete(PathFor(packageId));
        return Task.CompletedTask;
    }

    private string PathFor(Guid packageId) => Path.Combine(_root, packageId.ToString("D") + ".json");
}

/// <summary>Files and directories readable by the service account only. On Windows the parent folder's access list applies.</summary>
internal static class PrivateFiles
{
    public static void CreateDirectory(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(path);
            return;
        }
        // The mode applies to the last folder only, so missing parents are created one by one.
        if (Path.GetDirectoryName(path) is { Length: > 0 } parent && !Directory.Exists(parent)) CreateDirectory(parent);
        Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    public static FileStream CreateNew(string path)
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.ReadWrite, Share = FileShare.None, Options = FileOptions.Asynchronous };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return new FileStream(path, options);
    }
}
