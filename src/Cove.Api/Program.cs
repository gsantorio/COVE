using Cove.Connectors.Relay;
using System.Threading.RateLimiting;
using Cove.Api.Assistant;
using Cove.Api.Auth;
using Cove.Api.Endpoints;
using Cove.Api.Hosting;
using Cove.Api.Tls;
using Cove.Connectors;
using Cove.Data;
using Cove.Data.Storage;
using Cove.Data.Telemetry;
using Cove.Domain.Configuration;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddEnvironmentVariables();
builder.Logging.UseCoveJson("cove-api"); // G4 logs: JSON lines, redacted
var options = builder.Configuration.GetSection(CoveOptions.Section).Get<CoveOptions>() ?? new CoveOptions();
var errors = CoveOptionsValidator.Validate(options);
if (errors.Count > 0)
{
    // Names of settings only; values are never echoed.
    Console.Error.WriteLine("COVE configuration is invalid:");
    foreach (var e in errors) Console.Error.WriteLine("  - " + e);
    return 78; // EX_CONFIG
}

var command = args.FirstOrDefault(a => !a.StartsWith('-'));
// Their standard output is one secret and nothing else.
if (command is "setup-code" or "reset-root") builder.Services.PostConfigure<Microsoft.Extensions.Logging.Console.ConsoleLoggerOptions>(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
if (command == "migrate") return await Commands.MigrateAsync(options, CancellationToken.None);
if (command == "seed-lab") return Commands.SeedLab();
if (command == "demo-token") return Commands.DemoToken(options, args);

var plainHttp = SessionCookies.MayFollowRequest(options);
builder.WebHost.ConfigureKestrel(k =>
{
    k.AddServerHeader = false;
    k.Limits.MaxRequestBodySize = options.Limits.MaxUploadBytes + (1 << 20);
    // The certificate assigned in the console, asked for at each new connection. Kestrel offers no such question for HTTP/3, so that stays off.
    k.ConfigureEndpointDefaults(l => l.Protocols = Microsoft.AspNetCore.Server.Kestrel.Core.HttpProtocols.Http1AndHttp2);
    k.ConfigureHttpsDefaults(h => h.OnAuthenticate = (_, tls) => k.ApplicationServices.GetRequiredService<ServerTls>().Choose(tls));
});
builder.Services.Configure<Microsoft.AspNetCore.Http.Features.FormOptions>(f => f.MultipartBodyLengthLimit = options.Limits.MaxUploadBytes + (1 << 20));
builder.Services.AddCoveConnectors().AddCoveRelayConnector();
builder.Services.AddCoveData(options);
builder.Services.AddCoveProcess(RunningProcessRecorder.Api);
builder.Services.AddCoveMonitoring(builder.Configuration); // G4 metrics: separate port, never the public one
builder.Services.AddScoped<AccessResolver>();
builder.Services.AddScoped<AccountSessions>();
builder.Services.AddScoped<SecondStep>();
builder.Services.AddScoped<Cove.Data.Accounts.SignInWaits>();
builder.Services.AddScoped<Providers>();
builder.Services.AddSingleton<SetupState>();
builder.Services.AddSingleton<SiteWork>();
builder.Services.AddSingleton<AccountViews>();
builder.Services.AddSingleton<ProviderTest>();
builder.Services.AddScoped<Cove.Api.Offline.OfflineIntake>();
builder.Services.AddSingleton<Cursors>();
builder.Services.AddScoped<AssistantContext>();
builder.Services.AddScoped<TicketDrafts>();
builder.Services.AddSingleton(sp => new AssistantClient(sp.GetRequiredService<Cove.Data.Pipeline.ISecretResolver>(), sp.GetRequiredService<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>(),
    sp.GetRequiredService<Cove.Connectors.Abstractions.IOutgoingHttp>().Handler(AssistantClient.Shape)));
builder.Services.AddSingleton<Cove.Api.CodeReviews.CodeHostClient>();
builder.Services.AddSingleton<ServerTls>();
builder.Services.AddSingleton<IOwnCertificate>(sp => sp.GetRequiredService<ServerTls>());
builder.Services.AddHostedService(sp => sp.GetRequiredService<ServerTls>());
builder.Services.AddProblemDetails();
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.Never);

