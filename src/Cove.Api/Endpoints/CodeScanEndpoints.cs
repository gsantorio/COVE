using System.Globalization;
using System.Text;
using Cove.Api.Auth;
using Cove.Api.CodeReviews;
using Cove.Connectors.CodeScan;
using Cove.Connectors.CycloneDx;
using Cove.Data;
using Cove.Data.Pipeline;
using Cove.Data.Queries;
using Cove.Domain.Classification;
using Cove.Domain.Configuration;
using Cove.Domain.Entities;
using Cove.Domain.Vocabulary;
using Microsoft.AspNetCore.Http.Features;

namespace Cove.Api.Endpoints;

/// <summary>Code reviews: the list, one review with its findings, and the upload. The scan itself is in <see cref="CodeReviewIntake"/>.</summary>
public static class CodeScanEndpoints
{
    /// <summary>A sender that stalls is let go, because a review holds one of the few places in memory from its first byte on.</summary>
    private static readonly TimeSpan Upload = TimeSpan.FromMinutes(2);
    /// <summary>Room for the other parts of the form.</summary>
    private const int FormRoom = 1 << 20;

    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/code-scans", async (Guid? systemId, Guid? project, HttpContext http, CodeScanQueries q, CancellationToken ct) =>
            await q.ListAsync(systemId, project, s => MayDelete(http.Access(), s), ct) is { } items
                ? Results.Ok(new { items, total = items.Count, cut = items.Count >= CodeScanQueries.MaxRows })
                : Problems.NotFound(http)).Require(Permissions.ReadCode);

        // Whoever sends code may say which system it belongs to, also a role that may not open the systems.
        api.MapGet("/code-scans/systems", async (CodeScanQueries q, CancellationToken ct) => Results.Ok(new { items = await q.SystemsAsync(ct) })).RequireAny(Permissions.ScanCode, Permissions.ManageCodeKeys);

        api.MapGet("/code-scans/{id:guid}", async (Guid id, HttpContext http, CodeScanQueries q, CancellationToken ct) =>
            await q.FindAsync(id, s => MayDelete(http.Access(), s), ct) is { } scan ? Results.Ok(scan) : Problems.NotFound(http)).Require(Permissions.ReadCode);

        api.MapGet("/code-scans/{id:guid}/findings", async (Guid id, HttpContext http, CodeScanQueries q, Cursors cursors, CancellationToken ct) =>
        {
            var query = http.Request.Query;
            var classes = query["classification"].OfType<string>().Where(c => c.Length > 0).ToList();
            if (classes.Any(c => c is not (CryptoClass.Classical or CryptoClass.Hybrid or CryptoClass.PostQuantum or CryptoClass.Symmetric or CryptoClass.HashFunction or CryptoClass.Unknown)))
                return Problems.Invalid(http, "invalid_classification", "This class is not known.");
            var group = Common.Bounded(query["group"], 40);
            if (group is not null && !CodeGroup.All.Contains(group)) return Problems.Invalid(http, "invalid_group", "This group is not known.");
            var function = Common.Bounded(query["function"], 40);
            if (function is not null && !CodeFunction.All.Contains(function)) return Problems.Invalid(http, "invalid_function", "This function is not known.");
            var key = Common.QueryKey(http, "code-findings:" + id);
            var access = http.Access();
            if (!cursors.TryUnprotect(access, key, query["cursor"], out var raw)) return Problems.Invalid(http, "invalid_cursor", "The cursor does not belong to this query or scope.");
            var page = await q.FindingsAsync(id, group, classes, function, Common.Bounded(query["path"], 200), raw is null ? 0 : int.Parse(raw, CultureInfo.InvariantCulture), Common.Limit(http), ct,
                Common.Bounded(query["algorithm"], 100) is { } asked ? CryptoSubject.Read(asked) : null);
            return page is null ? Problems.NotFound(http) : Results.Ok(page with { NextCursor = page.NextCursor is null ? null : cursors.Protect(access, key, page.NextCursor) });
        }).Require(Permissions.ReadCode);

        api.MapGet("/code-scans/{id:guid}/gone", GoneAsync).Require(Permissions.ReadCode);
        api.MapGet("/code-scans/{id:guid}/export", ExportAsync).Require(Permissions.ReadCode);

        // The CSRF check of SiteScopeMiddleware covers this form, as it does every other upload.
        api.MapPost("/code-scans", UploadAsync).Require(Permissions.ScanCode).DisableAntiforgery();

        api.MapDelete("/code-scans/{id:guid}", async (Guid id, HttpContext http, CodeScanQueries q, CancellationToken ct) =>
        {
            if (await q.ToDeleteAsync(id, ct) is not { } scan) return Problems.NotFound(http);
            if (!MayDelete(http.Access(), scan)) return Problems.Forbidden(http, "Only the person who uploaded this review, or a platform administrator, can delete it.");
            await q.DeleteAsync(scan, http.TraceIdentifier, ct);
            return Results.NoContent();
        }).Require(Permissions.DeleteCodeScan);
    }

    private static async Task<IResult> GoneAsync(Guid id, HttpContext http, CodeScanQueries q, CancellationToken ct) =>
        await q.GoneAsync(id, ct) is { } page ? Results.Ok(page) : Problems.NotFound(http);

    private static async Task<IResult> ExportAsync(Guid id, HttpContext http, CodeScanQueries q, CoveDbContext db, ISiteContext site, TimeProvider clock, CancellationToken ct)
    {
        if (!http.Access().Export) return Problems.Forbidden(http, "Downloading a code review needs an account that may create and download reports.");
        var format = http.Request.Query["format"].ToString();
        if (format is not ("csv" or "sarif" or "cbom")) return Problems.Invalid(http, "invalid_format", "Choose csv, sarif or cbom.");
        if (!CbomEndpoints.TrySpec(http, out var spec) && format == "cbom") return CbomEndpoints.UnknownSpec(http);
        if (await q.ExportAsync(id, ct) is not { } export) return Problems.NotFound(http);
        var now = clock.GetUtcNow();
        byte[] file;
        try
        {
            file = format switch
            {
                "csv" => Encoding.UTF8.GetBytes(CodeReviewCsv.Write(export.Review, export.RepositoryKind)),
                "sarif" => CodeSarif.Write(export.Review),
                _ => CodeBom.Export(export.Review, $"{export.SiteId:N}/{id:N}", now, spec: spec).Json,
            };
        }
        catch (BomExportException ex) { return Problems.Invalid(http, "bom_not_exportable", ex.Message); }
        db.AuditEvents.Add(Audit.Event(site, now, "codeScan.exported", "codeScan", id.ToString(), http.TraceIdentifier, new { format, findings = export.Review.Findings.Count }));
        await db.SaveChangesAsync(ct);
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers.XContentTypeOptions = "nosniff";
        var (type, ending) = format switch { "csv" => ("text/csv; charset=utf-8", "csv"), "sarif" => ("application/sarif+json", "sarif"), _ => ("application/vnd.cyclonedx+json", "cdx.json") };
        return Results.File(file, type, $"cove-code-review-{id:N}.{ending}");
    }

    private static bool MayDelete(Access access, CodeScan scan) =>
        access.Has(Permissions.DeleteCodeScan) && (scan.UploadedBy == access.Subject || access.Roles.Contains(Roles.PlatformAdministrator));

    internal static Task<IResult> UploadAsync(HttpContext http, CodeScanQueries q, CoveOptions options, CancellationToken ct) => ReceiveAsync(http, http.Access().Subject, options.CodeScan, async (form, file) =>
    {
        var access = http.Access();
        var name = CodeReviewIntake.Plain(form["name"].ToString(), int.MaxValue);
        if (name.Length == 0) return Problems.Invalid(http, "invalid_name", "Give the project a name.");
        if (name.Length > CodeReviewIntake.MaxName) return Problems.Invalid(http, "invalid_name", $"The name can have {CodeReviewIntake.MaxName} characters at most.");
        CodeSystemDto? system = null;
        if (form["systemId"].ToString() is { Length: > 0 } text)
        {
            if (!Guid.TryParse(text, out var systemId) || await q.SystemNameAsync(systemId, ct) is not { } systemName) return Problems.Invalid(http, "unknown_system", "This site has no such system.");
            system = new(systemId, systemName);
        }
        var (repository, reference, kind) = ((string?)null, form["ref"].ToString().Trim() is { Length: > 0 } sent ? sent : null, (string?)null);
        if (form["repository"].ToString().Trim() is { Length: > 0 } address)
        {
            if (!RepositoryAddress.TryParse(address, out repository, out var problem)) return Problems.Invalid(http, "invalid_repository", problem);
            kind = await q.RepositoryKindAsync(repository, ct);
        }
        if (reference is not null && repository is null) return Problems.Invalid(http, "invalid_repository", "Give the address of the repository too. A branch, tag or commit means nothing without it.");
        if (reference is not null && !RepositoryAddress.IsRef(reference)) return Problems.Invalid(http, "invalid_repository", "This is not a valid branch, tag or commit. Use letters, digits, dots, dashes, underscores and slashes.");
        await using var zip = file.OpenReadStream();
        var saved = await CodeReviewIntake.AddAsync(zip, new(name, CodeReviewIntake.FileName(file.FileName), system, access.Subject, access.DisplayName, CodeScanSource.Upload, repository, kind, reference), q, options.CodeScan, http.TraceIdentifier, ct);
        return Results.Created($"/api/v1/code-scans/{saved.Id}", saved);
    }, ct);

    /// <summary>
    /// Reads the form with the zip into memory and passes it on, whoever sends it. The turn of <paramref name="who"/> and a place in memory are held until the end.
    /// </summary>
    internal static async Task<IResult> ReceiveAsync(HttpContext http, string who, CodeScanOptions limits, Func<IFormCollection, IFormFile, Task<IResult>> review, CancellationToken ct)
    {
        if (!http.Request.HasFormContentType) return Problems.Invalid(http, "invalid_content_type", "Send multipart/form-data with a name and a file.");
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size) size.MaxRequestBodySize = limits.MaxUploadBytes + FormRoom;
        if (http.Request.ContentLength > limits.MaxUploadBytes + FormRoom) return CodeReviewIntake.TooLarge(http, limits);
        using var turn = CodeReviewIntake.Begin(who);
        if (turn is null) return CodeReviewIntake.Busy(http, "Your other upload is still running. Wait until it is done, then try again.");
        using var place = CodeReviewIntake.Enter();
        if (place is null) return CodeReviewIntake.Full(http);
        try
        {
            IFormCollection form;
            using (var patience = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                patience.CancelAfter(Upload);
                // The threshold is above the largest part that is accepted, so no part ever goes to a temporary file.
                form = await http.Request.ReadFormAsync(new FormOptions { MemoryBufferThreshold = (int)limits.MaxUploadBytes + FormRoom, MultipartBodyLengthLimit = limits.MaxUploadBytes, ValueCountLimit = 16, ValueLengthLimit = 4096 }, patience.Token);
            }
            var file = form.Files.GetFile("file");
            if (file is null || file.Length == 0) return Problems.Invalid(http, "missing_part", "Choose a zip file with source code.");
            return await review(form, file);
        }
        catch (CodeScanException ex) { return Problems.Invalid(http, ex.Code, ex.Message); }
        catch (CodeReviewBusyException ex) { return CodeReviewIntake.Busy(http, ex.Message); }
        catch (CodeReviewStoppedException) { return Problems.Unauthorized(http); }
        catch (BadHttpRequestException ex) when (ex.StatusCode == 413) { return CodeReviewIntake.TooLarge(http, limits); }
        // What the form reader throws for a part over its limit, for a form with too much else in it, and for one it cannot read.
        catch (InvalidDataException ex) when (ex.Message.StartsWith("Multipart body length limit", StringComparison.Ordinal)) { return CodeReviewIntake.TooLarge(http, limits); }
        catch (InvalidDataException ex) { return Problems.Invalid(http, "invalid_form", ex.Message.Contains("limit", StringComparison.OrdinalIgnoreCase) ? "The form holds more than a name, a system, a repository and a zip file." : "The upload could not be read. Try again."); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return Problems.Create(http, 408, "upload_too_slow", "The upload took too long.", "The file did not arrive in 2 minutes. Upload a smaller part of the code."); }
    }
}
