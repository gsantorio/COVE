using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using Cove.Data;
using Cove.Data.Storage;
using Cove.Domain.Configuration;
using Cove.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Cove.Api.Hosting;

/// <summary>
/// <c>files-to-database</c>: copies what an installation of one machine keeps in folders into the database, so that several machines can share it: the
/// finished reports and the waiting uploads that a record refers to, under the same references, and the key ring. It signs in as the application and goes
/// through the sites one by one, so the site policies hold for it too. It deletes nothing, and a second run adds only what is missing.
/// </summary>
public static class FilesToDatabaseCommand
{
    private const string Name = "files-to-database";
    private const int Incomplete = 65, Configuration = 78; // EX_DATAERR, EX_CONFIG

    private sealed class Tally
    {
        public int Copied, Already, Missing, Damaged;
        public override string ToString() => $"{Copied} copied, {Already} in the database already" + (Missing > 0 ? $", {Missing} MISSING in the folder" : "") + (Damaged > 0 ? $", {Damaged} DAMAGED in the folder" : "");
    }

    public static async Task<int> RunAsync(IServiceProvider services, CoveOptions options, string[] args, CancellationToken ct)
    {
        var acceptMissing = args.Contains("--accept-missing", StringComparer.Ordinal);
        if (args.Length != (acceptMissing ? 2 : 1))
        {
            await Console.Error.WriteLineAsync($"usage: {Name} [--accept-missing]\n  --accept-missing   go on although files that records refer to are missing or damaged in the folder, or there is no key");
            return 64; // EX_USAGE
        }
        var (files, keys) = (options.EvidenceStore.DirectoryPath, options.Identity.SessionKeyRingPath);
        if (options.EvidenceStore.Kind == "S3") return Refuse("the files are in an S3 bucket. Every machine can use that already, and this command copies only from a folder.");
        if (string.IsNullOrWhiteSpace(files) && string.IsNullOrWhiteSpace(keys)) return Refuse("Cove:EvidenceStore:DirectoryPath and Cove:Identity:SessionKeyRingPath are not set, so there is nothing to copy from.");
        if (!string.IsNullOrWhiteSpace(files) && !Directory.Exists(files)) return Refuse("the folder in Cove:EvidenceStore:DirectoryPath does not exist.");
        if (!string.IsNullOrWhiteSpace(keys) && !Directory.Exists(keys)) return Refuse("the folder in Cove:Identity:SessionKeyRingPath does not exist.");
        var reading = "the key ring";
        try
        {
            await using (var scope = services.CreateAsyncScope())
                if ((await scope.ServiceProvider.GetRequiredService<CoveDbContext>().Database.GetPendingMigrationsAsync(ct)).Any()) return Refuse("the database is not up to date. Run migrate first.");
            (Tally Tally, int Found, int Total)? ring = string.IsNullOrWhiteSpace(keys) ? null : await KeysAsync(services, keys, ct);
            reading = "the reports and uploads";
            var (reports, uploads, others) = await FilesAsync(services, string.IsNullOrWhiteSpace(files) ? null : files, ct);

            Console.WriteLine($"{Name}: finished reports: {reports}.");
            Console.WriteLine($"{Name}: uploads waiting to be read: {uploads}.");
            Console.WriteLine(ring is { } found ? $"{Name}: key ring: {found.Tally}." : $"{Name}: key ring: no folder is set, so nothing to copy.");
            if (others > 0) Console.WriteLine($"{Name}: {others} file(s) in the folder belong to no record and were left out.");
            // Keys that are in the database already do not count: they can be from another try, and COVE still works with the folder.
            var noKey = options.Identity.SessionKeyRing == "Path" ? ring is not { Found: > 0 } : ring is { Found: 0, Total: 0 };
            if (noKey) await Console.Error.WriteLineAsync($"{Name}: {(ring is null ? "no folder for the key ring is set" : "there is no key in the folder")}. Without the key ring, everyone signs in again, and stored secrets such as two-step sign-in cannot be read. Check that the right folder is set.");
            var lost = reports.Missing + reports.Damaged + uploads.Missing + uploads.Damaged + (ring?.Tally.Damaged ?? 0);
            if (lost > 0) await Console.Error.WriteLineAsync($"{Name}: {lost} file(s) could not be copied: they are missing or damaged in the folder. Check that the right folder is set. Everything else was copied.");
            if ((lost > 0 || noKey) && !acceptMissing)
            {
                await Console.Error.WriteLineAsync($"{Name}: NOT complete. To go on without them, run it again with --accept-missing.");
                return Incomplete;
            }
            Console.WriteLine($"{Name}: done. The folders were not changed.");
            if (options.EvidenceStore.Kind != "Database" || options.Identity.SessionKeyRing != "Database")
                Console.WriteLine($"{Name}: next, set Cove:EvidenceStore:Kind and Cove:Identity:SessionKeyRing to Database on every machine, and start again.");
            return 0;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            await Console.Error.WriteLineAsync($"{Name}: FAILED: the folder of {reading}, or a file in it, cannot be copied ({ex.GetType().Name}). Nothing was deleted; run it again.");
            return 1;
        }
        catch (Exception ex) when (ex is System.Data.Common.DbException or DbUpdateException or RetryLimitExceededException or TimeoutException or InvalidOperationException)
        {
            await Console.Error.WriteLineAsync($"{Name}: FAILED: the database does not answer or refused ({(ex.InnerException ?? ex).GetType().Name}). Nothing was deleted; run it again.");
            return 1;
        }
    }