// Session keys are shared across replicas so a signed-in user can move between them.
var dataProtection = builder.Services.AddDataProtection().SetApplicationName("cove");
if (options.Identity.SessionKeyRing == "Database")
    builder.Services.AddOptions<Microsoft.AspNetCore.DataProtection.KeyManagement.KeyManagementOptions>()
        .Configure<IServiceScopeFactory>((o, scopes) => o.XmlRepository = new Cove.Api.Auth.DatabaseKeyRing(scopes));
else if (!string.IsNullOrWhiteSpace(options.Identity.SessionKeyRingPath)) dataProtection.PersistKeysToFileSystem(new DirectoryInfo(options.Identity.SessionKeyRingPath));

var oidc = !string.IsNullOrWhiteSpace(options.Identity.Authority);
string? clientSecret = null;
if (oidc && !string.IsNullOrEmpty(options.Identity.ClientSecretFile))
{
    // Read now: later every request would need it, the health probe included, and fail without a reason.
    try { clientSecret = File.ReadAllText(options.Identity.ClientSecretFile).Trim(); }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
    {
        Console.Error.WriteLine("COVE configuration is invalid:");
        Console.Error.WriteLine("  - The file in Cove:Identity:ClientSecretFile cannot be read. It must exist, and the user that COVE runs as must be able to read it.");
        return 78; // EX_CONFIG
    }
}
builder.Services.AddSingleton(sp => new ProviderBackchannel { Handler = () => sp.GetRequiredService<Cove.Connectors.Abstractions.IOutgoingHttp>().Handler(h => h.PooledConnectionLifetime = TimeSpan.FromMinutes(5)) });
builder.Services.AddSingleton(sp => new ProviderCache(Providers.FromSettingsFile(options, clientSecret), sp.GetRequiredService<ProviderBackchannel>()));
// Providers are not listed here: Providers runs their handler itself, because they can be added while COVE runs.
builder.Services.AddAuthentication(o =>
{
    o.DefaultScheme = "cove";
    o.DefaultChallengeScheme = CookieAuthenticationDefaults.AuthenticationScheme;
})
.AddPolicyScheme("cove", "COVE", o => o.ForwardDefaultSelector = ctx =>
    // A pipeline's key is no token of a provider, so it is not handed to the handler that reads those and writes about them in the log.
    !ctx.Request.Path.StartsWithSegments("/pipeline") && ctx.Request.Headers.Authorization.ToString().StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? JwtBearerDefaults.AuthenticationScheme : CookieAuthenticationDefaults.AuthenticationScheme)
.AddCookie(o =>
{
    o.Cookie.Name = "cove.session";
    o.Cookie.HttpOnly = true;
    o.Cookie.SameSite = SameSiteMode.Lax; // Lax so the OIDC redirect back from the issuer carries the session
    o.Cookie.SecurePolicy = plainHttp ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
    o.ExpireTimeSpan = TimeSpan.FromHours(8);
    o.SlidingExpiration = true;
    o.Events.OnValidatePrincipal = AccountSessions.ValidateAsync;
    // The API answers with status codes; it never redirects a fetch call to a login page.
    o.Events.OnRedirectToLogin = ctx => { ctx.Response.StatusCode = 401; return Task.CompletedTask; };
    o.Events.OnRedirectToAccessDenied = ctx => { ctx.Response.StatusCode = 403; return Task.CompletedTask; };
})
.AddJwtBearer(o =>
{
    o.MapInboundClaims = false;
    if (oidc)
    {
        o.Authority = options.Identity.Authority;
        o.Audience = options.Identity.Audience;
        o.TokenValidationParameters = new TokenValidationParameters { ValidateIssuer = true, ValidateAudience = true, ValidateLifetime = true, ClockSkew = TimeSpan.FromSeconds(30), NameClaimType = "name" };
    }
    else
    {
        // The sample installation accepts tokens of its own demo-token command. Everywhere else there is no key here, so no token is accepted.
        o.TokenValidationParameters = new TokenValidationParameters
        {
            ValidIssuer = Commands.DemoIssuer,
            ValidAudience = Commands.DemoAudience,
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ClockSkew = TimeSpan.FromSeconds(30),
            NameClaimType = "name",
            IssuerSigningKey = !options.Demo.Accounts || string.IsNullOrEmpty(options.Demo.MachineTokenKeyFile) ? null : Commands.DemoKey(options),
        };
    }
});
if (oidc)
    builder.Services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme).Configure<ProviderBackchannel, Cove.Data.Tls.OutgoingTrust>((o, backchannel, trust) =>
        o.ConfigurationManager = new TrustedSettings(options.Identity.Authority!, backchannel, trust));
