using System.Globalization;
using System.Threading.RateLimiting;
using Cove.Api.Auth;
using Cove.Api.CodeReviews;
using Cove.Connectors.CodeScan;
using Cove.Data;
using Cove.Data.Pipeline;
using Cove.Data.Queries;
using Cove.Domain.Configuration;
using Cove.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Cove.Api.Endpoints;

/// <summary>
/// Upload keys, and the route a pipeline sends code to with one. A key opens that route and nothing else, and the review lands in the
/// key's own site under the key's name.
/// </summary>
public static class CodeUploadKeyEndpoints
{
    public sealed record CodeUploadKeyDto(Guid Id, string Name, CodeSystemDto? System, CodeRepositoryDto? Repository, string CreatedBy, DateTimeOffset CreatedAt, DateTimeOffset? LastUsedAt, DateTimeOffset? RevokedAt);
    public sealed record CodeUploadKeyCreate(string? Name, Guid? SystemId = null, string? Repository = null);
    /// <summary>The key is returned once, when it is made. COVE keeps only its digest.</summary>
    public sealed record CodeUploadKeyCreatedDto(string Key, CodeUploadKeyDto Item);
    /// <param name="Url">The path of the review's page.</param>
    public sealed record PipelineReviewDto(Guid Id, string Name, string Url, int FilesRead, int FilesSkipped, CodeCountsDto Counts, CodeLibraryCounts Libraries, string? CutReason, CodeChangeDto? Change);

    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/code-upload-keys", ListAsync).Require(Permissions.ManageCodeKeys);
        api.MapPost("/code-upload-keys", CreateAsync).Require(Permissions.ManageCodeKeys);
        api.MapPost("/code-upload-keys/{id:guid}/revoke", RevokeAsync).Require(Permissions.ManageCodeKeys);
    }

    /// <summary>Outside /api: no session, no cookie, and it answers before COVE is set up.</summary>
    public static void MapPipeline(IEndpointRouteBuilder app) => app.MapPost("/pipeline/code-scans", PipelineAsync).DisableAntiforgery();

    internal const int UploadsPerHour = 30;

    // shortcut: counted in this process only, like the questions to COVE AI. With several API replicas the limit is per replica; count in the database if that matters.
    private static readonly PartitionedRateLimiter<Guid> Hourly = PartitionedRateLimiter.Create<Guid, Guid>(key =>
        RateLimitPartition.GetSlidingWindowLimiter(key, _ => new SlidingWindowRateLimiterOptions { PermitLimit = UploadsPerHour, Window = TimeSpan.FromHours(1), SegmentsPerWindow = 12, QueueLimit = 0 }));

    private static CodeUploadKeyDto Dto(CodeUploadKey k, CodeSystemDto? system) =>
        new(k.Id, k.Name, system, k.RepositoryUrl is null ? null : new(k.RepositoryUrl, k.RepositoryKind, null), k.CreatedByName, k.CreatedAt, k.LastUsedAt, k.RevokedAt);

    private static async Task<IResult> ListAsync(CoveDbContext db, CancellationToken ct)
    {
        var rows = await db.CodeUploadKeys.AsNoTracking().OrderByDescending(k => k.CreatedAt).ThenBy(k => k.Id)
            .Select(k => new { Key = k, System = db.Systems.Where(s => s.Id == k.SystemId).Select(s => new CodeSystemDto(s.Id, s.Name)).FirstOrDefault() }).ToListAsync(ct);
        return Results.Ok(new { items = rows.Select(r => Dto(r.Key, r.System)) });
    }

    private static async Task<IResult> CreateAsync(CodeUploadKeyCreate body, HttpContext http, CoveDbContext db, ISiteContext site, CodeScanQueries q, TimeProvider clock, CancellationToken ct)
    {
        var name = CodeReviewIntake.Plain(body.Name ?? "", int.MaxValue);
        if (name.Length is 0 or > CodeReviewIntake.MaxName) return Problems.Invalid(http, "invalid_name", $"Give the project a name ({CodeReviewIntake.MaxName} characters at most).");
        CodeSystemDto? system = null;
        if (body.SystemId is { } systemId)
        {
            if (await q.SystemNameAsync(systemId, ct) is not { } systemName) return Problems.Invalid(http, "unknown_system", "This site has no such system.");
            system = new(systemId, systemName);
        }
        var (repository, kind) = ((string?)null, (string?)null);
        if (!string.IsNullOrWhiteSpace(body.Repository))
        {
            if (!RepositoryAddress.TryParse(body.Repository, out repository, out var problem)) return Problems.Invalid(http, "invalid_repository", problem);
            kind = await q.RepositoryKindAsync(repository, ct);
        }
        var (now, access) = (clock.GetUtcNow(), http.Access());
        var row = new CodeUploadKey { Name = name, SystemId = system?.Id, RepositoryUrl = repository, RepositoryKind = kind, CreatedBy = access.Subject, CreatedByName = CodeReviewIntake.Plain(access.DisplayName, 200), CreatedAt = now };
        var key = MachineKeys.Make(access.ActiveSite.Code, row.Id);
        row.KeyHash = MachineKeys.Digest(key);
        db.CodeUploadKeys.Add(row);
        db.AuditEvents.Add(Audit.Event(site, now, "codeUploadKey.created", "codeUploadKey", row.Id.ToString(), http.TraceIdentifier, new { row.Name }));
        await db.SaveChangesAsync(ct);
        return Results.Json(new CodeUploadKeyCreatedDto(key, Dto(row, system)), statusCode: 201);
    }

    private static async Task<IResult> RevokeAsync(Guid id, HttpContext http, CoveDbContext db, ISiteContext site, TimeProvider clock, CancellationToken ct)
    {
        if (await db.CodeUploadKeys.FirstOrDefaultAsync(k => k.Id == id, ct) is not { } key) return Problems.NotFound(http);
        if (key.RevokedAt is null)
        {
            var now = clock.GetUtcNow();
            (key.RevokedAt, key.RevokedBy, key.KeyHash) = (now, http.Access().Subject, null);
            db.AuditEvents.Add(Audit.Event(site, now, "codeUploadKey.revoked", "codeUploadKey", key.Id.ToString(), http.TraceIdentifier, new { key.Name }));
            await db.SaveChangesAsync(ct);
        }
        return Results.NoContent();
    }

    /// <summary>The key row that this request may use, with its site in scope; null for anything else, without saying why.</summary>
    private static async Task<CodeUploadKey?> AuthenticateAsync(HttpContext http, CoveDbContext db, SiteContext site, CancellationToken ct)
    {
        if (MachineKeys.Presented(http, "Bearer") is not var (key, id)) return null;
        if (await MachineKeys.ScopeAsync(key, $"codekey:{id:N}", db, site, ct) is null) return null;
        var row = await db.CodeUploadKeys.FirstOrDefaultAsync(k => k.Id == id && k.RevokedAt == null, ct);
        return row is not null && MachineKeys.Same(row.KeyHash, key) ? row : null;
    }

    private static async Task<IResult> PipelineAsync(HttpContext http, CoveDbContext db, SiteContext site, CodeScanQueries q, CoveOptions options, TimeProvider clock, CancellationToken ct)
    {
        if (await AuthenticateAsync(http, db, site, ct) is not { } key) return Problems.Unauthorized(http);
        using (var lease = Hourly.AttemptAcquire(key.Id))
            if (!lease.IsAcquired)
            {
                var wait = lease.TryGetMetadata(MetadataName.RetryAfter, out var after) && after > TimeSpan.Zero ? after : TimeSpan.FromMinutes(5);
                http.Response.Headers.RetryAfter = ((int)Math.Ceiling(wait.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
                return Problems.Create(http, 429, "rate_limited", "Too many uploads.", $"A key can send {UploadsPerHour} uploads an hour. Try again later.");
            }
        key.LastUsedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        return await CodeScanEndpoints.ReceiveAsync(http, site.Actor, options.CodeScan, async (form, file) =>
        {
            // The site, the name, the system and the repository are the key's. Whatever else the form says is not read.
            var reference = form["ref"].ToString().Trim() is { Length: > 0 } sent ? sent : null;
            if (reference is not null && key.RepositoryUrl is null) return Problems.Invalid(http, "invalid_repository", "This key has no repository address, so a branch, tag or commit means nothing. Leave out ref, or make a key with the address.");
            if (reference is not null && !RepositoryAddress.IsRef(reference)) return Problems.Invalid(http, "invalid_repository", "This is not a valid branch, tag or commit. Use letters, digits, dots, dashes, underscores and slashes.");
            // A system that is gone since the key was made is no reason to fail a build.
            var system = key.SystemId is { } id && await q.SystemNameAsync(id, ct) is { } systemName ? new CodeSystemDto(id, systemName) : null;
            await using var zip = file.OpenReadStream();
            var saved = await CodeReviewIntake.AddAsync(zip, new(key.Name, CodeReviewIntake.FileName(file.FileName), system, site.Actor, CodeReviewIntake.Plain("Pipeline key " + key.Name, 200),
                CodeScanSource.Pipeline, key.RepositoryUrl, key.RepositoryKind, reference), q, options.CodeScan, http.TraceIdentifier, ct,
                () => db.CodeUploadKeys.AsNoTracking().AnyAsync(k => k.Id == key.Id && k.RevokedAt == null, ct));
            var url = $"/code/{saved.Id}";
            // Against a review of its own only: a change against any other would tell the key something about code it did not send.
            return Results.Created(url, new PipelineReviewDto(saved.Id, saved.Name, url, saved.FilesRead, saved.FilesSkipped, saved.Counts, saved.Libraries, saved.CutReason, await q.ChangeAsync(saved.Id, site.Actor, ct)));
        }, ct);
    }
}
