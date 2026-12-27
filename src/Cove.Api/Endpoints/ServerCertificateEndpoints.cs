using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Cove.Api.Auth;
using Cove.Api.Tls;
using Cove.Data;
using Cove.Data.Pipeline;
using Cove.Data.Tls;
using Cove.Domain.Entities;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Cove.Api.Endpoints;

/// <summary>
/// COVE's own certificate and the authorities it trusts, for root and instance administrators; SiteScopeMiddleware lets nobody else in. A private key
/// goes in here, or is made here, and never comes out.
/// </summary>
public static class ServerCertificateEndpoints
{
    /// <summary>The rate limit on what changes something: keys and signatures cost the server work.</summary>
    public const string ChangeLimit = "certificate-changes";
    public const int MostRequests = 10, MostStored = 20, MostAuthorities = 200;
    /// <summary>Enough for an authority that was renewed again and again. Who signed whom is tried with each of the same name, for each line of the list.</summary>
    public const int MostOfOneName = 10;

    public sealed record ChainPartDto(string Subject, string Issuer, DateTimeOffset NotAfter, string Fingerprint);
    /// <param name="DaysLeft">Until browsers refuse it: until its own end, or that of <paramref name="EndsFirst"/>.</param>
    /// <param name="EndsFirst">The authority above it that ends before it does.</param>
    public sealed record CertificateDto(IReadOnlyList<string> Names, string Subject, string Issuer, DateTimeOffset NotBefore, DateTimeOffset NotAfter, int DaysLeft, string KeyType, string Fingerprint, bool SelfSigned, string Judgment, IReadOnlyList<ChainPartDto> Chain, ChainPartDto? EndsFirst);
    /// <param name="KeyShared">Another stored certificate has the same key, so removing this one does not destroy it.</param>
    public sealed record StoredCertificateDto(Guid Id, CertificateDto Certificate, bool Brought, bool InUse, bool KeyShared, DateTimeOffset StoredAt, string StoredBy);
    public sealed record CertificateRequestDto(Guid Id, IReadOnlyList<string> Names, string KeyType, string RequestPem, DateTimeOffset CreatedAt, string CreatedBy);
    public sealed record WayBackDto(Guid? CertificateId, CertificateDto? Certificate);
    /// <param name="Address">The host in the browser's address.</param>
    /// <param name="Source">installer or console. Null where COVE does not answer on HTTPS.</param>
    /// <param name="AssignedUnusable">One is assigned in the console, but this server's key ring does not open its key.</param>
    /// <param name="UnusableId">Which one that is, among those stored.</param>
    public sealed record ServerCertificateDto(string Address, bool AnswersOnHttps, string? Source, CertificateDto? InUse, bool AssignedUnusable, Guid? UnusableId, WayBackDto? WayBack, CertificateDto? Installer,
        IReadOnlyList<string> SuggestedNames, IReadOnlyList<CertificateRequestDto> Requests, IReadOnlyList<StoredCertificateDto> Stored);
    public sealed record StoredResultDto(StoredCertificateDto Stored, IReadOnlyList<string> Notes);

    public sealed record NewRequest(IReadOnlyList<string>? Names, string? KeyType, string? Organization, string? Unit, string? Locality, string? State, string? Country);
    public sealed record SignedRequest(string? CertificatePem);
    /// <param name="Confirmed">The person has read that it is a server's own certificate, and wants it all the same.</param>
    public sealed record AuthoritiesRequest(string? CertificatePem, bool Confirmed = false);
    public sealed record BroughtRequest(string? CertificatePem, string? KeyPem, string? Pkcs12, string? Passphrase);
    public sealed record AssignmentRequest(Guid? CertificateId, bool AcceptOtherAddress = false);

