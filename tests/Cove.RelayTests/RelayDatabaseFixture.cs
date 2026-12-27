using System.Text.Json;
using Cove.Connectors.Abstractions;
using Cove.Connectors.Relay;
using Cove.Domain.Normalized;
using Microsoft.Data.SqlClient;
using Testcontainers.MsSql;

namespace Cove.RelayTests;

[CollectionDefinition(Name)]
public sealed class RelayCollection : ICollectionFixture<RelayDatabaseFixture>
{
    public const string Name = "relay-sqlserver";
}

/// <summary>One disposable SQL Server. Each test gets its own database built from fixtures/relay.</summary>
public sealed class RelayDatabaseFixture : IAsyncLifetime
{
    public const string ReaderLogin = "cove_relay_reader";
    private MsSqlContainer _sql = null!;
    private int _databases;

    /// <summary>Random for each run, so no credential is written down.</summary>
    public string ReaderPassword { get; } = $"Aa1!{Guid.NewGuid():N}";
    public string Server { get; private set; } = "";
    private string _admin = "";

    public async Task InitializeAsync()
    {
        // The SQL Server container needs the operator's license acceptance; tests never accept it on their own.
        if (Environment.GetEnvironmentVariable("COVE_ACCEPT_MSSQL_EULA") != "Y")
            throw new InvalidOperationException("Relay integration tests need the SQL Server Developer license accepted by the operator: set COVE_ACCEPT_MSSQL_EULA=Y after 'make setup'.");
        _sql = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest").Build();
        await _sql.StartAsync();
        _admin = _sql.GetConnectionString();
        Server = new SqlConnectionStringBuilder(_admin).DataSource;
        await ExecuteAsync("master", $"CREATE LOGIN {ReaderLogin} WITH PASSWORD='{ReaderPassword}'");
    }

    public async Task DisposeAsync()
    {
        if (_sql is not null) await _sql.DisposeAsync();
    }

    /// <param name="grant">Permissions of the reader. By default SELECT on the schema and nothing else.</param>
    public async Task<RelayDatabase> CreateAsync(string[]? seeds = null, string? grant = null)
    {
        var name = $"relay_{Interlocked.Increment(ref _databases)}";
        await ExecuteAsync("master", $"CREATE DATABASE {name}");
        var database = new RelayDatabase(this, name);
        foreach (var file in (string[])["create-relay-v6.sql", .. seeds ?? ["seed-01-payroll-baseline.sql"]]) await database.RunFileAsync(file);
        await database.ExecuteAsync($"CREATE USER {ReaderLogin} FOR LOGIN {ReaderLogin}; {grant ?? $"GRANT SELECT ON SCHEMA::cipherazzi TO {ReaderLogin}"}");
        return database;
    }

    public async Task ExecuteAsync(string database, string sql)
    {
        await using var connection = new SqlConnection(new SqlConnectionStringBuilder(_admin) { InitialCatalog = database }.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    public async Task<T> ScalarAsync<T>(string database, string sql)
    {
        await using var connection = new SqlConnection(new SqlConnectionStringBuilder(_admin) { InitialCatalog = database }.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return (T)(await command.ExecuteScalarAsync())!;
    }
}

public sealed class RelayDatabase(RelayDatabaseFixture host, string name)
{
    public RelaySqlServerAdapter Adapter { get; } = new();

    public Task ExecuteAsync(string sql) => host.ExecuteAsync(name, sql);
    public Task<T> ScalarAsync<T>(string sql) => host.ScalarAsync<T>(name, sql);
    public Task RunFileAsync(string file) => ExecuteAsync(File.ReadAllText(Path.Combine(FixtureRoot, file)));

    public SourceConnection Source(object? extra = null, string? password = null)
    {
        var config = new Dictionary<string, object>
        {
            ["server"] = host.Server,
            ["database"] = name,
            ["userName"] = RelayDatabaseFixture.ReaderLogin,
            ["passwordSecret"] = "relay-reader",
            ["trustServerCertificate"] = true, // The container's certificate is self-signed.
        };
        if (extra is not null)
            foreach (var property in extra.GetType().GetProperties()) config[property.Name] = property.GetValue(extra)!;
        return new SourceConnection(JsonSerializer.SerializeToElement(config),
            (reference, _) => Task.FromResult(reference == "relay-reader" ? password ?? host.ReaderPassword : null));
    }

    public Task<SourcePage> PageAsync(Checkpoint? checkpoint, int pageSize = 500, bool full = false, object? extra = null) =>
        Adapter.ReadPageAsync(Source(extra), checkpoint, pageSize, full);

    /// <summary>Reads until the window is complete, checking on the way that only the last page says so.</summary>
    public async Task<WindowResult> WindowAsync(Checkpoint? checkpoint, int pageSize = 500, bool full = false, object? extra = null)
    {
        var rows = new List<AdapterRow>();
        for (var pages = 1; ; pages++)
        {
            Assert.True(pages < 1000, "The window does not end.");
            var page = await PageAsync(checkpoint, pageSize, full, extra);
            Assert.True(page.Rows.Count <= pageSize);
            Assert.Equal(page.More, !page.WindowComplete);
            rows.AddRange(page.Rows);
            checkpoint = page.Next;
            if (page.WindowComplete) return new WindowResult(rows, page.Next, pages);
        }
    }

    private static string FixtureRoot { get; } = FindFixtures();

    private static string FindFixtures()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Cove.sln"))) return Path.Combine(directory.FullName, "fixtures", "relay");
        throw new DirectoryNotFoundException("The repository root was not found.");
    }
}

public sealed record WindowResult(IReadOnlyList<AdapterRow> Rows, Checkpoint Next, int Pages)
{
    public IEnumerable<T> Records<T>() where T : NormalizedRecord => Rows.Select(r => r.Record).OfType<T>();
    public long Committed => JsonDocument.Parse(Next.Json).RootElement.GetProperty("committed").GetInt64();
}

internal static class RowExtensions
{
    public static (string, string, string) Identity(this AdapterRow row) => row.Record is { } record
        ? (record.NativeKey, record.SourceRevision, record.ContentDigest)
        : (row.RowLocator, row.Rejection!.Code, row.Rejection.SafeMessage);

    /// <summary>Everything a row says, for exact comparison and for searching.</summary>
    public static string Dump(this AdapterRow row) => row.RowLocator + "|" + row.Offset + "|" +
        (row.Record is { } record ? Canonical.Serialize(record) : JsonSerializer.Serialize(row.Rejection));
}
