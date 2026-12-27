using System.Text.Json;
using Cove.Api.Auth;
using Cove.Connectors.Abstractions;
using Cove.Data;
using Cove.Data.Pipeline;
using Cove.Domain.Configuration;
using Cove.Domain.Entities;
using Cove.Domain.Normalized;
using Cove.Offline;
using Microsoft.EntityFrameworkCore;

namespace Cove.Api.Offline;

/// <summary>Replay memory in the site's own tables, so every replica refuses a package another replica has accepted.</summary>
public sealed class DbReplayStore(CoveDbContext db, ISiteContext site, TimeProvider clock) : IReplayStore
{
    public Task<bool> IsAcceptedAsync(Guid packageId, CancellationToken ct) => db.OfflinePackages.AsNoTracking().AnyAsync(p => p.PackageId == packageId && p.Status == "accepted", ct);

    public async Task<bool> TryAcceptAsync(AcceptedPackage package, CancellationToken ct)
    {
        var row = new OfflinePackage { PackageId = package.PackageId, Status = "accepted", KeyId = package.KeyId, ManifestSha256 = package.ManifestSha256, ReceivedBy = site.Actor, ReceivedAt = clock.GetUtcNow() };
        db.OfflinePackages.Add(row);
        try { await db.SaveChangesAsync(ct); return true; }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
        {
            db.Entry(row).State = EntityState.Detached;
            return false;
        }
    }

    public async Task ReleaseAsync(Guid packageId, CancellationToken ct)
    {
        foreach (var row in await db.OfflinePackages.Where(p => p.PackageId == packageId && p.Status == "accepted").ToListAsync(ct)) db.OfflinePackages.Remove(row);
        await db.SaveChangesAsync(ct);
    }
}

public sealed record OfflineImportDto(string Path, string SourceCode, string AdapterKind, string ImportId, string Status);
public sealed record OfflineAcceptedDto(Guid PackageId, string OriginSite, string OriginLabel, string KeyId, IReadOnlyList<OfflineImportDto> Imports);
public sealed record OfflineCheckDto(string Check, string Outcome, string Code, string Message);

/// <summary>
/// Takes a signed offline package: verifies it completely, and only then hands each file to the normal import pipeline
/// with the signed hash and record count as expectations. Nothing from a refused package reaches staging or a table.
/// </summary>
public sealed class OfflineIntake(CoveDbContext db, ISiteContext site, ImportIntake intake, CoveOptions options, TimeProvider clock)
{
    public bool Configured => !string.IsNullOrWhiteSpace(options.Offline.Instance) && !string.IsNullOrWhiteSpace(options.Offline.TrustStorePath);

