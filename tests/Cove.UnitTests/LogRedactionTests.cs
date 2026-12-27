using System.Text;
using System.Text.Json;
using Cove.Data.Telemetry;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging.Console;
using Microsoft.Extensions.Options;

namespace Cove.UnitTests;

/// <summary>Feeds secrets through a real logger and COVE's formatter and looks for them in the output. All values are made up.</summary>
public sealed class LogRedactionTests
{
    private const string Canary = "Zx9-canary-7f3a";
    // Put together here so that the repository's secret scan does not take the test data for a key.
    private const string KeyLabel = "PRIVATE" + " KEY";

    private sealed class Capture : ILoggerProvider, ISupportExternalScope
    {
        private readonly JsonLogFormatter _formatter = new("cove-test", TimeProvider.System);
        private IExternalScopeProvider _scopes = new LoggerExternalScopeProvider();
        public StringWriter Output { get; } = new();
        public ILogger CreateLogger(string categoryName) => new Writer(this, categoryName);
        public void SetScopeProvider(IExternalScopeProvider scopeProvider) => _scopes = scopeProvider;
        public void Dispose() { }

        private sealed class Writer(Capture owner, string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => owner._scopes.Push(state);
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                owner._formatter.Write(new LogEntry<TState>(level, category, id, state, exception, formatter), owner._scopes, owner.Output);
        }
    }

    private static string Log(Action<ILogger> write)
    {
        using var capture = new Capture();
        using var factory = LoggerFactory.Create(b => b.AddProvider(capture));
        write(factory.CreateLogger("Cove.Test"));
        return capture.Output.ToString();
    }