    /// <param name="MissingIssuer">The authority above it that COVE does not know. Until that one is here too, this one has no effect.</param>
    public sealed record TrustedAuthorityDto(Guid Id, string Subject, string Issuer, DateTimeOffset NotBefore, DateTimeOffset NotAfter, int DaysLeft, string KeyType, string Fingerprint, string? MissingIssuer, DateTimeOffset AddedAt, string AddedBy);

    private static ChainPartDto Part(X509Certificate2 o) => new(ServerCertificates.Name(o.SubjectName), ServerCertificates.Name(o.IssuerName), ServerCertificates.To(o), ServerCertificates.Fingerprint(o));

    private static CertificateDto Show(ServerTls.Shown one, string address, DateTimeOffset now)
    {
        var i = ServerCertificates.Describe(one.Certificate, now);
        return new(i.Names, i.Subject, i.Issuer, i.NotBefore, i.NotAfter, ServerTls.DaysLeft(one, now), i.KeyType, i.Fingerprint, i.SelfSigned, ServerTls.Judge(one, address, now),
            [.. one.Above.Select(Part)], ServerCertificates.EndsFirst(one.Certificate, one.Above) is { } first ? Part(first) : null);
    }

    private static async Task<Dictionary<string, string>> NamesAsync(CoveDbContext db, IEnumerable<string> subjects, CancellationToken ct)
    {
        var wanted = subjects.Distinct(StringComparer.Ordinal).ToList();
        return await db.Accounts.AsNoTracking().Where(a => wanted.Contains(a.Subject)).ToDictionaryAsync(a => a.Subject, a => a.DisplayName, ct);
    }

    private static string KeyTypeOf(ServerCertificate row)
    {
        var request = CertificateRequest.LoadSigningRequestPem(row.RequestPem!, HashAlgorithmName.SHA256);
        using var rsa = request.PublicKey.GetRSAPublicKey();
        if (rsa is not null) return $"RSA {rsa.KeySize}";
        using var ec = request.PublicKey.GetECDsaPublicKey();
        return $"ECDSA P-{ec!.KeySize}";
    }

    private static async Task<IReadOnlyList<StoredCertificateDto>> StoredAsync(CoveDbContext db, ServerTls tls, string address, DateTimeOffset now, CancellationToken ct)
    {
        var rows = await db.ServerCertificates.AsNoTracking().OrderByDescending(c => c.StoredAt).ThenBy(c => c.Id).ToListAsync(ct);
        var names = await NamesAsync(db, rows.Select(r => r.CreatedBy), ct);
        return [.. rows.Where(r => r.CertificatePem is not null).Select(r => new StoredCertificateDto(r.Id, Show(ServerTls.Read(r.CertificatePem!), address, now), r.RequestPem is null, r.Id == tls.InUseId,
            rows.Exists(o => o.Id != r.Id && o.KeyFingerprint == r.KeyFingerprint), r.StoredAt!.Value, names.GetValueOrDefault(r.CreatedBy, r.CreatedBy)))];
    }

    private static async Task<ServerCertificateDto> OverviewAsync(HttpContext http, CoveDbContext db, ServerTls tls, DateTimeOffset now, CancellationToken ct)
    {
        await tls.RefreshAsync(ct);
        var address = http.Request.Host.Host;
        var state = await db.InstanceState.AsNoTracking().SingleAsync(ct);
        var stored = await StoredAsync(db, tls, address, now, ct);
        var pending = await db.ServerCertificates.AsNoTracking().Where(c => c.CertificatePem == null).OrderByDescending(c => c.CreatedAt).ToListAsync(ct);
        var names = await NamesAsync(db, pending.Select(r => r.CreatedBy), ct);
        var https = tls.AnswersOnHttps;
        var installer = tls.Installer is { } own && https ? Show(own, address, now) : null;
        var inUse = !https ? null : tls.InUseId is { } id ? stored.First(s => s.Id == id).Certificate : installer;
        // Forward and back: from the installer's file the way back is to the one that was used before it, if there was one.
        var back = !https ? null
            : state.PreviousServerCertificateId is { } before ? new WayBackDto(before, stored.First(s => s.Id == before).Certificate)
            : state.ServerCertificateId is not null ? new WayBackDto(null, installer) : null;
        // An authority signs no name that only this machine uses.
        var suggested = new[] { address }.Concat(inUse?.Names ?? []).Select(ServerCertificates.HostName).OfType<string>()
            .Where(n => n != "localhost" && !(System.Net.IPAddress.TryParse(n, out var ip) && System.Net.IPAddress.IsLoopback(ip))).Distinct(StringComparer.Ordinal).Take(ServerCertificates.MostNames).ToList();
        return new(address, https, !https ? null : tls.InUseId is null ? "installer" : "console", inUse, https && tls.AssignedIsUnusable, https && tls.AssignedIsUnusable ? state.ServerCertificateId : null, back, installer, suggested,
            [.. pending.Select(r => new CertificateRequestDto(r.Id, r.RequestedNames.Split(' '), KeyTypeOf(r), r.RequestPem!, r.CreatedAt, names.GetValueOrDefault(r.CreatedBy, r.CreatedBy)))], stored);
    }

