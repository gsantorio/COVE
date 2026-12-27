using System.Collections.Concurrent;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Cove.Data;
using Cove.Data.Pipeline;
using Cove.Domain.Configuration;
using Cove.Domain.Entities;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Cove.Api.Auth;

/// <summary>One OpenID Connect provider, wherever it is set: in the settings file or in the console.</summary>
/// <param name="Version">Another value means that something changed, so what was built from the old values is thrown away.</param>
/// <param name="SecretUnreadable">There is a client secret, and this server cannot decrypt it now.</param>
public sealed record ProviderSettings(string Code, string Name, string Issuer, string ClientId, string? ClientSecret, IReadOnlyList<string> Scopes, string? GroupsClaim, string NameClaim, string EmailClaim, bool Enabled, Guid Version, string Preset = "other", string? HostedDomain = null, bool SecretUnreadable = false)
{
    public bool FromSettings => Code == Account.SettingsProvider;
    public string CallbackPath => FromSettings ? Providers.CallbackPath : $"{Providers.CallbackPath}/{Code}";
    /// <summary>What this provider calls a person, made the one name for them in COVE. The settings provider keeps the bare one that 0.2.0 recorded.</summary>
    public string SubjectOf(string sub) => FromSettings ? sub : $"{Code}:{sub}";
}

/// <summary>
/// Runs the framework's own OpenID Connect handler for a provider that is read from the database at each sign-in. That is why a change in the console
/// works at once and on every replica, without a restart. State, nonce, PKCE, issuer, audience and signature are the handler's work, as for a provider that is
/// set at start. Each provider has its own callback address and its own protection for the state, so an answer of one cannot be used at another.
/// </summary>
public sealed class Providers(CoveDbContext db, CoveOptions options, ProviderCache cache, IDataProtectionProvider protection, ILoggerFactory logs, SiteContext site, AccountSessions sessions, Data.Tls.OutgoingTrust trust, TimeProvider clock)
{
    public const string CallbackPath = "/auth/callback";
    private const int MostGroups = 1000;

    /// <summary>The provider in the settings file, or null. Its groups come in the claim "groups", as in 0.2.0.</summary>
    public static ProviderSettings? FromSettingsFile(CoveOptions options, string? secret) => string.IsNullOrWhiteSpace(options.Identity.Authority) ? null
        : new(Account.SettingsProvider, "Your organization", options.Identity.Authority, options.Identity.ClientId ?? "", secret, ["openid", "profile"], "groups", "name", "email", true, Guid.Empty);

    /// <summary>Null when there is none with this code, or it was removed.</summary>
    public async Task<ProviderSettings?> FindAsync(string code, CancellationToken ct)
    {
        if (code == Account.SettingsProvider) return cache.FromSettings;
        // The database would also find it by another spelling, which would then be written into role bindings.
        return await db.SignInProviders.AsNoTracking().FirstOrDefaultAsync(p => p.Code == code && p.RemovedAt == null, ct) is { } row && row.Code == code ? Read(row) : null;
    }

    /// <summary>The row of a provider of the console, to change it: nobody else changes it, and no sign-in through it is saved, until the transaction ends.</summary>
    public async Task<SignInProvider?> LockAsync(string code, CancellationToken ct) =>
        (await db.SignInProviders.FromSql($"""SELECT * FROM "SignInProviders" WHERE "Code" = {code} AND "RemovedAt" IS NULL FOR UPDATE""").ToListAsync(ct)).SingleOrDefault();

    /// <summary>All of them, the one from the settings file first.</summary>
    public async Task<IReadOnlyList<ProviderSettings>> ListAsync(CancellationToken ct)
    {
        // None of this is in the sample installation: people there enter with a click.
        if (options.Demo.Accounts) return [];
        var rows = await db.SignInProviders.AsNoTracking().Where(p => p.RemovedAt == null).OrderBy(p => p.Name).ThenBy(p => p.Code).ToListAsync(ct);
        return [.. (cache.FromSettings is { } own ? new[] { own } : []), .. rows.Select(Read)];
    }

    private ProviderSettings Read(SignInProvider p)
    {
        var secret = Secret(p);
        return new(p.Code, p.Name, p.Issuer, p.ClientId, secret, p.Scopes.Split(' ', StringSplitOptions.RemoveEmptyEntries), p.GroupsClaim, p.NameClaim, p.EmailClaim, p.Enabled, p.Version,
            p.Preset, p.HostedDomain, p.ClientSecret is not null && secret is null);
    }