    [Theory]
    [InlineData($"Host=db;Port=5432;Database=cove;Username=cove_service;Password={Canary};SSL Mode=VerifyFull")]
    [InlineData($"Password={Canary};Host=db")]
    [InlineData($"connect failed for Data Source={Canary}.example.test;Initial Catalog=cove;Integrated Security=True")]
    [InlineData($"pwd: {Canary}")]
    [InlineData($"amqp://cove:{Canary}@rabbitmq:5672/")]
    [InlineData($"Authorization: Basic {Canary}")]
    [InlineData($"Authorization: Bearer {Canary}")]
    [InlineData($"sent Bearer {Canary} upstream")]
    [InlineData($"Cookie: theme=dark; cove.session={Canary}; cove.csrf=1")]
    [InlineData($"Set-Cookie: cove.session={Canary}; HttpOnly")]
    [InlineData($"X-CSRF-Token: {Canary}")]
    [InlineData($"{{\"client_secret\": \"{Canary}\"}}")]
    [InlineData($"{{\"apiKey\":\"a\\\"{Canary}\"}}")]
    [InlineData($"access_token={Canary}&token_type=x")]
    [InlineData($"GET /auth/callback?code={Canary}&state=abc")]
    [InlineData($"-----BEGIN {KeyLabel}-----\n{Canary}\n-----END {KeyLabel}-----")]
    [InlineData($"-----BEGIN RSA {KeyLabel}-----\n{Canary}")]
    [InlineData($"eyJhbGciOiJIUzI1NiJ9.{Canary}.c2ln")]
    public void A_secret_never_appears_whether_in_the_message_a_field_or_a_scope(string secret)
    {
        var output = Log(log =>
        {
#pragma warning disable CA2254 // the point is a secret inside the message text itself
            log.LogWarning(secret.Replace("{", "{{", StringComparison.Ordinal).Replace("}", "}}", StringComparison.Ordinal));
#pragma warning restore CA2254
            log.LogWarning("Failed: {Detail}", secret);
            using (log.BeginScope(new Dictionary<string, object?> { ["detail"] = secret })) log.LogWarning("In scope");
            log.LogError(new InvalidOperationException(secret, new IOException(secret)), "With an exception");
        });
        Assert.DoesNotContain(Canary, output);
        Assert.Equal(4, output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
    }

    [Fact]
    public void Fields_named_like_secrets_or_content_are_withheld_from_the_message_too()
    {
        var output = Log(log =>
        {
            log.LogWarning("Used {Password} and {ApiToken} and {ConnectionString}", Canary + 1, Canary + 2, Canary + 3);
            log.LogWarning("Row {Row} payload {PayloadJson} bytes {Bytes}", Canary + 4, Canary + 5, Encoding.UTF8.GetBytes(Canary));
        });
        Assert.DoesNotContain("canary", output);
        Assert.Contains(LogRedactor.Redacted, output);
        Assert.Contains(LogRedactor.Withheld, output);
    }

    [Fact]
    public void Exception_text_is_withheld_even_when_a_library_copies_it_into_the_message()
    {
        // EF Core logs the whole exception as a message value; a database error can quote the duplicate row in it.
        var ex = new InvalidOperationException("Save failed", new IOException($"The duplicate key value is (host-{Canary}, 443)."));
        var output = Log(log => log.LogError(ex, "Saving failed.\n{error}", ex.ToString()));
        Assert.DoesNotContain(Canary, output);
        var error = JsonDocument.Parse(output).RootElement.GetProperty("error");
        Assert.Equal("System.InvalidOperationException", error.GetProperty("type").GetString());
        Assert.Equal("System.IO.IOException", error.GetProperty("causes")[0].GetString());
    }

    [Fact]
    public void A_line_is_one_json_object_with_trace_site_run_and_correlation()
    {
        using var activity = new System.Diagnostics.Activity("test").Start();
        var request = new RequestLogScope("corr-1");
        var output = Log(log =>
        {
            using var a = log.BeginScope(request);
            using var b = log.BeginScope(new Dictionary<string, object?> { ["runId"] = "imp-000042" });
            request.Site = "west"; // known only after the scope was opened
            log.LogInformation("Import finished\nwith {Accepted} rows", 12);
        });
        Assert.Equal(1, output.Count(c => c == '\n'));
        var line = JsonDocument.Parse(output).RootElement;
        Assert.Equal(activity.TraceId.ToString(), line.GetProperty("traceId").GetString());
        Assert.Equal("corr-1", line.GetProperty("correlationId").GetString());
        Assert.Equal("west", line.GetProperty("site").GetString());
        Assert.Equal("imp-000042", line.GetProperty("runId").GetString());
        Assert.Equal("12", line.GetProperty("Accepted").GetString());
        Assert.Equal("information", line.GetProperty("level").GetString());
    }

    [Theory]
    [InlineData("Import imp-000042 (commit) finished as partial: 12 rows, 10 accepted, 2 rejected, 0 duplicate.")]
    [InlineData("Import message 0193e0a2-8f3e-7c1d-9a55-0c4f0e6f2f10 failed on attempt 3: PostgresException")]
    [InlineData("The import queue cannot be read: NpgsqlException")]
    public void Ordinary_messages_are_left_alone(string text) => Assert.Equal(text, LogRedactor.Text(text));

    [Fact]
    public void A_hostile_message_is_cut_and_handled_quickly()
    {
        foreach (var unit in new[] { "server=", "server= ", "a=b;", "password", "password ", "eyJ", "x://", "-----BEGIN A", "\"token\":\"\\", "cookie", "bearer ", " " })
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            Assert.True(LogRedactor.Text(string.Concat(Enumerable.Repeat(unit, 100_000))).Length <= LogRedactor.MaxLength * 3);
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1), unit + " took " + watch.Elapsed);
        }
    }

    [Fact]
    public void Configuration_cannot_switch_back_to_an_unredacted_format()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Console:FormatterName"] = "simple" }).Build();
        var services = new ServiceCollection();
        services.AddLogging(b => b.AddConfiguration(configuration).AddDebug().UseCoveJson("cove-test"));
        using var provider = services.BuildServiceProvider();
        Assert.Equal(JsonLogFormatter.FormatterName, provider.GetRequiredService<IOptions<ConsoleLoggerOptions>>().Value.FormatterName);
        Assert.IsType<ConsoleLoggerProvider>(Assert.Single(provider.GetServices<ILoggerProvider>()));
    }
}