    private static int Refuse(string why)
    {
        Console.Error.WriteLine($"{Name}: refused: {why}");
        return Configuration;
    }

    private static async Task<(Tally Reports, Tally Uploads, int Others)> FilesAsync(IServiceProvider services, string? root, CancellationToken ct)
    {
        // Listed first: a folder that may not be read is an error here, not a folder without files.
        var unclaimed = new HashSet<string>(StringComparer.Ordinal);
        if (root is not null)
            foreach (var area in new[] { "reports", "transient" })
                if (Directory.Exists(Path.Combine(root, area))) unclaimed.UnionWith(Directory.EnumerateFiles(Path.Combine(root, area), "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = 0 }));
        var store = services.GetRequiredService<DatabaseFiles>();
        List<Guid> sites;
        await using (var scope = services.CreateAsyncScope()) sites = await scope.ServiceProvider.GetRequiredService<CoveDbContext>().Sites.OrderBy(s => s.Code).Select(s => s.Id).ToListAsync(ct);
        var (reports, uploads) = (new Tally(), new Tally());
        foreach (var site in sites)
        {
            await using var scope = services.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<SiteContext>().Set(site, "command:" + Name, "system");
            var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
            foreach (var r in await db.ReportJobs.Where(j => j.ObjectRef != null).Select(j => new { j.ObjectRef, j.Sha256 }).Distinct().ToListAsync(ct))
                await CopyAsync(site, StoredFile.Report, "reports", r.ObjectRef!, r.Sha256, reports);
            foreach (var r in await db.ImportRuns.Where(i => i.StagedObjectRef != null).Select(i => new { i.StagedObjectRef, i.ContentDigest }).Distinct().ToListAsync(ct))
                await CopyAsync(site, StoredFile.Staged, "transient", r.StagedObjectRef!, r.ContentDigest, uploads);
        }
        return (reports, uploads, unclaimed.Count);

        async Task CopyAsync(Guid site, string area, string folder, string reference, string? sha256, Tally tally)
        {
            var path = root is null ? null : Path.Combine(root, folder, site.ToString("N"), reference);
            if (path is not null) unclaimed.Remove(path);
            if (await store.FindAsync(site, area, reference, ct) is not null) { tally.Already++; return; }
            if (path is null || !File.Exists(path)) { tally.Missing++; return; }
            await store.DeleteAsync(site, area, reference, ct); // what an interrupted run left
            await using var content = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.SequentialScan | FileOptions.Asynchronous);
            try
            {
                await store.SaveAsync(site, area, reference, content, long.MaxValue, ct, sha256);
                tally.Copied++;
            }
            catch (InvalidDataException) { tally.Damaged++; }
        }
    }

    private static async Task<(Tally Tally, int Found, int Total)> KeysAsync(IServiceProvider services, string folder, CancellationToken ct)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
        // The framework names an element the same in a folder (its file name) and in the database.
        var have = (await db.ProtectionKeys.Select(k => k.FriendlyName).ToListAsync(ct)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var (tally, found) = (new Tally(), 0);
        foreach (var path in Directory.EnumerateFiles(folder, "*.xml").Order(StringComparer.Ordinal))
        {
            var name = Path.GetFileNameWithoutExtension(path);
            if (name.StartsWith("key-", StringComparison.OrdinalIgnoreCase)) found++; // the others withdraw keys
            if (have.Contains(name)) { tally.Already++; continue; }
            try
            {
                var element = XElement.Load(path);
                var created = DateTimeOffset.TryParse(element.Element("creationDate")?.Value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : new DateTimeOffset(File.GetLastWriteTimeUtc(path));
                db.ProtectionKeys.Add(new ProtectionKey { FriendlyName = name, Xml = element.ToString(SaveOptions.DisableFormatting), CreatedAt = created });
                have.Add(name);
                tally.Copied++;
            }
            catch (XmlException) { tally.Damaged++; }
        }
        await db.SaveChangesAsync(ct);
        return (tally, found, have.Count);
    }
}
