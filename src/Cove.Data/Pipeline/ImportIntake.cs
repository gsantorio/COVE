using System.Text.Json;
using Cove.Connectors.Abstractions;
using Cove.Data.Storage;
using Cove.Domain.Configuration;
using Cove.Domain.Entities;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Pipeline;

public sealed class IdempotencyConflictException() : Exception("The idempotency key was already used with different content.");
public sealed class ImportRequestException(string code, string message, int status = 422) : Exception(message)
{
    public string Code { get; } = code;
    public int Status { get; } = status;
}

public static class Topics
{
    public const string ImportRun = "import.run";
}

public sealed record ImportMessage(Guid ImportRunId);

/// <summary>Accepts bytes, stages them and records durable work and its outbox message in one transaction.</summary>
public sealed class ImportIntake(CoveDbContext db, IEvidenceStore store, ISiteContext site, IAdapterRegistry adapters, CoveOptions options, TimeProvider clock)
{
    public async Task<(ImportRun Run, bool Existing)> AcceptAsync(SourceInstance source, string mode, FileManifest manifest, Stream content,
        string? idempotencyKey, string operation, string? correlationId, CancellationToken ct)
    {
        var siteId = site.SiteId ?? throw new InvalidOperationException("No site in scope.");
        if (source.SiteId != siteId) throw new InvalidOperationException("Source belongs to another site.");
        if (source.Paused) throw new ImportRequestException("source_paused", "The source is paused.", 409);
        if (adapters.Find(source.AdapterKind) is not IFileAdapter adapter)
            throw new ImportRequestException(ErrorCodes.UnsupportedSchema, "The source's adapter does not accept files.");
        var descriptor = adapter.Describe();

        var staged = await store.StageAsync(siteId, content, options.Limits.MaxUploadBytes, ct);
        try
        {
            if (staged.Length == 0) throw new ImportRequestException(ErrorCodes.MalformedDocument, "The upload is empty.");
            await RefuseCompressedAsync(siteId, staged.Reference, ct);
            var requestDigest = Canonical.Digest(("source", source.Code), ("mode", mode), ("content", staged.Sha256));
            var now = clock.GetUtcNow();
            if (idempotencyKey is not null)
            {
                var prior = await db.IdempotencyRecords.FirstOrDefaultAsync(i => i.SiteId == siteId && i.Caller == site.Actor && i.Operation == operation && i.Key == idempotencyKey, ct);
                if (prior is not null)
                {
                    if (prior.RequestDigest != requestDigest) throw new IdempotencyConflictException();
                    var existing = await db.ImportRuns.FirstAsync(r => r.Id == Guid.Parse(prior.ResourceId), ct);
                    await store.PurgeStagedAsync(siteId, staged.Reference, ct);
                    return (existing, true);
                }
            }

            var run = new ImportRun
            {
                SourceInstanceId = source.Id,
                Mode = mode,
                Status = ImportStatus.Queued,
                AdapterKind = descriptor.Kind,
                AdapterVersion = descriptor.AdapterVersion,
                ManifestJson = JsonSerializer.Serialize(manifest, Canonical.Json),
                ContentDigest = staged.Sha256,
                ContentLength = staged.Length,
                StagedObjectRef = staged.Reference,
                CompleteSnapshot = manifest.CompleteSnapshot,
                RequestedBy = site.Actor,
                CorrelationId = correlationId,
                CreatedAt = now,
            };
            db.ImportRuns.Add(run);
            db.Outbox.Add(new OutboxMessage { SiteId = siteId, Topic = Topics.ImportRun, PayloadJson = JsonSerializer.Serialize(new ImportMessage(run.Id), Canonical.Json), CreatedAt = now });
            if (idempotencyKey is not null)
                db.IdempotencyRecords.Add(new IdempotencyRecord
                {
                    SiteId = siteId,
                    Caller = site.Actor,
                    Operation = operation,
                    Key = idempotencyKey,
                    RequestDigest = requestDigest,
                    ResourceId = run.Id.ToString(),
                    CreatedAt = now,
                    ExpiresAt = now.AddDays(7),
                });
            db.AuditEvents.Add(Audit.Event(site, now, "import.accepted", "import", run.Id.ToString(), correlationId,
                new { source = source.Code, mode, adapter = descriptor.Kind, bytes = staged.Length, digest = staged.Sha256 }));
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException) when (idempotencyKey is not null)
            {
                // A concurrent request with the same key won the unique index. Resolve against the winner.
                db.ChangeTracker.Clear();
                var prior = await db.IdempotencyRecords.FirstOrDefaultAsync(i => i.SiteId == siteId && i.Caller == site.Actor && i.Operation == operation && i.Key == idempotencyKey, ct);
                if (prior is null) throw;
                if (prior.RequestDigest != requestDigest) throw new IdempotencyConflictException();
                await store.PurgeStagedAsync(siteId, staged.Reference, ct);
                return (await db.ImportRuns.FirstAsync(r => r.Id == Guid.Parse(prior.ResourceId), ct), true);
            }
            await db.Entry(run).ReloadAsync(ct);
            return (run, false);
        }
        catch
        {
            await store.PurgeStagedAsync(siteId, staged.Reference, CancellationToken.None);
            throw;
        }
    }

    /// <summary>No format COVE reads is compressed. Said here, because an adapter could only say that the text is not readable.</summary>
    private async Task RefuseCompressedAsync(Guid siteId, string reference, CancellationToken ct)
    {
        var start = new byte[4];
        await using (var content = await store.OpenStagedAsync(siteId, reference, ct)) await content.ReadAtLeastAsync(start, start.Length, throwOnEndOfStream: false, ct);
        if (start is [0x1f, 0x8b, ..])
            throw new ImportRequestException("compressed_file", "The file is compressed (gzip). Uncompress it first, then send the file inside it.");
        if (start is [(byte)'P', (byte)'K', 3, 4])
            throw new ImportRequestException("compressed_file", "The file is a zip archive or an Excel workbook. Uncompress it first, or save the sheet as CSV, then send that file.");
    }

    /// <summary>Commits exactly the previewed digest and adapter version by queueing a commit run over the same staged bytes.</summary>
    public async Task<ImportRun> CommitPreviewAsync(ImportRun preview, string? correlationId, CancellationToken ct)
    {
        var siteId = site.SiteId ?? throw new InvalidOperationException("No site in scope.");
        if (preview.Mode != "preview") throw new ImportRequestException("not_a_preview", "Only a preview can be committed.", 409);
        if (preview.Status != ImportStatus.Previewed) throw new ImportRequestException("preview_not_ready", "The preview has not finished successfully.", 409);
        if (preview.StagedObjectRef is null) throw new ImportRequestException("preview_expired", "The previewed content is no longer staged. Upload it again.", 409);
        var existing = await db.ImportRuns.FirstOrDefaultAsync(r => r.PreviewOfRunId == preview.Id, ct);
        if (existing is not null) return existing;
        var adapter = adapters.Find(preview.AdapterKind)?.Describe();
        if (adapter is null || adapter.AdapterVersion != preview.AdapterVersion)
            throw new ImportRequestException("adapter_changed", "The adapter version changed since the preview. Preview again.", 409);
        var now = clock.GetUtcNow();
        var run = new ImportRun
        {
            SourceInstanceId = preview.SourceInstanceId,
            Mode = "commit",
            Status = ImportStatus.Queued,
            AdapterKind = preview.AdapterKind,
            AdapterVersion = preview.AdapterVersion,
            ManifestJson = preview.ManifestJson,
            ContentDigest = preview.ContentDigest,
            ContentLength = preview.ContentLength,
            StagedObjectRef = preview.StagedObjectRef,
            CompleteSnapshot = preview.CompleteSnapshot,
            RequestedBy = site.Actor,
            CorrelationId = correlationId,
            CreatedAt = now,
            PreviewOfRunId = preview.Id,
        };
        preview.StagedObjectRef = null; // ownership of the staged bytes moves to the commit run
        db.ImportRuns.Add(run);
        db.Outbox.Add(new OutboxMessage { SiteId = siteId, Topic = Topics.ImportRun, PayloadJson = JsonSerializer.Serialize(new ImportMessage(run.Id), Canonical.Json), CreatedAt = now });
        db.AuditEvents.Add(Audit.Event(site, now, "import.commit_requested", "import", run.Id.ToString(), correlationId, new { preview = preview.PublicId, digest = preview.ContentDigest }));
        await db.SaveChangesAsync(ct);
        // The names shown for the decision have done their work.
        await db.ImportRowOutcomes.Where(o => o.ImportRunId == preview.Id && o.Code == RecordNames.Code).ExecuteDeleteAsync(ct);
        await db.Entry(run).ReloadAsync(ct);
        return run;
    }
}

public static class Audit
{
    public static AuditEvent Event(ISiteContext site, DateTimeOffset at, string action, string resourceKind, string? resourceId, string? requestId, object? details = null) => new()
    {
        SiteId = site.SiteId,
        Actor = site.Actor,
        ActorKind = site.ActorKind,
        Action = action,
        ResourceKind = resourceKind,
        ResourceId = resourceId,
        RequestId = requestId,
        At = at,
        DetailsJson = details is null ? null : JsonSerializer.Serialize(details, Canonical.Json),
    };
}