builder.Services.AddAuthorization();

builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = 429;
    o.OnRejected = async (ctx, ct) =>
    {
        await Problems.RateLimited(ctx.HttpContext).ExecuteAsync(ctx.HttpContext);
    };
    static FixedWindowRateLimiterOptions PerMinute(int permits) => new() { PermitLimit = permits, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 };
    static string Who(HttpContext http) => http.User.FindFirst("sub")?.Value ?? http.Connection.RemoteIpAddress?.ToString() ?? "anonymous";
    o.AddPolicy(ProviderEndpoints.TestLimit, http => RateLimitPartition.GetFixedWindowLimiter(Who(http), _ => PerMinute(20)));
    o.AddPolicy(CodeHostEndpoints.FetchLimit, http => RateLimitPartition.GetFixedWindowLimiter(Who(http), _ => PerMinute(CodeHostEndpoints.FetchesPerMinute)));
    o.AddPolicy(ServerCertificateEndpoints.ChangeLimit, http => RateLimitPartition.GetFixedWindowLimiter(Who(http), _ => PerMinute(60)));
    // Counted in this process: they keep one machine from being overrun. The one that slows guessing down is counted in the database as well, see SignInAttempts.
    // The rules below compare whole segments of the address without letter case, as the routes do, so another spelling does not get around them.
    o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(http =>
    {
        // Guessing costs the server work and the guesser nothing, so an address gets few tries, whoever it says it is.
        if (SignInAttempts.Is(http))
            return RateLimitPartition.GetFixedWindowLimiter("s:" + Addresses.Neighborhood(http.Connection.RemoteIpAddress), _ => PerMinute(options.Limits.SignInsPerMinute));
        var who = Who(http);
        var ingest = http.Request.Path.StartsWithSegments("/api/v1/ingest") || http.Request.Path.StartsWithSegments("/api/v1/imports") && HttpMethods.IsPost(http.Request.Method);
        return RateLimitPartition.GetFixedWindowLimiter((ingest ? "w:" : "r:") + who, _ => PerMinute(ingest ? 120 : 1200));
    });
});

var app = builder.Build();
await app.Services.GetRequiredService<MainDatabase>().LookAsync(CancellationToken.None);

// Everything from here on signs in as the application, and nothing works for a login that the site policies do not hold.
if (await Cove.Data.Security.ServiceLogin.RefusalAsync(options.Database, CancellationToken.None) is { } unsafeLogin)
{
    Console.Error.WriteLine(unsafeLogin);
    return 78;
}
if (command == "seed-demo") return await Commands.SeedDemoAsync(app.Services, options, CancellationToken.None);
if (command == "grant") return await GrantCommand.RunAsync(app.Services, args, CancellationToken.None);
if (command == "setup-code") return await RootCommands.SetupCodeAsync(app.Services, args, CancellationToken.None);
if (command == "reset-root") return await RootCommands.ResetRootAsync(app.Services, args, CancellationToken.None);
if (command == "end-sessions") return await RootCommands.EndSessionsAsync(app.Services, args, CancellationToken.None);
if (command == "tls-reset") return await TlsResetCommand.RunAsync(app.Services, args, CancellationToken.None);
if (command == "files-to-database") return await FilesToDatabaseCommand.RunAsync(app.Services, options, args, CancellationToken.None);
if (command == "requeue") return await RequeueCommand.RunAsync(app.Services, args, CancellationToken.None);

