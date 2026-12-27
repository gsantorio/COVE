using System.Security.Cryptography;
using System.Text;
using Cove.Api.Auth;
using Cove.Api.Divers;
using Cove.Connectors.Abstractions;
using Cove.Data;
using Cove.Data.Pipeline;
using Cove.Data.Policy;
using Cove.Data.Storage;
using Cove.Domain;
using Cove.Domain.Classification;
using Cove.Domain.Configuration;
using Cove.Domain.Entities;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;

namespace Cove.Api.Endpoints;

/// <summary>
/// Divers (owner's amendment to COVE-Build.md, 2026-12-23). People request and revoke divers under /api/v1, inside
/// their site. A host fetches its installer and enrolls under /divers with a one-time token, then delivers with a key.
/// The site is part of the token and the key, and a row only matches inside that site, so a forged site finds nothing.
/// </summary>
public static class DiverEndpoints
{
    public static readonly TimeSpan TokenLifetime = TimeSpan.FromHours(1);

    public sealed record DiverKindDto(string Kind, string Name, string Summary, string Brings, bool StandIn, bool Available, string Platform, IReadOnlyList<string> Installs, int? ReportsEveryMinutes);
    public sealed record DiverDto(Guid Id, string Code, string Name, string Kind, string KindName, string Brings, bool StandIn, string Target, string Status, string SourceCode,
        string? Hostname, string? ReportedVersion, string RequestedBy, DateTimeOffset RequestedAt, DateTimeOffset? EnrolledAt, DateTimeOffset? LastSeenAt, DateTimeOffset? LastDeliveryAt,
        DateTimeOffset? RevokedAt, DateTimeOffset? InstallExpiresAt, int? ReportsEveryMinutes, bool Overdue, bool UpdateAvailable);
    /// <summary>The token is returned once, when it is made. COVE keeps only its digest.</summary>
    public sealed record InstallDto(string Token, string Path, DateTimeOffset ExpiresAt);
    public sealed record DiverCreatedDto(DiverDto Diver, InstallDto Install);
    public sealed record DiverCreate(string? Kind, string? Name, string? Target);
    public sealed record EnrolRequest(string? Token, string? Hostname, string? Version);
    public sealed record PublicNameDto(string Name, string Basis, string AddedBy, DateTimeOffset AddedAt, string? LastState, DateTimeOffset? LastScanAt);
    /// <summary>Confirmed must be true: the person states that the organization owns the name or may test it.</summary>
    public sealed record PublicNameCreate(string? Name, string? Basis, bool? Confirmed);

    private static PublicNameDto Dto(DiverPublicName n) => new(n.Name, n.Basis, n.AddedBy, n.AddedAt, n.LastState, n.LastScanAt);

    /// <summary>A stand-in payload is offered only where sample data is enabled, in the demo and development environments.</summary>
    private static bool Available(DiverKind kind, CoveOptions options) => !kind.StandIn || (options.Demo.SampleDataEnabled && options.Environment is "Demo" or "Development");

    private static DiverDto Dto(Diver d, string sourceCode, DateTimeOffset now)
    {
        var kind = DiverCatalog.Find(d.Kind);
        return new(d.Id, d.Code, d.Name, d.Kind, kind?.Name ?? d.Kind, kind?.Brings ?? "Evidence", kind?.StandIn ?? false, d.Target, d.Status, sourceCode, d.Hostname, d.ReportedVersion,
            d.RequestedBy, d.RequestedAt, d.EnrolledAt, d.LastSeenAt, d.LastDeliveryAt, d.RevokedAt,
            d.Status == DiverStatus.Awaiting && d.EnrolTokenExpiresAt > now ? d.EnrolTokenExpiresAt : null, kind?.ReportsEveryMinutes,
            // Connected is what the diver was when it last spoke. Quiet for too long is said, not left to be worked out.
            d.Status == DiverStatus.Connected && DiverSchedule.Overdue(d.Kind, d.LastSeenAt ?? d.EnrolledAt, now),
            // A working diver that states another version than the one this build ships can be updated.
            d.Status == DiverStatus.Connected && kind?.Version is { } current && d.ReportedVersion?.StartsWith(current, StringComparison.Ordinal) != true);
    }

