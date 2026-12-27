using System.Globalization;
using System.Text.Json;
using Cove.Api.Auth;
using Cove.Connectors.Abstractions;
using Cove.Data;
using Cove.Data.Pipeline;
using Cove.Data.Queries;
using Cove.Data.Storage;
using Cove.Domain.Configuration;
using Cove.Domain.Entities;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;

namespace Cove.Api.Endpoints;

public static class ImportEndpoints
{
    private const string IdempotencyHeader = "Idempotency-Key";
    public sealed record AcceptedDto(string Id, string Status, string StatusUrl);

    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/imports", async (HttpContext http, ReadQueries q, Cursors cursors, CoveDbContext db, CancellationToken ct) =>
        {
            if (!cursors.TryUnprotect(http.Access(), "imports", http.Request.Query["cursor"], out var raw)) return Problems.Invalid(http, "invalid_cursor", "The cursor does not belong to this query or scope.");
            var access = http.Access();
            var before = raw is null ? (long?)null : long.Parse(raw, CultureInfo.InvariantCulture);
            // A machine sees the runs of its own source only, here as when it asks for one by its ID.
            var page = access.Kind == "machine" ? await OwnImportsAsync(db, access.BoundSourceId, before, Common.Limit(http), ct) : await q.ImportsAsync(before, Common.Limit(http), ct);
            return Results.Ok(new Page<ImportRunDto>(page.Items, page.NextCursor is null ? null : cursors.Protect(access, "imports", page.NextCursor)));
        }).Require(Permissions.ReadImports);

        api.MapGet("/imports/{id}", async (string id, HttpContext http, ReadQueries q, InventoryQueries inventory, CoveDbContext db, CancellationToken ct) =>
        {
            // Authorization is rechecked on every poll; a run in another site or for another machine's source is concealed.
            var run = await q.FindImportAsync(id, ct);
            if (run is null || !CanSee(http.Access(), run)) return Problems.NotFound(http);
            var source = await db.SourceInstances.AsNoTracking().FirstAsync(s => s.Id == run.SourceInstanceId, ct);
            var dto = ReadQueries.ToDto(run, source);
            // Names of records are detail. The person who sent the file holds them already; anyone else needs the permission.
            if (run.Status == ImportStatus.Previewed && (run.RequestedBy == http.Access().Subject || http.Access().Has(Permissions.ReadDetail)))
                dto = dto with { Sample = await q.ImportSampleAsync(run.Id, ct) };
            // Addresses are detail: a machine that only delivers, or a role that sees no detail, gets the counts alone.
            if (http.Access().Has(Permissions.ReadDetail) && Cove.Domain.Vocabulary.ImportStatus.IsTerminal(run.Status) && await inventory.ScannedOutsideInventoryAsync(run.SourceInstanceId, run.Id, ct) is { Total: > 0 } outside)
                dto = dto with { NotInInventory = outside };
            return Results.Ok(dto);
        }).Require(Permissions.ReadImports);

        api.MapGet("/imports/{id}/errors", async (string id, HttpContext http, ReadQueries q, Cursors cursors, CancellationToken ct) =>
        {
            var run = await q.FindImportAsync(id, ct);
            if (run is null || !CanSee(http.Access(), run)) return Problems.NotFound(http);
            var key = "import-errors:" + id;
            if (!cursors.TryUnprotect(http.Access(), key, http.Request.Query["cursor"], out var raw)) return Problems.Invalid(http, "invalid_cursor", "The cursor does not belong to this query or scope.");
            var access = http.Access();
            var page = await q.ImportErrorsAsync(run.Id, raw is null ? null : long.Parse(raw, CultureInfo.InvariantCulture), Common.Limit(http), ct);
            return Results.Ok(new Page<RowDiagnosticDto>(page.Items, page.NextCursor is null ? null : cursors.Protect(access, key, page.NextCursor)));
        }).Require(Permissions.ReadImports);

        api.MapPost("/imports/preview", (HttpContext http, CoveDbContext db, ImportIntake intake, CoveOptions options, CancellationToken ct) =>
            MultipartAsync(http, db, intake, options, "preview", null, "imports.preview", ct)).Require(Permissions.WriteImports).DisableAntiforgery();

        // Multipart file and scoped manifest, validated and enqueued. The source must be registered with the matching adapter.
        foreach (var (route, kind) in new[] { ("/ingest/cbom", "cyclonedx.json"), ("/ingest/nessus", "tenable.nessus-xml"), ("/ingest/tenable-attachments", "tenable.cipher-inventory-attachment"), ("/ingest/context", "cove.context"), ("/ingest/facts", "cove.facts"), ("/ingest/adcs", "adcs.export"), ("/ingest/sccm", "sccm.inventory-export") })
            api.MapPost(route, (HttpContext http, CoveDbContext db, ImportIntake intake, CoveOptions options, CancellationToken ct) =>
                MultipartAsync(http, db, intake, options, "commit", kind, "ingest." + kind, ct)).Require(Permissions.WriteImports).DisableAntiforgery();

        // A signed offline package. The body is the package itself; origin and integrity are verified before any file is staged.
        api.MapPost("/ingest/offline-package", async (HttpContext http, Cove.Api.Offline.OfflineIntake offline, CancellationToken ct) =>
        {
            if (!offline.Configured) return Problems.Create(http, 409, "offline_not_configured", "Offline packages are not enabled.", "To accept offline packages, first set this instance's name and a trust store.");
            var access = http.Access();
            if (access.Kind == "machine") return Problems.Forbidden(http, "Only a person can send an offline package. That person is recorded as having received it.");
            // The verifier needs a seekable stream; the copy is bounded by the package limit.
            var limit = Cove.Offline.PackageLimits.Default.MaxPackageBytes;
            var scratch = Path.Combine(Path.GetTempPath(), "cove-offline-upload-" + Guid.NewGuid().ToString("N"));
            try
            {
                await using var file = new FileStream(scratch, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.DeleteOnClose);
                var buffer = new byte[81920];
                long total = 0;
                int read;
                while ((read = await http.Request.Body.ReadAsync(buffer, ct)) > 0)
                {
                    if ((total += read) > limit) return Problems.TooLarge(http, limit);
                    await file.WriteAsync(buffer.AsMemory(0, read), ct);
                }
                file.Position = 0;
                var (accepted, code, message, checks) = await offline.AcceptAsync(file, access, http.TraceIdentifier, ct);
                if (accepted is not null) return Results.Json(new { accepted.PackageId, accepted.OriginSite, accepted.OriginLabel, accepted.KeyId, accepted.Imports, checks }, statusCode: 202);
                return Results.Json(new { type = "https://cove.example.test/problems/" + code, title = "The offline package was refused.", status = 422, detail = message, code, traceId = http.TraceIdentifier, checks }, statusCode: 422, contentType: "application/problem+json");
            }
            catch (BadHttpRequestException ex) when (ex.StatusCode == 413) { return Problems.TooLarge(http, limit); }
        }).Require(Permissions.WriteImports).DisableAntiforgery();
        api.MapGet("/offline-packages", async (CoveDbContext db, CancellationToken ct) =>
            Results.Ok(new { items = await db.OfflinePackages.AsNoTracking().OrderByDescending(p => p.ReceivedAt).Take(500).Select(p => new { p.PackageId, p.Status, p.KeyId, p.OriginSite, p.OriginLabel, p.FailedCheck, p.FailureCode, p.FileCount, p.ReceivedBy, p.ReceivedAt }).ToListAsync(ct) })).Require(Permissions.ReadImports);

        api.MapPost("/imports/{id}/commit", async (string id, HttpContext http, ReadQueries q, ImportIntake intake, CancellationToken ct) =>
        {
            var preview = await q.FindImportAsync(id, ct);
            if (preview is null || !CanSee(http.Access(), preview)) return Problems.NotFound(http);
            try
            {
                var run = await intake.CommitPreviewAsync(preview, http.TraceIdentifier, ct);
                return Accepted(http, run);
            }
            catch (ImportRequestException ex) { return Problems.Create(http, ex.Status, ex.Code, "The preview cannot be committed.", ex.Message); }
        }).Require(Permissions.WriteImports);

        api.MapPost("/ingest/cipherazzi", (HttpContext http, CoveDbContext db, ImportIntake intake, CoveOptions options, CancellationToken ct) =>
            IngestBodyAsync(http, db, intake, options, "cipherazzi.publisher-jsonl", "ingest.cipherazzi", null, ct)).Require(Permissions.WriteImports);

        api.MapPost("/ingest/observations", async (HttpContext http, CoveDbContext db, ImportIntake intake, CoveOptions options, IEvidenceStore store, CancellationToken ct) =>
        {
            // The batch names its source; the server still derives the site from the principal and checks the binding.
            http.Request.EnableBuffering(bufferThreshold: 1 << 20, bufferLimit: options.Limits.MaxUploadBytes);
            string? sourceId = null;
            try
            {
                using var doc = await JsonDocument.ParseAsync(http.Request.Body, new JsonDocumentOptions { MaxDepth = options.Limits.MaxJsonDepth }, ct);
                if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("sourceId", out var s) && s.ValueKind == JsonValueKind.String) sourceId = s.GetString();
            }
            catch (JsonException) { return Problems.Invalid(http, "malformed_document", "The body is not valid JSON."); }
            catch (BadHttpRequestException) { return Problems.TooLarge(http, options.Limits.MaxUploadBytes); }
            catch (IOException) { return Problems.TooLarge(http, options.Limits.MaxUploadBytes); }
            if (string.IsNullOrWhiteSpace(sourceId)) return Problems.Invalid(http, "missing_field", "sourceId is required.");
            http.Request.Body.Position = 0;
            return await IngestBodyAsync(http, db, intake, options, "cove.observations", "ingest.observations", sourceId, ct);
        }).Require(Permissions.WriteImports);
    }

    private static async Task<IResult> MultipartAsync(HttpContext http, CoveDbContext db, ImportIntake intake, CoveOptions options, string mode, string? adapterKind, string operation, CancellationToken ct)
    {
        if (!http.Request.HasFormContentType) return Problems.Invalid(http, "invalid_content_type", "Send multipart/form-data with a manifest and a file.");
        var form = await http.Request.ReadFormAsync(ct);
        var file = form.Files.GetFile("file");
        var manifestText = form["manifest"].ToString();
        if (file is null || string.IsNullOrWhiteSpace(manifestText)) return Problems.Invalid(http, "missing_part", "Send both the manifest and the file.");
        FileManifest? manifest;
        try { manifest = JsonSerializer.Deserialize<FileManifest>(manifestText, Canonical.Json); }
        catch (JsonException) { return Problems.Invalid(http, "invalid_manifest", "The manifest is not valid JSON for a file manifest."); }
        if (manifest is null || string.IsNullOrWhiteSpace(manifest.SourceCode)) return Problems.Invalid(http, "invalid_manifest", "The manifest must name a sourceCode.");
        var source = await ResolveSourceAsync(http, db, manifest.SourceCode, adapterKind, ct);
        if (source is null) return Problems.Invalid(http, "unknown_source", "No connection of this site takes this kind of file under that code, or you may not send files to it.");
        await using var stream = file.OpenReadStream();
        return await AcceptAsync(http, intake, options, source, mode, manifest with { FileName = SafeName(file.FileName), ContentType = file.ContentType }, stream, operation, ct);
    }

    private static async Task<IResult> IngestBodyAsync(HttpContext http, CoveDbContext db, ImportIntake intake, CoveOptions options, string adapterKind, string operation, string? sourceCode, CancellationToken ct)
    {
        var source = await ResolveSourceAsync(http, db, sourceCode ?? http.Request.Headers["X-Cove-Source"].ToString(), adapterKind, ct);
        if (source is null) return Problems.Invalid(http, "unknown_source", "This site has no connection of that kind that you may send files to.");
        var manifest = new FileManifest { SourceCode = source.Code, ContentType = http.Request.ContentType };
        return await AcceptAsync(http, intake, options, source, "commit", manifest, http.Request.Body, operation, ct);
    }

    private static async Task<IResult> AcceptAsync(HttpContext http, ImportIntake intake, CoveOptions options, SourceInstance source, string mode, FileManifest manifest, Stream content, string operation, CancellationToken ct)
    {
        var key = http.Request.Headers[IdempotencyHeader].ToString();
        if (key.Length > 128) return Problems.Invalid(http, "invalid_idempotency_key", "Idempotency-Key is limited to 128 characters.");
        try
        {
            var (run, _) = await intake.AcceptAsync(source, mode, manifest, content, key.Length == 0 ? null : key, operation, http.TraceIdentifier, ct);
            return Accepted(http, run);
        }
        catch (UploadTooLargeException ex) { return Problems.TooLarge(http, ex.Limit); }
        catch (BadHttpRequestException ex) when (ex.StatusCode == 413) { return Problems.TooLarge(http, options.Limits.MaxUploadBytes); }
        catch (IdempotencyConflictException) { return Problems.Conflict(http, "idempotency_conflict", "This Idempotency-Key was already used with different content."); }
        catch (ImportRequestException ex) { return Problems.Create(http, ex.Status, ex.Code, "The file was not accepted.", ex.Message); }
    }

    private static IResult Accepted(HttpContext http, ImportRun run)
    {
        var url = "/api/v1/imports/" + run.PublicId;
        http.Response.Headers.Location = url;
        return Results.Json(new AcceptedDto(run.PublicId, run.Status, url), statusCode: 202);
    }

    /// <summary>
    /// Interactive callers may name any source in their site. A machine principal is confined to its registered source,
    /// whatever the request names.
    /// </summary>
    private static async Task<SourceInstance?> ResolveSourceAsync(HttpContext http, CoveDbContext db, string? code, string? adapterKind, CancellationToken ct)
    {
        var access = http.Access();
        SourceInstance? source;
        if (access.Kind == "machine")
        {
            if (access.BoundSourceId is not { } bound) return null;
            source = await db.SourceInstances.AsNoTracking().FirstOrDefaultAsync(s => s.Id == bound && s.RemovedAt == null, ct);
            if (source is null || (!string.IsNullOrWhiteSpace(code) && !string.Equals(source.Code, code, StringComparison.Ordinal))) return null;
        }
        else
        {
            if (string.IsNullOrWhiteSpace(code)) return null;
            source = await db.SourceInstances.AsNoTracking().FirstOrDefaultAsync(s => s.Code == code && s.RemovedAt == null, ct);
        }
        return source is null || (adapterKind is not null && source.AdapterKind != adapterKind) ? null : source;
    }

    private static async Task<Page<ImportRunDto>> OwnImportsAsync(CoveDbContext db, Guid? sourceId, long? before, int limit, CancellationToken ct)
    {
        if (await db.SourceInstances.AsNoTracking().FirstOrDefaultAsync(s => s.Id == sourceId, ct) is not { } source) return new([], null);
        var runs = await db.ImportRuns.AsNoTracking().Where(r => r.SourceInstanceId == source.Id && (before == null || r.Number < before)).OrderByDescending(r => r.Number).Take(limit + 1).ToListAsync(ct);
        return new([.. runs.Take(limit).Select(r => ReadQueries.ToDto(r, source))], runs.Count > limit ? runs[limit - 1].Number.ToString(CultureInfo.InvariantCulture) : null);
    }

    private static bool CanSee(Access access, ImportRun run) => access.Kind != "machine" || access.BoundSourceId == run.SourceInstanceId;

    private static string? SafeName(string? name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        var leaf = Path.GetFileName(name.Replace('\\', '/'));
        var clean = new string([.. leaf.Where(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_')]);
        return clean.Length > 120 ? clean[..120] : clean;
    }
}