    /// <summary>The database holds an assignment and its certificate together.</summary>
    private static bool IsStillNeeded(DbUpdateException e) => e.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.ForeignKeyViolation or Npgsql.PostgresErrorCodes.RestrictViolation };
    private static IResult Refused(HttpContext http, CertificateRefusedException e) => Problems.Invalid(http, e.Code, e.Message);
    private static IResult KeyUnreadable(HttpContext http) => Problems.Conflict(http, "key_unreadable", "This server's key ring does not open the key of this certificate, so the certificate cannot be used. Make a new request.");
    private static IResult TooMany(HttpContext http) => Problems.Conflict(http, "too_many_stored", $"This server keeps {MostStored} certificates at most. Remove one that you no longer need.");
    private static string? Part(string? text, int most, string what) => string.IsNullOrWhiteSpace(text) ? null : AccountRules.Name(text, most) ?? throw new CertificateRefusedException("invalid_subject", $"{what} is {most} characters at most.");

    /// <summary>The last look before a certificate is kept, and its row.</summary>
    private static async Task<IResult> KeepAsync(HttpContext http, CoveDbContext db, SiteContext site, ServerTls tls, ServerCertificate row, ServerCertificates.Chain chain, string action, DateTimeOffset now, CancellationToken ct)
    {
        var pem = chain.ToPem();
        if (tls.Open(row, pem) is null) return KeyUnreadable(http);
        (row.CertificatePem, row.Fingerprint, row.StoredAt) = (pem, ServerCertificates.Fingerprint(chain.Leaf), now);
        db.AuditEvents.Add(Audit.Event(site, now, action, "serverCertificate", row.Id.ToString(), http.TraceIdentifier,
            new { fingerprint = row.Fingerprint, names = ServerCertificates.NamesOf(chain.Leaf).Take(10), issuer = ServerCertificates.Name(chain.Leaf.IssuerName), notAfter = ServerCertificates.To(chain.Leaf) }));
        await db.SaveChangesAsync(ct);
        return Results.Json(new StoredResultDto((await StoredAsync(db, tls, http.Request.Host.Host, now, ct)).Single(s => s.Id == row.Id), chain.Notes), statusCode: 201);
    }

    public static void Map(RouteGroupBuilder instance)
    {
        var own = instance.MapGroup("/server-certificate");

        own.MapGet("", async (HttpContext http, CoveDbContext db, ServerTls tls, TimeProvider clock, CancellationToken ct) => Results.Ok(await OverviewAsync(http, db, tls, clock.GetUtcNow(), ct)));

        own.MapPost("/requests", async (NewRequest body, HttpContext http, CoveDbContext db, SiteContext site, ServerTls tls, TimeProvider clock, CancellationToken ct) =>
        {
            var given = (body.Names ?? []).Where(n => !string.IsNullOrWhiteSpace(n)).ToList();
            if (given.Count is 0 or > ServerCertificates.MostNames) return Problems.Invalid(http, "invalid_names", $"Give 1 to {ServerCertificates.MostNames} names.");
            var names = new List<string>();
            foreach (var n in given)
            {
                if (ServerCertificates.HostName(n) is not { } name) return Problems.Invalid(http, "invalid_names", $"\"{new string([.. n.Take(80).Where(c => !char.IsControl(c))])}\" is not a host name or an IP address. Leave out https:// and the port.");
                if (!names.Contains(name, StringComparer.Ordinal)) names.Add(name);
            }
            if (body.KeyType is null || !ServerCertificates.KeyTypes.Contains(body.KeyType, StringComparer.Ordinal)) return Problems.Invalid(http, "invalid_key_type", "The key type is ecdsa-p256, ecdsa-p384 or rsa-3072.");
            ServerCertificates.Organization organization;
            try
            {
                organization = new(Part(body.Organization, 64, "The organization"), Part(body.Unit, 64, "The department"), Part(body.Locality, 128, "The city"), Part(body.State, 128, "The state or province"),
                    string.IsNullOrWhiteSpace(body.Country) ? null : body.Country.Trim() is { Length: 2 } two && two.All(char.IsAsciiLetter) ? two.ToUpperInvariant() : throw new CertificateRefusedException("invalid_subject", "The country is a code of two letters, such as US."));
            }
            catch (CertificateRefusedException e) { return Refused(http, e); }
            if (await db.ServerCertificates.CountAsync(c => c.CertificatePem == null, ct) >= MostRequests) return Problems.Conflict(http, "too_many_requests_open", $"{MostRequests} requests are waiting for a certificate already. Discard one first.");

            var (key, pem) = ServerCertificates.MakeRequest(names, organization, body.KeyType);
            using (key)
            {
                var now = clock.GetUtcNow();
                var row = new ServerCertificate { KeyFingerprint = ServerCertificates.KeyFingerprint(key), KeyProtected = "", RequestPem = pem, RequestedNames = string.Join(' ', names), CreatedAt = now, CreatedBy = http.Account().Subject };
                row.KeyProtected = tls.Protect(row.Id, key);
                db.ServerCertificates.Add(row);
                db.AuditEvents.Add(Audit.Event(site, now, "serverCertificate.requested", "serverCertificate", row.Id.ToString(), http.TraceIdentifier, new { names = names.Take(10), keyType = body.KeyType, keyFingerprint = row.KeyFingerprint }));
                await db.SaveChangesAsync(ct);
                return Results.Json(new CertificateRequestDto(row.Id, names, KeyTypeOf(row), pem, now, http.Account().DisplayName), statusCode: 201);
            }
        }).LimitBody(ServerCertificates.MostBody).RequireRateLimiting(ChangeLimit);

        own.MapDelete("/requests/{id:guid}", async (Guid id, HttpContext http, CoveDbContext db, SiteContext site, TimeProvider clock, CancellationToken ct) =>
        {
            if (await db.ServerCertificates.FirstOrDefaultAsync(c => c.Id == id && c.CertificatePem == null, ct) is not { } row) return Problems.NotFound(http);
            db.ServerCertificates.Remove(row);
            db.AuditEvents.Add(Audit.Event(site, clock.GetUtcNow(), "serverCertificate.request_discarded", "serverCertificate", id.ToString(), http.TraceIdentifier, new { keyFingerprint = row.KeyFingerprint }));
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequireRateLimiting(ChangeLimit);

        own.MapPost("/certificates", async (SignedRequest body, HttpContext http, CoveDbContext db, SiteContext site, ServerTls tls, TimeProvider clock, CancellationToken ct) =>
        {
            var now = clock.GetUtcNow();
            try
            {
                var given = ServerCertificates.Read(body.CertificatePem, ServerCertificates.MostText, ServerCertificates.MostInChain);
                var keys = given.ToDictionary(ServerCertificates.Fingerprint, ServerCertificates.KeyFingerprint);
                // One that still waits first; else one that has its certificate, for a renewal with the same key or a chain that came later.
                var row = (await db.ServerCertificates.Where(c => keys.Values.Contains(c.KeyFingerprint)).OrderBy(c => c.CreatedAt).ToListAsync(ct)).OrderBy(c => c.CertificatePem is not null).FirstOrDefault();
                if (row is null)
                {
                    if (given.TrueForAll(ServerCertificates.IsAuthority)) return Problems.Invalid(http, "is_authority", "This is only the certificate of an authority, not the one for this server. To trust that authority, add it under \"Certificate authorities this server trusts\".");
                    return Problems.Invalid(http, "other_key", "This certificate does not match a request made here: its key is not on this server. Make sure that your authority signed the request unchanged. If the key was made elsewhere, use \"Bring a certificate and key\".");
                }
                var chain = ServerCertificates.Check(given.First(c => keys[ServerCertificates.Fingerprint(c)] == row.KeyFingerprint), given, row.RequestedNames.Split(' ', StringSplitOptions.RemoveEmptyEntries), now);
                if (row.CertificatePem is not null)
                {
                    var pem = chain.ToPem();
                    if (await db.ServerCertificates.AnyAsync(c => c.KeyFingerprint == row.KeyFingerprint && c.CertificatePem == pem, ct)) return Problems.Conflict(http, "already_stored", "This certificate is already stored.");
                    if (await db.ServerCertificates.CountAsync(c => c.CertificatePem != null, ct) >= MostStored) return TooMany(http);
                    // The stored one stays as it is, because COVE may be answering with it.
                    var next = new ServerCertificate { KeyFingerprint = row.KeyFingerprint, KeyProtected = "", RequestPem = row.RequestPem, RequestedNames = row.RequestedNames, CreatedAt = now, CreatedBy = http.Account().Subject };
                    if (tls.ProtectAgain(row, next.Id) is not { } key) return KeyUnreadable(http);
                    next.KeyProtected = key;
                    db.ServerCertificates.Add(next);
                    row = next;
                }
                else if (await db.ServerCertificates.CountAsync(c => c.CertificatePem != null, ct) >= MostStored) return TooMany(http);
                return await KeepAsync(http, db, site, tls, row, chain, "serverCertificate.stored", now, ct);
            }
            catch (CertificateRefusedException e) { return Refused(http, e); }
        }).LimitBody(ServerCertificates.MostBody).RequireRateLimiting(ChangeLimit);

        own.MapPost("/certificates/brought", async (BroughtRequest body, HttpContext http, CoveDbContext db, SiteContext site, ServerTls tls, TimeProvider clock, CancellationToken ct) =>
        {
            var now = clock.GetUtcNow();
            AsymmetricAlgorithm? key = null;
            try
            {
                X509Certificate2 leaf;
                List<X509Certificate2> given;
                if (!string.IsNullOrEmpty(body.Pkcs12))
                {
                    var file = new byte[body.Pkcs12.Length / 4 * 3 + 3];
                    if (!Convert.TryFromBase64String(body.Pkcs12, file, out var length)) return Problems.Invalid(http, "unreadable", "The file did not arrive whole. Choose it again.");
                    if (body.Passphrase is { Length: > 256 }) return Problems.Invalid(http, "invalid_passphrase", "The passphrase is 256 characters at most.");
                    (leaf, key, given) = ServerCertificates.ReadPkcs12(file[..length], body.Passphrase);
                    if (!ServerCertificates.Fits(leaf, key)) return Problems.Invalid(http, "other_key", "The key in this file does not belong to its certificate.");
                }
                else
                {
                    given = ServerCertificates.Read(body.CertificatePem, ServerCertificates.MostText, ServerCertificates.MostInChain);
                    key = ServerCertificates.ReadKey(body.KeyPem);
                    if (given.Find(c => ServerCertificates.Fits(c, key)) is not { } match) return Problems.Invalid(http, "other_key", "The key does not belong to this certificate.");
                    leaf = match;
                }
                var chain = ServerCertificates.Check(leaf, given, [], now);
                var pem = chain.ToPem();
                var keyFingerprint = ServerCertificates.KeyFingerprint(leaf);
                if (await db.ServerCertificates.AnyAsync(c => c.KeyFingerprint == keyFingerprint && c.CertificatePem == pem, ct)) return Problems.Conflict(http, "already_stored", "This certificate is already stored.");
                if (await db.ServerCertificates.CountAsync(c => c.CertificatePem != null, ct) >= MostStored) return TooMany(http);
                var row = new ServerCertificate { KeyFingerprint = keyFingerprint, KeyProtected = "", CreatedAt = now, CreatedBy = http.Account().Subject };
                row.KeyProtected = tls.Protect(row.Id, key);
                db.ServerCertificates.Add(row);
                return await KeepAsync(http, db, site, tls, row, chain, "serverCertificate.brought", now, ct);
            }
            catch (CertificateRefusedException e) { return Refused(http, e); }
            finally { key?.Dispose(); }
        }).LimitBody(ServerCertificates.MostBody).RequireRateLimiting(ChangeLimit);

        own.MapPut("/assignment", async (AssignmentRequest body, HttpContext http, CoveDbContext db, SiteContext site, ServerTls tls, TimeProvider clock, CancellationToken ct) =>
        {
            if (!tls.AnswersOnHttps) return Problems.Conflict(http, "no_https", "This server does not answer on HTTPS itself, so it uses no certificate of its own. Change the certificate where HTTPS ends: at the ingress or proxy.");
            var now = clock.GetUtcNow();
            var state = await db.InstanceState.SingleAsync(ct);
            string? fingerprint = null, judgment = null;
            if (body.CertificateId is { } id)
            {
                if (await db.ServerCertificates.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id && c.CertificatePem != null, ct) is not { } row) return Problems.NotFound(http);
                fingerprint = row.Fingerprint;
                if (tls.Open(row) is null) return KeyUnreadable(http);
                // Never one that every browser refuses. The way out of a broken state is the installer's file, which is always allowed.
                var shown = ServerTls.Read(row.CertificatePem!);
                judgment = ServerTls.Judge(shown, http.Request.Host.Host, now);
                switch (judgment)
                {
                    case "expired":
                        return Problems.Conflict(http, "expired", ServerCertificates.EndsFirst(shown.Certificate, shown.Above) is { } first
                        ? $"The certificate of \"{ServerCertificates.Name(first.SubjectName)}\", an authority above this certificate, has ended, so browsers would refuse this server. The certificate in use stays."
                        : "This certificate has ended, so browsers would refuse this server. The certificate in use stays.");
                    case "notYetValid": return Problems.Conflict(http, "not_yet_valid", "This certificate is not valid yet, so browsers would refuse this server. The certificate in use stays.");
                    case "otherAddress" when !body.AcceptOtherAddress: return Problems.Conflict(http, "other_address", $"This certificate is not for {http.Request.Host.Host}, the address you are using now. Browsers will warn there.");
                }
            }
            if (state.ServerCertificateId != body.CertificateId)
            {
                (state.PreviousServerCertificateId, state.ServerCertificateId, state.CertificatesVersion) = (state.ServerCertificateId, body.CertificateId, Guid.NewGuid());
                db.AuditEvents.Add(Audit.Event(site, now, "serverCertificate.assigned", "serverCertificate", body.CertificateId?.ToString(), http.TraceIdentifier,
                    new { source = body.CertificateId is null ? "installer" : "console", fingerprint, before = state.PreviousServerCertificateId, coversAddress = judgment is null ? (bool?)null : judgment != "otherAddress" }));
                try { await db.SaveChangesAsync(ct); }
                catch (DbUpdateException e) when (IsStillNeeded(e)) { return Problems.NotFound(http); } // removed at this very moment
            }
            return Results.Ok(await OverviewAsync(http, db, tls, now, ct));
        }).LimitBody(ServerCertificates.MostBody).RequireRateLimiting(ChangeLimit);

        own.MapDelete("/certificates/{id:guid}", async (Guid id, HttpContext http, CoveDbContext db, SiteContext site, TimeProvider clock, CancellationToken ct) =>
        {
            if (await db.ServerCertificates.FirstOrDefaultAsync(c => c.Id == id && c.CertificatePem != null, ct) is not { } row) return Problems.NotFound(http);
            var state = await db.InstanceState.SingleAsync(ct);
            IResult InUse() => Problems.Conflict(http, "in_use", "This server is set to answer with this certificate. Use another one first.");
            if (state.ServerCertificateId == id) return InUse();
            if (state.PreviousServerCertificateId == id) state.PreviousServerCertificateId = null;
            db.ServerCertificates.Remove(row);
            db.AuditEvents.Add(Audit.Event(site, clock.GetUtcNow(), "serverCertificate.removed", "serverCertificate", id.ToString(), http.TraceIdentifier, new { fingerprint = row.Fingerprint, keyFingerprint = row.KeyFingerprint }));
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException e) when (IsStillNeeded(e)) { return InUse(); } // assigned at this very moment
            return Results.NoContent();
        }).RequireRateLimiting(ChangeLimit);

        var trust = instance.MapGroup("/trusted-authorities");

        trust.MapGet("", async (CoveDbContext db, TimeProvider clock, CancellationToken ct) => Results.Ok(new { items = await AuthoritiesAsync(db, clock.GetUtcNow(), ct) }));

        trust.MapPost("", async (AuthoritiesRequest body, HttpContext http, CoveDbContext db, SiteContext site, OutgoingTrust outgoing, TimeProvider clock, CancellationToken ct) =>
        {
            if (await InstanceEndpoints.AnyWayInRefusalAsync(http, db, ct) is { } refusal) return refusal;
            var now = clock.GetUtcNow();
            List<X509Certificate2> given;
            try
            {
                given = ServerCertificates.Read(body.CertificatePem, ServerCertificates.MostAuthorityText, ServerCertificates.MostAuthoritiesAtOnce);
                foreach (var c in given) ServerCertificates.CheckAuthority(c, now);
            }
            catch (CertificateRefusedException e) { return Refused(http, e); }
            var known = await db.TrustedAuthorities.AsNoTracking().Select(a => new { a.Fingerprint, a.CertificatePem }).ToListAsync(ct);
            var added = given.Where(c => !known.Exists(k => k.Fingerprint == ServerCertificates.Fingerprint(c))).ToList();
            IResult There() => Problems.Conflict(http, "already_there", given.Count == 1 ? "This authority is already trusted." : "All of these are already trusted.");
            if (added.Count == 0) return There();
            if (known.Count + added.Count > MostAuthorities) return Problems.Conflict(http, "too_many_stored", $"This server keeps {MostAuthorities} authorities at most. Remove those you no longer need.");
            static string Subject(X509Certificate2 c) => Convert.ToHexString(c.SubjectName.RawData);
            if (known.Select(k => X509Certificate2.CreateFromPem(k.CertificatePem)).Concat(added).GroupBy(Subject).FirstOrDefault(g => g.Count() > MostOfOneName && added.Exists(c => Subject(c) == g.Key)) is { } same)
                return Problems.Conflict(http, "too_many_stored", $"This server keeps at most {MostOfOneName} authorities with the name \"{ServerCertificates.Name(same.First().SubjectName)}\". Remove those you no longer need.");
            if (!body.Confirmed && added.Find(ServerCertificates.IsServersOwn) is { } server)
                return Problems.Conflict(http, "server_certificate", $"\"{ServerCertificates.Name(server.SubjectName)}\" is a server's own certificate, not an authority's. Trusting it would let whoever holds its key answer as any system this server calls.");
            foreach (var c in added)
            {
                var row = new TrustedAuthority { CertificatePem = c.ExportCertificatePem(), Fingerprint = ServerCertificates.Fingerprint(c), AddedAt = now, AddedBy = http.Account().Subject };
                db.TrustedAuthorities.Add(row);
                db.AuditEvents.Add(Audit.Event(site, now, "trustedAuthority.added", "trustedAuthority", row.Id.ToString(), http.TraceIdentifier, ServerCertificates.IsServersOwn(c)
                    ? new { fingerprint = row.Fingerprint, subject = ServerCertificates.Name(c.SubjectName), notAfter = ServerCertificates.To(c), confirmed = "a server's own certificate" }
                    : (object)new { fingerprint = row.Fingerprint, subject = ServerCertificates.Name(c.SubjectName), notAfter = ServerCertificates.To(c) }));
            }
            (await db.InstanceState.SingleAsync(ct)).CertificatesVersion = Guid.NewGuid();
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException e) when (InstanceEndpoints.IsDuplicate(e)) { return There(); }
            outgoing.Expire();
            return Results.Json(new { items = await AuthoritiesAsync(db, now, ct), added = added.Count }, statusCode: 201);
        }).LimitBody(ServerCertificates.MostBody).RequireRateLimiting(ChangeLimit);

        trust.MapDelete("/{id:guid}", async (Guid id, HttpContext http, CoveDbContext db, SiteContext site, OutgoingTrust outgoing, TimeProvider clock, CancellationToken ct) =>
        {
            if (await db.TrustedAuthorities.FirstOrDefaultAsync(a => a.Id == id, ct) is not { } row) return Problems.NotFound(http);
            db.TrustedAuthorities.Remove(row);
            (await db.InstanceState.SingleAsync(ct)).CertificatesVersion = Guid.NewGuid();
            using var c = X509Certificate2.CreateFromPem(row.CertificatePem);
            db.AuditEvents.Add(Audit.Event(site, clock.GetUtcNow(), "trustedAuthority.removed", "trustedAuthority", id.ToString(), http.TraceIdentifier, new { fingerprint = row.Fingerprint, subject = ServerCertificates.Name(c.SubjectName) }));
            await db.SaveChangesAsync(ct);
            outgoing.Expire();
            return Results.NoContent();
        }).RequireRateLimiting(ChangeLimit);
    }

    private static async Task<IReadOnlyList<TrustedAuthorityDto>> AuthoritiesAsync(CoveDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        var rows = (await db.TrustedAuthorities.AsNoTracking().ToListAsync(ct)).Select(r => (Row: r, Certificate: X509Certificate2.CreateFromPem(r.CertificatePem))).ToList();
        var names = await NamesAsync(db, rows.Select(r => r.Row.AddedBy), ct);
        var above = rows.Exists(r => !ServerCertificates.IsSelfSigned(r.Certificate)) ? rows.Select(r => r.Certificate).Concat(OutgoingTrust.OfThisMachine()).ToList() : [];
        return [.. rows.Select(r =>
        {
            var i = ServerCertificates.Describe(r.Certificate, now);
            var missing = i.SelfSigned || above.Exists(a => ServerCertificates.Signed(a, r.Certificate)) ? null : i.Issuer;
            return new TrustedAuthorityDto(r.Row.Id, i.Subject, i.Issuer, i.NotBefore, i.NotAfter, i.DaysLeft, i.KeyType, i.Fingerprint, missing, r.Row.AddedAt, names.GetValueOrDefault(r.Row.AddedBy, r.Row.AddedBy));
        }).OrderBy(a => a.Subject, StringComparer.OrdinalIgnoreCase).ThenBy(a => a.Id)];
    }
}