if (options.Identity.SessionKeyRing == "Database") await Cove.Api.Auth.DatabaseKeyRing.PrepareAsync(app.Services, app.Logger, CancellationToken.None);

app.Use(async (http, next) =>
{
    // Correlation ID: accept a well-formed caller value, otherwise keep the generated one.
    var supplied = http.Request.Headers["X-Correlation-ID"].ToString();
    if (supplied.Length is > 0 and <= 64 && supplied.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')) http.TraceIdentifier = supplied;
    var h = http.Response.Headers;
    h["X-Correlation-ID"] = http.TraceIdentifier;
    h.XContentTypeOptions = "nosniff";
    h.XFrameOptions = "DENY";
    h["Referrer-Policy"] = "no-referrer";
    h["Cross-Origin-Opener-Policy"] = "same-origin";
    h["Permissions-Policy"] = "geolocation=(), camera=(), microphone=()";
    h.ContentSecurityPolicy = "default-src 'self'; script-src 'self'; style-src 'self'; style-src-attr 'unsafe-inline'; img-src 'self' data:; font-src 'self'; connect-src 'self'; frame-ancestors 'none'; base-uri 'self'; form-action 'self'";
    if (http.Request.Path.StartsWithSegments("/api") || http.Request.Path.StartsWithSegments("/auth") || http.Request.Path.StartsWithSegments("/pipeline")) h.CacheControl = "no-store";
    // G4 logs: every line of this request carries its correlation ID and, once known, its site.
    var scope = new RequestLogScope(http.TraceIdentifier);
    http.Items[typeof(RequestLogScope)] = scope;
    using (app.Logger.BeginScope(scope)) await next(http);
});
app.UseExceptionHandler(e => e.Run(async http =>
{
    var ex = http.Features.Get<IExceptionHandlerFeature>()?.Error;
    var result = ex is BadHttpRequestException { StatusCode: 413 }
        ? Problems.TooLarge(http, http.Items[RouteRules.LimitItem] as long? ?? options.Limits.MaxUploadBytes)
        : ex is BadHttpRequestException bad ? Problems.Create(http, bad.StatusCode, "bad_request", "The request could not be read.")
        : Problems.Create(http, 500, "internal_error", "An unexpected error occurred.", "Give the trace ID when you report this.");
    await result.ExecuteAsync(http);
}));
if (options.Environment is not ("Demo" or "Development")) app.UseHsts(); // the framework sends it over HTTPS only
app.UseDefaultFiles();
// A file of the console with a hash in its name never changes, so a browser may keep it. Everything else, the entry
// document and the icons above all, is asked for again each time and answered with "not modified" when it is the same.
// Without this a browser guesses how long to keep them from their age, and after an update shows the old console.
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = file => file.Context.Response.Headers.CacheControl =
        file.Context.Request.Path.StartsWithSegments("/assets") ? "public, max-age=31536000, immutable" : "no-cache",
});
app.Use(RouteRules.RefuseLargeAsync);
app.UseAuthentication();
app.UseRateLimiter();
app.Use(SignInAttempts.CountAsync);
app.UseMiddleware<SiteScopeMiddleware>();
app.Use((http, next) =>
{
    if (http.Items[SiteScopeMiddleware.AccessItem] is Access access && http.Items[typeof(RequestLogScope)] is RequestLogScope scope) scope.Site = access.ActiveSite.Code; // G4 logs
    return next(http);
});