    public async Task<(OfflineAcceptedDto? Accepted, string? Code, string? Message, IReadOnlyList<OfflineCheckDto> Checks)> AcceptAsync(Stream package, Access access, string? correlationId, CancellationToken ct)
    {
        TrustStore trust;
        try { trust = TrustStore.Load(options.Offline.TrustStorePath!); }
        catch (Exception ex) when (ex is TrustStoreException or IOException or UnauthorizedAccessException or JsonException) { return (null, "offline_trust_store_unavailable", "The trust store for offline packages could not be read.", []); }

        var root = Path.Combine(string.IsNullOrWhiteSpace(options.Offline.StagingPath) ? Path.GetTempPath() : options.Offline.StagingPath, "cove-offline");
        Directory.CreateDirectory(root);
        var staging = Path.Combine(root, Guid.NewGuid().ToString("N"));
        var verifier = new PackageVerifier(trust, new DbReplayStore(db, site, clock), clock: clock);
        // The destination is this instance and the caller's site as the server resolved it. Nothing here comes from the package.
        var result = await verifier.VerifyAndStageAsync(package, new VerifyOptions
        {
            Identity = new PackageDestination { Instance = options.Offline.Instance, Site = access.ActiveSite.Code },
            StagingDirectory = staging,
            MaxAge = TimeSpan.FromDays(Math.Clamp(options.Offline.MaxAgeDays, 1, 3650)),
        }, ct);
        var checks = result.Checks.Select(c => new OfflineCheckDto(c.Check, c.Outcome.ToString(), c.Code, c.Message)).ToList();
        try
        {
            if (!result.Accepted || result.Staged is null || result.Manifest is null)
            {
                var failure = result.Failure;
                await RefuseAsync(result.Manifest, result.ManifestSha256, failure?.Check, failure?.Code ?? "package_refused", correlationId, ct);
                return (null, failure?.Code ?? "package_refused", failure?.Message ?? "The package was refused.", checks);
            }

            // Every file must belong to a source registered in this site with the same adapter, before any file is imported.
            var sources = await db.SourceInstances.AsNoTracking().Where(s => s.RemovedAt == null).ToDictionaryAsync(s => s.Code, StringComparer.Ordinal, ct);
            var unknown = result.Staged.Files.FirstOrDefault(f => !sources.TryGetValue(f.SourceCode, out var s) || !string.Equals(s.AdapterKind, f.AdapterKind, StringComparison.Ordinal) || s.Paused);
            if (unknown is not null)
            {
                await new DbReplayStore(db, site, clock).ReleaseAsync(result.Manifest.PackageId, ct);
                await RefuseAsync(result.Manifest, result.ManifestSha256, "sources", "unknown_source", correlationId, ct);
                return (null, "unknown_source", "A file in the package names a source that is not registered in this site with that adapter, or is paused. Nothing was imported.", checks);
            }

            var imports = new List<OfflineImportDto>();
            foreach (var file in result.Staged.Files.OrderBy(f => f.Path, StringComparer.Ordinal))
            {
                await using var stream = File.OpenRead(file.FullPath);
                var manifest = new FileManifest { SourceCode = file.SourceCode, FileName = Path.GetFileName(file.Path), ExpectedSha256 = file.Sha256, ExpectedRecords = file.RecordCount };
                var (run, _) = await intake.AcceptAsync(sources[file.SourceCode], "commit", manifest, stream, $"offline:{result.Manifest.PackageId:N}:{file.Sha256[..16]}", "ingest.offline", correlationId, ct);
                imports.Add(new OfflineImportDto(file.Path, file.SourceCode, file.AdapterKind, run.PublicId, run.Status));
            }
            var row = await db.OfflinePackages.FirstAsync(p => p.PackageId == result.Manifest.PackageId && p.Status == "accepted", ct);
            row.OriginSite = result.Manifest.Site; row.OriginLabel = result.Manifest.Origin.Label; row.FileCount = imports.Count; row.ImportsJson = JsonSerializer.Serialize(imports.Select(i => i.ImportId), Canonical.Json);
            db.AuditEvents.Add(Audit.Event(site, clock.GetUtcNow(), "offline.accepted", "offlinePackage", result.Manifest.PackageId.ToString(), correlationId, new { result.Manifest.Signing.KeyId, files = imports.Count }));
            await db.SaveChangesAsync(ct);
            return (new OfflineAcceptedDto(result.Manifest.PackageId, result.Manifest.Site, result.Manifest.Origin.Label, result.Manifest.Signing.KeyId, imports), null, null, checks);
        }
        catch when (result.Accepted && result.Manifest is not null)
        {
            // Files already handed over have their own request keys, so the same package can be sent again and adds none of them twice.
            db.ChangeTracker.Clear();
            try { await new DbReplayStore(db, site, clock).ReleaseAsync(result.Manifest.PackageId, CancellationToken.None); }
            catch (Exception ex) when (ex is Npgsql.NpgsqlException or DbUpdateException or InvalidOperationException) { /* The database is gone as well. The first error is the one to report. */ }
            throw;
        }
        finally
        {
            // Verified bytes now live in the evidence store under the import runs; the scratch copy is removed either way.
            try { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private async Task RefuseAsync(PackageManifest? manifest, string? manifestSha256, string? check, string code, string? correlationId, CancellationToken ct)
    {
        // The manifest of a refused package is untrusted. Only its ID and digest are kept, to recognize a repeat.
        db.OfflinePackages.Add(new OfflinePackage { PackageId = manifest?.PackageId ?? Guid.Empty, Status = "refused", ManifestSha256 = manifestSha256, FailedCheck = check, FailureCode = code, ReceivedBy = site.Actor, ReceivedAt = clock.GetUtcNow() });
        db.AuditEvents.Add(Audit.Event(site, clock.GetUtcNow(), "offline.refused", "offlinePackage", (manifest?.PackageId ?? Guid.Empty).ToString(), correlationId, new { check, code }));
        await db.SaveChangesAsync(ct);
    }
}