    private IDataProtector Protector(Guid provider) => protection.CreateProtector("cove.provider.secret.v1", provider.ToString());
    public string Protect(Guid provider, string secret) => Protector(provider).Protect(secret);

    private string? Secret(SignInProvider p)
    {
        if (p.ClientSecret is null) return null;
        try { return Protector(p.Id).Unprotect(p.ClientSecret); }
        catch (System.Security.Cryptography.CryptographicException)
        {
            // A database that was moved without its key ring. The provider will refuse COVE, and the test action says so.
            logs.CreateLogger<Providers>().LogError("The client secret of the sign-in provider {Provider} cannot be decrypted with this server's key ring. Enter it again in the console.", p.Code);
            return null;
        }
    }

    public async Task ChallengeAsync(HttpContext http, ProviderSettings provider, string returnTo)
    {
        try
        {
            // Asks the provider for its settings, so an address or a certificate that is wrong shows here first.
            await (await HandlerAsync(http, provider)).ChallengeAsync(new AuthenticationProperties { RedirectUri = returnTo });
        }
        catch (Exception e) when (!http.Response.HasStarted && !http.RequestAborted.IsCancellationRequested && SignInFailure.From(e, Where(provider)) is not null)
        {
            SignInFailure.From(e, Where(provider))!.Answer(http, provider.Issuer);
        }
    }

    /// <summary>The provider's answer. Everything it can end in is a redirect, or an error for the general handling.</summary>
    public async Task CallbackAsync(HttpContext http, ProviderSettings provider) => await (await HandlerAsync(http, provider)).HandleRequestAsync();

    private async Task<OpenIdConnectHandler> HandlerAsync(HttpContext http, ProviderSettings provider)
    {
        var handler = new OpenIdConnectHandler(new Fixed(await OptionsOfAsync(provider, http.RequestAborted)), logs, HtmlEncoder.Default, UrlEncoder.Default);
        await handler.InitializeAsync(new AuthenticationScheme(Scheme(provider), provider.Name, typeof(OpenIdConnectHandler)), http);
        return handler;
    }

    private static string Scheme(ProviderSettings provider) => "oidc." + provider.Code;
    public static string Where(ProviderSettings provider) => provider.FromSettings ? "Cove__Identity__Authority" : "the provider's settings in the console";

    public async Task<OpenIdConnectOptions> OptionsOfAsync(ProviderSettings provider, CancellationToken ct) => cache.Get(provider, await trust.VersionAsync(ct), () =>
    {
        var o = new OpenIdConnectOptions
        {
            Authority = provider.Issuer,
            ClientId = provider.ClientId,
            ClientSecret = provider.ClientSecret,
            ResponseType = "code",
            UsePkce = true,
            SaveTokens = false, // tokens never reach the browser or the session cookie
            MapInboundClaims = false,
            GetClaimsFromUserInfoEndpoint = true,
            CallbackPath = provider.CallbackPath,
            SignInScheme = CookieAuthenticationDefaults.AuthenticationScheme,
            BackchannelHttpHandler = cache.Backchannel.Open(),
            BackchannelTimeout = TimeSpan.FromSeconds(20),
        };
        o.Scope.Clear();
        foreach (var scope in provider.Scopes.Prepend("openid").Distinct(StringComparer.Ordinal)) o.Scope.Add(scope);
        o.TokenValidationParameters.NameClaimType = "name";
        o.TokenValidationParameters.ValidateIssuer = true;
        if (!provider.FromSettings)
        {
            o.ClaimActions.MapUniqueJsonKey(provider.NameClaim, provider.NameClaim);
            o.ClaimActions.MapUniqueJsonKey(provider.EmailClaim, provider.EmailClaim);
            if (provider.GroupsClaim is { } groups) o.ClaimActions.MapJsonKey(groups, groups);
        }
        o.Events.OnRemoteFailure = ctx =>
        {
            if (SignInFailure.From(ctx.Failure, Where(provider)) is not { } failure) return Task.CompletedTask;
            failure.Answer(ctx.HttpContext, provider.Issuer);
            ctx.HandleResponse();
            return Task.CompletedTask;
        };
        o.Events.OnTicketReceived = ctx => ctx.HttpContext.RequestServices.GetRequiredService<Providers>().SignedInAsync(ctx, provider);
        // The browser is sent there with the whole request in the address.
        o.Events.OnRedirectToIdentityProvider = ctx => ctx.ProtocolMessage.IssuerAddress.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? Task.CompletedTask : throw new PlainAddressException();
        new OpenIdConnectPostConfigureOptions(protection).PostConfigure(Scheme(provider), o);
        o.ConfigurationManager = new PublishedSettings(o.ConfigurationManager!, clock);
        o.Validate(Scheme(provider));
        return o;
    });

