using System.Diagnostics;
using System.Text.Json;
using Cove.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace Cove.IntegrationTests;

/// <summary>What one context asked the database, and how many rows the database went through for it.</summary>
internal sealed class CommandLog : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>, IDisposable
{
    private readonly CoveDbContext _db;
    private readonly List<IDisposable> _subscriptions = [];
    private readonly List<NpgsqlCommand> _commands = [];
    public CommandLog(CoveDbContext db) { _db = db; _subscriptions.Add(DiagnosticListener.AllListeners.Subscribe(this)); }

    public int Count => _commands.Count;
    public void OnNext(DiagnosticListener value) { if (value.Name == DbLoggerCategory.Name) _subscriptions.Add(value.Subscribe(this)); }
    public void OnNext(KeyValuePair<string, object?> value)
    {
        if (value.Key == RelationalEventId.CommandExecuted.Name && value.Value is CommandExecutedEventData data && data.Context == _db) _commands.Add(((NpgsqlCommand)data.Command).Clone());
    }
    public void OnCompleted() { }
    public void OnError(Exception error) { }
    public void Dispose() { _subscriptions.ForEach(s => s.Dispose()); _commands.ForEach(c => c.Dispose()); }

    /// <summary>Runs every command again and gives, for each, the rows it returned and the rows of each table it touched.</summary>
    public async Task<List<(double Returned, Dictionary<string, double> Read)>> PlansAsync()
    {
        var plans = new List<(double, Dictionary<string, double>)>();
        await _db.Database.OpenConnectionAsync();
        foreach (var command in _commands.ToList())
        {
            command.Connection = (NpgsqlConnection)_db.Database.GetDbConnection();
            command.CommandText = "EXPLAIN (ANALYZE, FORMAT JSON) " + command.CommandText;
            using var plan = JsonDocument.Parse((string)(await command.ExecuteScalarAsync())!);
            var rows = new Dictionary<string, double>();
            void Walk(JsonElement node)
            {
                double Of(string name) => node.TryGetProperty(name, out var n) ? n.GetDouble() : 0;
                if (node.TryGetProperty("Relation Name", out var table))
                    rows[table.GetString()!] = rows.GetValueOrDefault(table.GetString()!) + ((Of("Actual Rows") + Of("Rows Removed by Filter") + Of("Rows Removed by Index Recheck")) * Of("Actual Loops"));
                if (node.TryGetProperty("Plans", out var plans)) foreach (var child in plans.EnumerateArray()) Walk(child);
            }
            var root = plan.RootElement[0].GetProperty("Plan");
            Walk(root);
            plans.Add((root.GetProperty("Actual Rows").GetDouble(), rows));
        }
        return plans;
    }
}
