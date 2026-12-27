using Cove.Api.Assistant;
using Cove.Api.Auth;
using Cove.Api.CodeReviews;
using Cove.Connectors.CodeScan;
using Cove.Data;
using Cove.Data.Pipeline;
using Cove.Data.Queries;
using Cove.Domain.Configuration;
using Cove.Domain.Entities;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Cove.Api.Endpoints;

/// <summary>Code hosts: servers with repositories that a platform administrator lets COVE fetch code from, and the fetch itself.</summary>
public static class CodeHostEndpoints
{
    /// <param name="TokenEnding">Null unless the reader may set up connections. The token itself is never returned.</param>
    public sealed record CodeHostDto(Guid Id, string Name, string Kind, string BaseUrl, bool TokenSet, string? TokenEnding, string ChangedBy, DateTimeOffset ChangedAt);
    /// <param name="Token">Left out: keep what is set, if the address is the same. Empty: no token. It is encrypted and never sent back.</param>
    public sealed record CodeHostSetUp(string? Name, string? Kind, string? BaseUrl, string? Token = null);
    public sealed record CodeHostTestDto(bool Ok, string Message);
    /// <param name="Repository">owner/name, or for GitLab group/sub/project.</param>
    public sealed record FromRepository(Guid CodeHostId, string? Repository, string? Ref = null, string? Name = null, Guid? SystemId = null);

    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/code-hosts", ListAsync).RequireAny(Permissions.ScanCode, Permissions.ReadConnectors);
        api.MapPost("/code-hosts", CreateAsync).Require(Permissions.CreateConnectors);
        api.MapPut("/code-hosts/{id:guid}", UpdateAsync).Require(Permissions.CreateConnectors);
        api.MapDelete("/code-hosts/{id:guid}", RemoveAsync).Require(Permissions.CreateConnectors);
        api.MapPost("/code-hosts/{id:guid}/test", TestAsync).Require(Permissions.WriteConnectors).RequireRateLimiting(ProviderEndpoints.TestLimit);
        api.MapPost("/code-scans/from-repository", FromRepositoryAsync).Require(Permissions.ScanCode).RequireRateLimiting(FetchLimit);
    }

    /// <summary>Fetches of one person a minute, so nobody uses up what the code host allows the site's token.</summary>
    public const string FetchLimit = "code-host-fetch";
    internal const int FetchesPerMinute = 20;

    private const int MaxName = 100;

    private static CodeHostDto Dto(CodeHost h, Access access) =>
        new(h.Id, h.Name, h.Kind, h.BaseUrl, h.TokenProtected is not null, access.Has(Permissions.CreateConnectors) ? h.TokenEnding : null, h.ChangedByName, h.ChangedAt);

    private static Task<CodeHost?> FindAsync(CoveDbContext db, Guid id, CancellationToken ct) => db.CodeHosts.FirstOrDefaultAsync(h => h.Id == id && h.RemovedAt == null, ct);

    private static async Task<IResult> ListAsync(HttpContext http, CoveDbContext db, CancellationToken ct) =>
        Results.Ok(new { items = (await db.CodeHosts.AsNoTracking().Where(h => h.RemovedAt == null).OrderBy(h => h.Name).ToListAsync(ct)).Select(h => Dto(h, http.Access())) });

    private static Task<IResult> CreateAsync(CodeHostSetUp body, HttpContext http, CoveDbContext db, ISiteContext site, IDataProtectionProvider protection, TimeProvider clock, CancellationToken ct) =>
        SaveAsync(null, body, http, db, site, protection, clock, ct);

    private static async Task<IResult> UpdateAsync(Guid id, CodeHostSetUp body, HttpContext http, CoveDbContext db, ISiteContext site, IDataProtectionProvider protection, TimeProvider clock, CancellationToken ct) =>
        await FindAsync(db, id, ct) is { } host ? await SaveAsync(host, body, http, db, site, protection, clock, ct) : Problems.NotFound(http);

    private static async Task<IResult> SaveAsync(CodeHost? host, CodeHostSetUp body, HttpContext http, CoveDbContext db, ISiteContext site, IDataProtectionProvider protection, TimeProvider clock, CancellationToken ct)
    {
        var name = CodeReviewIntake.Plain(body.Name ?? "", int.MaxValue);
        if (name.Length is 0 or > MaxName) return Problems.Invalid(http, "invalid_name", $"Give the connection a name ({MaxName} characters at most).");
        if (body.Kind is not { } kind || !CodeHostKind.IsKnown(kind)) return Problems.Invalid(http, "invalid_kind", "Choose GitHub or GitLab.");
        var (address, problem) = CodeHostClient.Address(kind, body.BaseUrl);
        if (address is null) return Problems.Invalid(http, "invalid_address", problem!);

        var (stored, ending) = (host?.TokenProtected, host?.TokenEnding);
        var had = stored is not null;
        if (body.Token?.Trim() is { } typed)
        {
            // Never repeated in the answer, whatever was sent.
            if (typed.Length > 0 && !AssistantKeys.LooksLikeKey(typed))
                return Problems.Invalid(http, "invalid_token", $"That does not look like a token. Paste it as GitHub or GitLab gave it, without spaces ({AssistantKeys.MaxLength} characters at most).");
            (stored, ending) = typed.Length == 0 ? (null, null) : (CodeHostTokens.Protect(protection, http.Access().ActiveSite.Id, typed), AssistantKeys.Ending(typed));
        }
        // Nothing said about the token: it stays, but it goes only where the person who gave it meant it to go.
        else if (had && host!.BaseUrl != address)
            return Problems.Invalid(http, "token_needed", "The address is new. Give the token again, so that the old one is not sent there by mistake.");
        var token = !string.IsNullOrWhiteSpace(body.Token) ? "set" : had && stored is null ? "removed" : had ? "kept" : "none";

        var other = host?.Id;
        if (await db.CodeHosts.AnyAsync(h => h.Name == name && h.RemovedAt == null && h.Id != other, ct)) return Taken(http);
        var (now, access, created) = (clock.GetUtcNow(), http.Access(), host is null);
        if (host is null) db.CodeHosts.Add(host = new CodeHost { Name = name, Kind = kind, BaseUrl = address, ChangedBy = "", ChangedByName = "" });
        (host.Name, host.Kind, host.BaseUrl, host.TokenProtected, host.TokenEnding) = (name, kind, address, stored, ending);
        (host.ChangedBy, host.ChangedByName, host.ChangedAt) = (access.Subject, CodeReviewIntake.Plain(access.DisplayName, 200), now);
        // What happened to the token, and never the token or its ending.
        db.AuditEvents.Add(Audit.Event(site, now, created ? "codeHost.created" : "codeHost.updated", "codeHost", host.Id.ToString(), http.TraceIdentifier, new { host.Name, host.Kind, address, token }));
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return Changed(http); }
        catch (DbUpdateException e) when (InstanceEndpoints.IsDuplicate(e)) { return Taken(http); }
        return created ? Results.Json(Dto(host, access), statusCode: 201) : Results.Ok(Dto(host, access));
    }

    private static IResult Taken(HttpContext http) => Problems.Conflict(http, "name_taken", "Another connection has this name.");

    /// <summary>The row is not the one that was read. Saving would pair a token with an address it was not given for, or put one on a removed row.</summary>
    private static IResult Changed(HttpContext http) => Problems.Conflict(http, "stale_version", "The connection changed while your request was being applied. Nothing was saved. Look at it again, then retry.");

    private static async Task<IResult> RemoveAsync(Guid id, HttpContext http, CoveDbContext db, ISiteContext site, TimeProvider clock, CancellationToken ct)
    {
        if (await FindAsync(db, id, ct) is not { } host) return Problems.NotFound(http);
        var (now, access) = (clock.GetUtcNow(), http.Access());
        var token = host.TokenProtected is null ? "none" : "removed";
        // The row stays as a record of what COVE could reach. Its token goes at once.
        (host.RemovedAt, host.TokenProtected, host.TokenEnding) = (now, null, null);
        (host.ChangedBy, host.ChangedByName, host.ChangedAt) = (access.Subject, CodeReviewIntake.Plain(access.DisplayName, 200), now);
        db.AuditEvents.Add(Audit.Event(site, now, "codeHost.removed", "codeHost", host.Id.ToString(), http.TraceIdentifier, new { host.Name, host.Kind, token }));
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return Changed(http); }
        return Results.NoContent();
    }

    private static async Task<IResult> TestAsync(Guid id, HttpContext http, CoveDbContext db, ISiteContext site, CodeHostClient client, TimeProvider clock, CancellationToken ct)
    {
        if (await FindAsync(db, id, ct) is not { } host) return Problems.NotFound(http);
        CodeHostTestDto result;
        try
        {
            await client.TestAsync(host, ct);
            result = new(true, host.TokenProtected is null ? $"{host.Name} answered. No token is set, so only public repositories can be fetched." : $"{host.Name} answered and took the token.");
        }
        catch (CodeHostException ex) { result = new(false, ex.Message); }
        db.AuditEvents.Add(Audit.Event(site, clock.GetUtcNow(), "codeHost.tested", "codeHost", host.Id.ToString(), http.TraceIdentifier, new { host.Name, host.Kind, result.Ok }));
        await db.SaveChangesAsync(ct);
        return Results.Ok(result);
    }

    private static async Task<IResult> FromRepositoryAsync(FromRepository body, HttpContext http, CoveDbContext db, CodeScanQueries q, CodeHostClient client, CoveOptions options, ISiteContext site, TimeProvider clock, CancellationToken ct)
    {
        var limits = options.CodeScan;
        var access = http.Access();
        if (await db.CodeHosts.AsNoTracking().FirstOrDefaultAsync(h => h.Id == body.CodeHostId && h.RemovedAt == null, ct) is not { } host)
            return Problems.Create(http, 404, "unknown_code_host", "The resource was not found.", "This site has no such connection to GitHub or GitLab.");
        // Everything is checked before COVE calls anyone.
        if (CodeHostClient.Repository(host.Kind, body.Repository) is not { } repository || !RepositoryAddress.TryParse($"{host.BaseUrl}/{repository}", out var url, out _))
            return Problems.Invalid(http, "invalid_repository", host.Kind == CodeHostKind.GitHub ? "Give the repository as owner/name, for example example/payroll." : "Give the repository with its groups, for example example/hr/payroll.");
        var reference = body.Ref?.Trim() is { Length: > 0 } sent ? sent : null;
        if (reference is not null && !CodeHostClient.IsRef(reference))
            return Problems.Invalid(http, "invalid_repository", "This is not a valid branch, tag or commit. Use letters, digits, dots, dashes, underscores and slashes.");
        var last = repository[(repository.LastIndexOf('/') + 1)..];
        var name = CodeReviewIntake.Plain(body.Name ?? "", int.MaxValue) is { Length: > 0 } given ? given : CodeReviewIntake.Plain(last, CodeReviewIntake.MaxName);
        if (name.Length > CodeReviewIntake.MaxName) return Problems.Invalid(http, "invalid_name", $"The name can have {CodeReviewIntake.MaxName} characters at most.");
        CodeSystemDto? system = null;
        if (body.SystemId is { } systemId)
        {
            if (await q.SystemNameAsync(systemId, ct) is not { } systemName) return Problems.Invalid(http, "unknown_system", "This site has no such system.");
            system = new(systemId, systemName);
        }
        using var turn = CodeReviewIntake.Begin(access.Subject);
        if (turn is null) return CodeReviewIntake.Busy(http, "Your other review is still running. Wait until it is done, then try again.");
        using var place = CodeReviewIntake.Enter();
        if (place is null) return CodeReviewIntake.Full(http);
        try
        {
            using var zip = await client.FetchAsync(host, repository, reference, limits.MaxUploadBytes, ct);
            var saved = await CodeReviewIntake.AddAsync(zip, new(name, CodeReviewIntake.FileName(last + ".zip"), system, access.Subject, access.DisplayName, CodeScanSource.Repository, url, host.Kind, reference, new(host.Name, repository)), q, limits, http.TraceIdentifier, ct);
            return Results.Created($"/api/v1/code-scans/{saved.Id}", saved);
        }
        catch (CodeHostException ex) when (ex.Code == CodeHostException.TooLarge) { return await RefusedAsync(ex.Code, CodeReviewIntake.TooLarge(http, limits)); }
        catch (CodeHostException ex) { return await RefusedAsync(ex.Code, Problems.Create(http, 502, ex.Code, "The code could not be fetched.", ex.Message)); }
        catch (CodeScanException ex) { return await RefusedAsync(ex.Code, Problems.Invalid(http, ex.Code, ex.Message)); }
        catch (CodeReviewBusyException ex) { return await RefusedAsync("code_scan_busy", CodeReviewIntake.Busy(http, ex.Message)); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            await RefusedAsync("canceled", Results.Empty);
            throw;
        }

        // COVE called another server because this person asked. That is recorded also when no review came of it, and after they left.
        async Task<IResult> RefusedAsync(string problem, IResult answer)
        {
            db.ChangeTracker.Clear(); // a review that was about to be saved
            db.AuditEvents.Add(Audit.Event(site, clock.GetUtcNow(), "codeScan.fetch_refused", "codeHost", host.Id.ToString(), http.TraceIdentifier, new { host.Name, repository, problem }));
            await db.SaveChangesAsync(CancellationToken.None);
            return answer;
        }
    }
}