    /// <summary>The provider proved who this is. Finds or makes the account, and puts COVE's own session in place of the provider's claims.</summary>
    private async Task SignedInAsync(TicketReceivedContext context, ProviderSettings provider)
    {
        var (http, user) = (context.HttpContext, context.Principal!);
        var ct = http.RequestAborted;
        void Refuse(string code, string reason)
        {
            new SignInFailure(code, reason).Answer(http, provider.Issuer);
            context.HandleResponse();
        }

        var sub = user.FindFirstValue("sub");
        if (string.IsNullOrEmpty(sub)) { Refuse("settings", "the identity provider sent no \"sub\" claim."); return; }
        var subject = provider.SubjectOf(sub);
        // Names that mean something in COVE already. No provider sends them by accident.
        if (subject.Length > 256 || subject.Any(char.IsControl) || AccessResolver.IsDemo(subject) || subject.StartsWith(Account.SubjectPrefix, StringComparison.OrdinalIgnoreCase))
        {
            Refuse("settings", "the identity provider sent a \"sub\" claim that cannot be used: it is too long, it starts with \"demo:\" or \"account:\", or it has control characters in it.");
            return;
        }
        var claims = provider.GroupsClaim is null ? [] : user.FindAll(provider.GroupsClaim).Select(c => c.Value).ToList();
        if (claims.Count == 0 && provider.GroupsClaim is { } wanted && user.FindFirstValue("_claim_names")?.Contains($"\"{wanted}\"", StringComparison.Ordinal) == true)
            logs.CreateLogger<Providers>().LogWarning("The sign-in provider {Provider} left a person's groups out because there are too many. Limit what it sends to the groups that matter for COVE.", provider.Code);
        // A group's name with a control character in it cannot be typed into a mapping, and the database could not read the list with some of them.
        var groups = claims.Where(g => g.Length is > 0 and <= 256 && !g.Any(char.IsControl)).Distinct(StringComparer.Ordinal).Take(MostGroups).ToList();

        SignInFailure? refusal;
        Account? account = null;
        try
        {
            refusal = await db.Database.CreateExecutionStrategy().ExecuteAsync<SignInFailure?>(async () =>
            {
                db.ChangeTracker.Clear();
                await using var tx = await db.Database.BeginTransactionAsync(ct);
                // The provider's answer took its time. The row is read again and stays locked until the account is saved: whoever switches the provider off or removes
                // it now waits for this and then ends the session, and whoever did so before is seen here.
                if (!provider.FromSettings)
                {
                    var now = (await db.SignInProviders.FromSql($"""SELECT * FROM "SignInProviders" WHERE "Code" = {provider.Code} FOR SHARE""").AsNoTracking().ToListAsync(ct)).SingleOrDefault();
                    if (now is not { Enabled: true, RemovedAt: null }) return new("disabled", "the provider was switched off or removed while this person was signing in.");
                    if (now.Version != provider.Version) return new("again", "the provider's settings were changed while this person was signing in.");
                }
                account = await db.Accounts.FirstOrDefaultAsync(a => a.Subject == subject, ct);
                if (Outside(user, provider) is { } outside) return await RefusedAsync(subject, provider, outside, new { way = "provider", provider = provider.Code }, http, tx, ct);
                var made = account is null;
                if (account is null)
                {
                    account = new Account { Kind = Account.External, Provider = provider.Code, Subject = subject, DisplayName = sub, CreatedAt = clock.GetUtcNow() };
                    db.Accounts.Add(account);
                }
                else if (account.Provider != provider.Code) return new("settings", "another account here has the name that the identity provider sent for this person.");
                else if (account.Disabled) return await RefusedAsync(subject, provider, new("disabled", "this person's account is switched off."), new { way = "provider", provider = provider.Code, disabled = true }, http, tx, ct);
                account.DisplayName = Text(user.FindFirstValue(provider.NameClaim), 200) ?? (made ? sub[..Math.Min(sub.Length, 200)] : account.DisplayName);
                account.Email = Text(user.FindFirstValue(provider.EmailClaim), 254);
                account.GroupsJson = JsonSerializer.Serialize(groups);
                site.Set(null, subject, "user");
                if (made) db.AuditEvents.Add(Audit.Event(site, clock.GetUtcNow(), "account.created", "account", account.Id.ToString(), http.TraceIdentifier, new { kind = Account.External, provider = provider.Code }));
                sessions.Record(site, account, "provider", provider.Code, http.TraceIdentifier);
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
                return null;
            });
        }
        // The same person's first sign-in in two tabs at the same moment: the other one made the account. Or the account was changed meanwhile. This one starts again.
        catch (DbUpdateException e) when (e is DbUpdateConcurrencyException || e.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
        {
            refusal = new("again", "this person's account was being made or changed at the same moment.");
        }
        if (refusal is not null) { Refuse(refusal.Code, refusal.Reason); return; }
        context.Principal = sessions.Principal(account!);
    }

    /// <summary>Refused with an entry in the audit trail, which stays.</summary>
    private async Task<SignInFailure> RefusedAsync(string subject, ProviderSettings provider, SignInFailure why, object details, HttpContext http, Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction tx, CancellationToken ct)
    {
        site.Set(null, subject, "user");
        db.AuditEvents.Add(Audit.Event(site, clock.GetUtcNow(), "session.refused", "session", null, http.TraceIdentifier, details));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return why;
    }

    /// <summary>The refusal of someone whose organization is not the allowed one. The claim "hd" is in the signed ID token, and Google leaves it out for private accounts.</summary>
    private static SignInFailure? Outside(ClaimsPrincipal user, ProviderSettings provider) =>
        provider.HostedDomain is { } domain && !string.Equals(user.FindFirstValue("hd"), domain, StringComparison.OrdinalIgnoreCase)
            ? new("domain", "this person does not belong to the domain that the provider is set up for here.") : null;

    /// <summary>A text from outside, cut and without control characters. Null when nothing is left.</summary>
    private static string? Text(string? value, int most)
    {
        var text = new string([.. (value ?? "").Where(c => !char.IsControl(c))]).Trim();
        return text.Length == 0 ? null : text.Length > most ? text[..most] : text;
    }

    private sealed class Fixed(OpenIdConnectOptions options) : IOptionsMonitor<OpenIdConnectOptions>
    {
        public OpenIdConnectOptions CurrentValue => options;
        public OpenIdConnectOptions Get(string? name) => options;
        public IDisposable? OnChange(Action<OpenIdConnectOptions, string?> listener) => null;
    }
}

/// <summary>
/// Keeps what is built from a provider's values as long as they stay the same: its published settings and signing keys are then not asked for at each sign-in.
/// When the authorities that COVE trusts change, the provider is asked again: what it published, or that it could not be reached, was found with the ones before.
/// </summary>
public sealed class ProviderCache(ProviderSettings? fromSettings, ProviderBackchannel backchannel)
{
    private readonly ConcurrentDictionary<string, (ProviderSettings For, Guid? Trust, OpenIdConnectOptions Options)> _built = new(StringComparer.Ordinal);

    /// <summary>The provider in the settings file, with its secret as read at start.</summary>
    public ProviderSettings? FromSettings => fromSettings;
    public ProviderBackchannel Backchannel => backchannel;

    public OpenIdConnectOptions Get(ProviderSettings provider, Guid? trust, Func<OpenIdConnectOptions> build)
    {
        if (_built.TryGetValue(provider.Code, out var known) && known.For.Version == provider.Version && known.Trust == trust) return known.Options;
        var options = build();
        // The key that the secret is encrypted with may be new and not here yet. Kept without the secret, this provider would refuse COVE until its next change.
        if (!provider.SecretUnreadable) _built[provider.Code] = (provider, trust, options);
        return options;
    }
}