// Health probes live outside the public API. They disclose only coarse state.
app.MapGet("/health/live", () => Results.Ok(new { status = "live" }));
// Whether people can sign in: a ready COVE does not prove that its identity providers can be reached and trusted.
// It asks each provider for its settings, as a sign-in would, and gives the same coarse reason codes as the sign-in page.
app.MapGet("/health/sign-in", async (HttpContext http, Providers providers, CancellationToken ct) =>
{
    var checks = await Task.WhenAll((await providers.ListAsync(ct)).Where(p => p.Enabled).Select(async p =>
    {
        try
        {
            await (await providers.OptionsOfAsync(p, ct)).ConfigurationManager!.GetConfigurationAsync(ct);
            return (p.Code, Reason: (string?)null);
        }
        catch (Exception e) when (SignInFailure.From(e, Providers.Where(p)) is { } failure)
        {
            app.Logger.Log(failure.Repeated ? LogLevel.Debug : LogLevel.Warning, "Sign-in at {Authority} cannot work: {Reason}", p.Issuer, failure.Reason);
            return (p.Code, Reason: failure.Code);
        }
    }));
    // The one from the settings file comes first, so its reason is the one that a script of 0.2.0 reads.
    var reason = checks.Select(c => c.Reason).FirstOrDefault(r => r is not null);
    var status = checks.Length == 0 ? "builtIn" : reason is null ? "ok" : "failed";
    return Results.Json(new { status, reason, providers = checks.Select(c => new { code = c.Code, status = c.Reason is null ? "ok" : "failed", reason = c.Reason }) }, statusCode: reason is null ? 200 : 503);
});
// The certificate COVE answers with: days left for `cove status`. Everything in it can be seen by whoever connects.
app.MapGet("/health/certificate", (ServerTls tls) => Results.Ok(tls.Health()));
// Not ready also while this version and the database do not fit together, so that a balancer sends nobody here.
app.MapGet("/health/ready", async (CoveDbContext db, IEvidenceStore store, DatabaseVersion version, CancellationToken aborted) =>
{
    // One time limit for the whole answer: a balancer that waits a few seconds must hear "not ready" and not silence, also when the database is gone.
    using var limit = CancellationTokenSource.CreateLinkedTokenSource(aborted);
    limit.CancelAfter(TimeSpan.FromSeconds(5));
    var ct = limit.Token;
    var fit = DatabaseFit.Unknown;
    var database = await Try(async () => (fit = await version.CurrentAsync(ct)) != DatabaseFit.Unknown) && await Try(() => db.Database.CanConnectAsync(ct));
    // A store that is the database is not asked when the database does not answer: the answer is known, and asking waits again.
    var evidence = (database || options.EvidenceStore.Kind != "Database") && await Try(() => store.IsAvailableAsync(ct));
    var ready = database && evidence && version.Usable(fit);
    var reason = !database ? version.Reason(DatabaseFit.Unknown) : version.Reason(fit) ?? (evidence ? null : "The evidence store does not answer.");
    return Results.Json(new { status = ready ? "ready" : "not_ready", reason, database, evidenceStore = evidence, migrationsPending = fit == DatabaseFit.DatabaseOlder }, statusCode: ready ? 200 : 503);

    // Not waited for beyond the limit, whatever the question does with it: a connection attempt to a machine that is gone can outlast its cancellation.
    async Task<bool> Try(Func<Task<bool>> check)
    {
        try { return await check().WaitAsync(ct); }
        catch (Exception) { return false; }
    }
});

AuthEndpoints.Map(app);
PasswordEndpoints.Map(app);
var api = app.MapGroup("/api/v1");
ReadEndpoints.Map(api);
ProfileEndpoints.Map(api);
InstanceEndpoints.Map(api);
ImportEndpoints.Map(api);
CodeScanEndpoints.Map(api);
CodeHostEndpoints.Map(api);
CodeUploadKeyEndpoints.Map(api);
CbomEndpoints.Map(api);
WorkEndpoints.Map(api);
WhereEndpoints.Map(api);
ReportEndpoints.Map(api);
PlanEndpoints.Map(api);
DiverEndpoints.Map(api);
CertificateAlertEndpoints.Map(api);
GovernanceEndpoints.Map(api);
AssistantEndpoints.Map(api);
DiverEndpoints.MapHost(app);
CodeUploadKeyEndpoints.MapPipeline(app);
app.MapFallback("/api/{**rest}", (HttpContext http) => Problems.NotFound(http));
// The console is a single-page application: unknown non-API paths return its entry document.
if (File.Exists(Path.Combine(app.Environment.WebRootPath ?? "wwwroot", "index.html"))) app.MapFallbackToFile("index.html", new StaticFileOptions { OnPrepareResponse = file => file.Context.Response.Headers.CacheControl = "no-cache" });

app.Run();
return 0;

public partial class Program;