    /// <summary>True when two IPv4 blocks in canonical a.b.c.d/n form share any address: one then contains the other.</summary>
    internal static bool Overlaps(string one, string other)
    {
        static (uint Network, int Bits)? Parse(string block)
        {
            var parts = block.Split('/');
            if (parts.Length != 2 || !System.Net.IPAddress.TryParse(parts[0], out var ip) || ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork || !int.TryParse(parts[1], out var bits) || bits is < 0 or > 32) return null;
            var b = ip.GetAddressBytes();
            return ((uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]), bits);
        }
        if (Parse(one) is not { } a || Parse(other) is not { } c) return false;
        var shared = Math.Min(a.Bits, c.Bits);
        return shared == 0 || a.Network >> (32 - shared) == c.Network >> (32 - shared);
    }

    private static InstallDto Issue(Diver diver, string siteCode, DateTimeOffset now)
    {
        var token = siteCode + "." + MachineKeys.Random();
        diver.EnrolTokenHash = MachineKeys.Digest(token);
        diver.EnrolTokenExpiresAt = now + TokenLifetime;
        return new(token, "/divers/install/" + token, diver.EnrolTokenExpiresAt.Value);
    }

    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/divers/kinds", (CoveOptions options) =>
            Results.Ok(new { items = DiverCatalog.Kinds.Select(k => new DiverKindDto(k.Kind, k.Name, k.Summary, k.Brings, k.StandIn, Available(k, options), k.Platform, k.Installs, k.ReportsEveryMinutes)) }))
            .Require(Permissions.ReadConnectors);

        api.MapGet("/divers", async (CoveDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var rows = await (from d in db.Divers.AsNoTracking()
                              join s in db.SourceInstances.AsNoTracking() on d.SourceInstanceId equals s.Id
                              orderby d.RequestedAt descending
                              select new { d, s.Code }).ToListAsync(ct);
            var now = clock.GetUtcNow();
            return Results.Ok(new { items = rows.Select(r => Dto(r.d, r.Code, now)) });
        }).Require(Permissions.ReadConnectors);

        api.MapPost("/divers", async (DiverCreate body, HttpContext http, CoveDbContext db, ConnectorService connectors, ISiteContext site, CoveOptions options, TimeProvider clock, CancellationToken ct) =>
        {
            // A diver creates a source and starts new observation, so it is an administrator action like creating a source.
            if (!http.Access().Roles.Contains(Roles.PlatformAdministrator)) return Problems.Forbidden(http, "Only a platform administrator deploys a diver.");
            var kind = DiverCatalog.Find(body.Kind);
            if (kind is null) return Problems.Invalid(http, "unknown_diver_kind", "This release has no diver of that kind.");
            if (!Available(kind, options)) return Problems.Invalid(http, "diver_unavailable", "This release has only a stand-in for that diver, for the demo environment only.");
            var name = body.Name?.Trim() ?? "";
            var target = body.Target?.Trim() ?? "";
            if (name.Length is 0 or > 200) return Problems.Invalid(http, "invalid_name", "Give the diver a name (200 characters at most).");
            if (target.Length is 0 or > 400) return Problems.Invalid(http, "target_required", "Say where the diver will run and what it may observe (400 characters at most).");
            if (kind.Kind == DiverCatalog.TlsScan)
            {
                // The range is what the diver scans, so it is checked here and written into its script by COVE.
                if (DiverCatalog.ScanRange(target) is not { } range)
                    return Problems.Invalid(http, "invalid_range", "Give the range to scan as a private IPv4 block of at most 1024 addresses, for example 192.168.50.0/24.");
                target = range;
            }
            if (kind.Kind == DiverCatalog.TlsScan)
            {
                // A range inside, or around, one that is already scanned would test the same addresses twice.
                var scanned = await db.Divers.Where(d => d.Kind == kind.Kind && d.Status != DiverStatus.Revoked).Select(d => d.Target).ToListAsync(ct);
                if (scanned.FirstOrDefault(other => Overlaps(other, target)) is { } existing)
                    return Problems.Conflict(http, "diver_exists", $"A scan diver already covers {existing}, which shares addresses with {target}. Open it under Connections instead of adding a second one.");
            }
            // Two divers of one kind on one target would report the same things twice, under two names.
            if (await db.Divers.AnyAsync(d => d.Kind == kind.Kind && d.Target == target && d.Status != DiverStatus.Revoked, ct))
                return Problems.Conflict(http, "diver_exists", "A diver of this kind already covers that target. Open it under Connections instead of adding a second one.");
            var access = http.Access();
            var now = clock.GetUtcNow();
            var code = "diver-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4));
            // The name of a revoked diver is free for the diver that takes its place: same kind, same target, so the same
            // connection goes on and what the first one delivered is not reported a second time under another name.
            var before = await (from d in db.Divers join s in db.SourceInstances on d.SourceInstanceId equals s.Id where s.Name == name && s.RemovedAt == null select new { Diver = d, Source = s }).ToListAsync(ct);
            SourceInstance source;
            try
            {
                source = before.Count > 0 && before.All(b => b.Diver.Status == DiverStatus.Revoked && b.Diver.Kind == kind.Kind && b.Diver.Target == target) ? before[0].Source
                    : await connectors.CreateAsync(new ConnectorCreate(code, name, kind.AdapterKind, null, null, false, null, null), ct);
            }
            catch (WorkflowException ex) { return Problems.Create(http, ex.Status, ex.Code, "The diver's connection could not be created.", ex.Message); }
            var diver = new Diver { Code = code, Name = name, Kind = kind.Kind, Target = target, Status = DiverStatus.Awaiting, SourceInstanceId = source.Id, RequestedBy = access.Subject, RequestedAt = now };
            var install = Issue(diver, access.ActiveSite.Code, now);
            db.Divers.Add(diver);
            db.AuditEvents.Add(Audit.Event(site, now, "diver.requested", "diver", diver.Id.ToString(), http.TraceIdentifier, new { diver.Code, diver.Kind, diver.Target, kind.StandIn }));
            await db.SaveChangesAsync(ct);
            return Results.Json(new DiverCreatedDto(Dto(diver, source.Code, now), install), statusCode: 201);
        }).Require(Permissions.WriteConnectors);

        api.MapPost("/divers/{id:guid}/install", async (Guid id, HttpContext http, CoveDbContext db, ISiteContext site, TimeProvider clock, CancellationToken ct) =>
        {
            if (!http.Access().Roles.Contains(Roles.PlatformAdministrator)) return Problems.Forbidden(http, "Only a platform administrator deploys a diver.");
            var diver = await db.Divers.FirstOrDefaultAsync(d => d.Id == id, ct);
            if (diver is null) return Problems.NotFound(http);
            // An enrolled diver gets a new command too: run on the same computer it replaces the diver's program and
            // keeps its key; run on another computer it enrolls there, and the key the old computer holds stops working.
            if (diver.Status == DiverStatus.Revoked) return Problems.Conflict(http, "diver_revoked", "A revoked diver cannot be installed again. Deploy a new one.");
            var now = clock.GetUtcNow();
            var install = Issue(diver, http.Access().ActiveSite.Code, now);
            db.AuditEvents.Add(Audit.Event(site, now, "diver.install_reissued", "diver", diver.Id.ToString(), http.TraceIdentifier, new { diver.Code, AlreadyEnrolled = diver.EnrolledAt is not null }));
            await db.SaveChangesAsync(ct);
            return Results.Ok(install);
        }).Require(Permissions.WriteConnectors);

        api.MapPost("/divers/{id:guid}/revoke", async (Guid id, HttpContext http, CoveDbContext db, ISiteContext site, TimeProvider clock, CancellationToken ct) =>
        {
            var diver = await db.Divers.FirstOrDefaultAsync(d => d.Id == id, ct);
            if (diver is null) return Problems.NotFound(http);
            var now = clock.GetUtcNow();
            if (diver.Status != DiverStatus.Revoked)
            {
                diver.Status = DiverStatus.Revoked;
                diver.RevokedAt = now;
                diver.EnrolTokenHash = null;
                diver.EnrolTokenExpiresAt = null;
                diver.KeyHash = null;
                db.AuditEvents.Add(Audit.Event(site, now, "diver.revoked", "diver", diver.Id.ToString(), http.TraceIdentifier, new { diver.Code }));
                await db.SaveChangesAsync(ct);
            }
            var sourceCode = await db.SourceInstances.Where(s => s.Id == diver.SourceInstanceId).Select(s => s.Code).FirstAsync(ct);
            return Results.Ok(Dto(diver, sourceCode, now));
        }).Require(Permissions.WriteConnectors);

        // Public names (owner's decision, 2026-12-24). The scan diver tests a name outside its private range only
        // while that exact name stands here, listed by a platform administrator who states the basis for testing it.
        api.MapGet("/divers/{id:guid}/names", async (Guid id, HttpContext http, CoveDbContext db, CancellationToken ct) =>
        {
            if (!await db.Divers.AnyAsync(d => d.Id == id && d.Kind == DiverCatalog.TlsScan, ct)) return Problems.NotFound(http);
            var rows = await db.DiverPublicNames.AsNoTracking().Where(n => n.DiverId == id && n.RemovedAt == null).OrderBy(n => n.Name).ToListAsync(ct);
            return Results.Ok(new { items = rows.Select(Dto), max = PublicName.MaxPerDiver });
        }).Require(Permissions.ReadConnectors);

        api.MapPost("/divers/{id:guid}/names", async (Guid id, PublicNameCreate body, HttpContext http, CoveDbContext db, ISiteContext site, TimeProvider clock, CancellationToken ct) =>
        {
            if (!http.Access().Roles.Contains(Roles.PlatformAdministrator)) return Problems.Forbidden(http, "Only a platform administrator lists a public name for a scan.");
            var diver = await db.Divers.FirstOrDefaultAsync(d => d.Id == id && d.Kind == DiverCatalog.TlsScan, ct);
            if (diver is null) return Problems.NotFound(http);
            if (diver.Status == DiverStatus.Revoked) return Problems.Conflict(http, "diver_revoked", "This diver is revoked and scans nothing.");
            var name = PublicName.Normalize(body.Name);
            if (!PublicName.IsValid(name))
                return Problems.Invalid(http, "invalid_name", "Give one full host name, for example www.example.com. An address, a range, a wildcard or a web address with https:// is not accepted.");
            if (!PublicNameBasis.IsKnown(body.Basis)) return Problems.Invalid(http, "basis_required", "Say whether your organization owns this name or has written permission to test it.");
            if (body.Confirmed != true) return Problems.Invalid(http, "confirmation_required", "Confirm that your organization owns this name or has written permission to test it. No name is tested without that statement.");
            var standing = await db.DiverPublicNames.Where(n => n.DiverId == id && n.RemovedAt == null).Select(n => n.Name).ToListAsync(ct);
            if (standing.Contains(name)) return Problems.Conflict(http, "name_listed", "That name is already on this diver's list.");
            if (standing.Count >= PublicName.MaxPerDiver) return Problems.Conflict(http, "too_many_names", $"A diver tests {PublicName.MaxPerDiver} public names at most. Remove one first.");
            var now = clock.GetUtcNow();
            var row = new DiverPublicName { DiverId = id, Name = name, Basis = body.Basis!, AddedBy = http.Access().Subject, AddedAt = now };
            db.DiverPublicNames.Add(row);
            db.AuditEvents.Add(Audit.Event(site, now, "diver.public_name_added", "diver", diver.Id.ToString(), http.TraceIdentifier, new { diver.Code, name, basis = row.Basis, confirmed = true }));
            await db.SaveChangesAsync(ct);
            return Results.Json(Dto(row), statusCode: 201);
        }).Require(Permissions.WriteConnectors);

        api.MapDelete("/divers/{id:guid}/names/{name}", async (Guid id, string name, HttpContext http, CoveDbContext db, ISiteContext site, TimeProvider clock, CancellationToken ct) =>
        {
            if (!http.Access().Roles.Contains(Roles.PlatformAdministrator)) return Problems.Forbidden(http, "Only a platform administrator removes a public name from a scan.");
            var wanted = PublicName.Normalize(name);
            var row = await db.DiverPublicNames.FirstOrDefaultAsync(n => n.DiverId == id && n.Name == wanted && n.RemovedAt == null, ct);
            if (row is null) return Problems.NotFound(http);
            var now = clock.GetUtcNow();
            row.RemovedAt = now;
            row.RemovedBy = http.Access().Subject;
            var code = await db.Divers.Where(d => d.Id == id).Select(d => d.Code).FirstOrDefaultAsync(ct);
            db.AuditEvents.Add(Audit.Event(site, now, "diver.public_name_removed", "diver", id.ToString(), http.TraceIdentifier, new { Code = code, name = wanted }));
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).Require(Permissions.WriteConnectors);
    }

    /// <summary>The enrolled diver that presents this key, with its site in scope; null for anything else.</summary>
    private static async Task<Diver?> AuthenticateAsync(HttpContext http, CoveDbContext db, SiteContext site, CancellationToken ct)
    {
        if (MachineKeys.Presented(http, "Diver") is not var (key, id)) return null;
        var found = await MachineKeys.ScopeAsync(key, "diver", db, site, ct);
        if (found is null) return null;
        var diver = await db.Divers.FirstOrDefaultAsync(d => d.Id == id && d.Status == DiverStatus.Connected, ct);
        if (diver is null || !MachineKeys.Same(diver.KeyHash, key)) return null;
        site.Set(found.Id, "diver:" + diver.Code, "machine");
        // A diver says which version it is each time it calls, so an update on the host shows here without a new
        // enrollment. Every caller of this method saves the diver.
        var version = http.Request.Headers["X-Cove-Diver-Version"].ToString();
        if (version.Length > 0 && version.All(c => c is >= ' ' and <= '~')) diver.ReportedVersion = Common.Bounded(version, 64);
        return diver;
    }

    public static void MapHost(IEndpointRouteBuilder app)
    {
        var hosts = app.MapGroup("/divers");

        hosts.MapGet("/install/{token}", async (string token, HttpContext http, CoveDbContext db, SiteContext site, CoveOptions options, TimeProvider clock, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            var diver = await MachineKeys.ScopeAsync(token, "diver", db, site, ct) is null ? null : await AwaitingAsync(db, token, clock.GetUtcNow(), ct);
            var kind = DiverCatalog.Find(diver?.Kind);
            if (diver is null || kind is null || !Available(kind, options)) return Results.Text("echo 'COVE diver: this install command is not valid, or it has expired.' >&2; exit 1\n", "text/x-shellscript", statusCode: 404);
            return kind.Kind switch
            {
                DiverCatalog.TlsScan => Results.Text(DiverCatalog.TlsScanInstaller(diver.Code, token, diver.Target), "text/x-shellscript"),
                DiverCatalog.CipherazziWindows => Results.Text(DiverCatalog.CipherazziWindowsInstaller(diver.Code, token), "text/plain"),
                DiverCatalog.ZeekForward or DiverCatalog.CertificateForward => Results.Text(DiverCatalog.ForwardInstaller(kind, diver.Code, token), "text/x-shellscript"),
                _ => Results.Text(DiverCatalog.StandInInstaller(kind, diver.Code, token), "text/x-shellscript"),
            };
        });

        hosts.MapPost("/enrol", async (EnrolRequest body, HttpContext http, CoveDbContext db, SiteContext site, TimeProvider clock, CancellationToken ct) =>
        {
            var token = body.Token ?? "";
            var now = clock.GetUtcNow();
            var found = await MachineKeys.ScopeAsync(token, "diver", db, site, ct);
            var diver = found is null ? null : await AwaitingAsync(db, token, now, ct);
            if (found is null || diver is null) return Problems.Create(http, 403, "enrolment_refused", "Enrollment was refused.", "The token is not valid, was already used, or has expired.");
            var key = MachineKeys.Make(found.Code, diver.Id);
            var replaced = diver.EnrolledAt is not null;
            diver.Status = DiverStatus.Connected;
            diver.KeyHash = MachineKeys.Digest(key);
            diver.EnrolTokenHash = null;
            diver.EnrolTokenExpiresAt = null;
            diver.EnrolledAt = now;
            diver.LastSeenAt = now;
            diver.Hostname = Common.Bounded(body.Hostname, 255);
            diver.ReportedVersion = Common.Bounded(body.Version, 64);
            site.Set(found.Id, "diver:" + diver.Code, "machine");
            db.AuditEvents.Add(Audit.Event(site, now, "diver.enrolled", "diver", diver.Id.ToString(), http.TraceIdentifier, new { diver.Code, diver.Hostname, diver.ReportedVersion, ReplacedEarlierKey = replaced }));
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { key });
        });

        // A diver with nothing new to send still says it is alive, so a quiet computer is told apart from a broken diver.
        hosts.MapPost("/hello", async (HttpContext http, CoveDbContext db, SiteContext site, TimeProvider clock, CancellationToken ct) =>
        {
            var diver = await AuthenticateAsync(http, db, site, ct);
            if (diver is null) return Problems.Unauthorized(http);
            diver.LastSeenAt = clock.GetUtcNow();
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        // The names a scan diver may test, one to a line. The diver asks before every scan, so a name taken off the
        // list is not tested again.
        hosts.MapGet("/names", async (HttpContext http, CoveDbContext db, SiteContext site, TimeProvider clock, CancellationToken ct) =>
        {
            var diver = await AuthenticateAsync(http, db, site, ct);
            if (diver is null) return Problems.Unauthorized(http);
            if (diver.Kind != DiverCatalog.TlsScan) return Problems.NotFound(http);
            var names = await db.DiverPublicNames.AsNoTracking().Where(n => n.DiverId == diver.Id && n.RemovedAt == null).OrderBy(n => n.Name).Select(n => n.Name).ToListAsync(ct);
            diver.LastSeenAt = clock.GetUtcNow();
            await db.SaveChangesAsync(ct);
            return Results.Text(string.Concat(names.Select(n => n + "\n")), "text/plain");
        });

        hosts.MapGet("/sample", async (HttpContext http, CoveDbContext db, SiteContext site, CoveOptions options, TimeProvider clock, CancellationToken ct) =>
        {
            var diver = await AuthenticateAsync(http, db, site, ct);
            if (diver is null) return Problems.Unauthorized(http);
            var kind = DiverCatalog.Find(diver.Kind);
            var sample = kind is { StandIn: true } && Available(kind, options) ? DiverCatalog.OpenSample(kind) : null;
            if (kind is null || sample is null) return Problems.NotFound(http);
            diver.LastSeenAt = clock.GetUtcNow();
            await db.SaveChangesAsync(ct);
            return Results.Stream(sample, kind.ContentType);
        });

        hosts.MapPost("/deliveries", async (HttpContext http, CoveDbContext db, SiteContext site, ImportIntake intake, CoveOptions options, TimeProvider clock, CancellationToken ct) =>
        {
            var diver = await AuthenticateAsync(http, db, site, ct);
            if (diver is null) return Problems.Unauthorized(http);
            var kind = DiverCatalog.Find(diver.Kind);
            var source = await db.SourceInstances.FirstOrDefaultAsync(s => s.Id == diver.SourceInstanceId, ct);
            if (kind is null || source is null) return Problems.NotFound(http);
            var body = http.Request.Body;
            List<DiverPublicName> listed = [];
            IReadOnlyList<(string Name, string State)> states = [];
            if (kind.Kind == DiverCatalog.TlsScan)
            {
                // A scan is checked against what this diver may scan before any of it is read as evidence.
                var buffer = new MemoryStream();
                var piece = new byte[81920];
                int read;
                while ((read = await http.Request.Body.ReadAsync(piece, ct)) > 0)
                {
                    if (buffer.Length + read > options.Limits.MaxUploadBytes) return Problems.TooLarge(http, options.Limits.MaxUploadBytes);
                    buffer.Write(piece, 0, read);
                }
                listed = await db.DiverPublicNames.Where(n => n.DiverId == diver.Id && n.RemovedAt == null).ToListAsync(ct);
                var scope = ScanScope.Check(buffer.GetBuffer().AsMemory(0, (int)buffer.Length), diver.Target, listed.Select(n => n.Name).ToHashSet(StringComparer.Ordinal));
                if (scope.Refusal is { } why)
                {
                    var at = clock.GetUtcNow();
                    diver.LastSeenAt = at;
                    db.AuditEvents.Add(Audit.Event(site, at, "diver.delivery_refused", "diver", diver.Id.ToString(), http.TraceIdentifier, new { diver.Code, reason = why }));
                    await db.SaveChangesAsync(ct);
                    return Problems.Create(http, 422, "outside_scope", "The delivery was not accepted.", why);
                }
                states = scope.Names;
                buffer.Position = 0;
                body = buffer;
            }
            try
            {
                var manifest = new FileManifest { SourceCode = source.Code, ContentType = kind.ContentType, Format = kind.Format, FileName = diver.Code + "." + kind.Format };
                // A stand-in's sample is checked like any delivery but never published: recorded data from elsewhere
                // must not be counted as this site's evidence.
                var (run, _) = await intake.AcceptAsync(source, kind.StandIn ? "preview" : "commit", manifest, body, null, "diver.delivery", http.TraceIdentifier, ct);
                var now = clock.GetUtcNow();
                foreach (var (name, state) in states)
                    if (listed.FirstOrDefault(n => n.Name == name) is { } row) (row.LastState, row.LastScanAt) = (state, now);
                diver.LastSeenAt = now;
                diver.LastDeliveryAt = now;
                await db.SaveChangesAsync(ct);
                return Results.Json(new { import = run.PublicId, run.Status }, statusCode: 202);
            }
            catch (UploadTooLargeException ex) { return Problems.TooLarge(http, ex.Limit); }
            catch (BadHttpRequestException ex) when (ex.StatusCode == 413) { return Problems.TooLarge(http, options.Limits.MaxUploadBytes); }
            catch (ImportRequestException ex) { return Problems.Create(http, ex.Status, ex.Code, "The delivery was not accepted.", ex.Message); }
        });
    }

    private static async Task<Diver?> AwaitingAsync(CoveDbContext db, string token, DateTimeOffset now, CancellationToken ct)
    {
        var digest = MachineKeys.Digest(token);
        return await db.Divers.FirstOrDefaultAsync(d => d.EnrolTokenHash == digest && d.Status != DiverStatus.Revoked && d.EnrolTokenExpiresAt > now, ct);
    }
}
