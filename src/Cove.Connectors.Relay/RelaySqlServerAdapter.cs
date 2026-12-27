using System.Data;
using System.Globalization;
using System.Text.Json;
using Cove.Connectors.Abstractions;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;

namespace Cove.Connectors.Relay;

/// <summary>
/// Reads the central Cipherazzi Relay database on SQL Server. It issues SELECT statements only and acknowledges
/// nothing upstream. Windowing, stop conditions and privileges are described in docs/connectors/cipherazzi-relay.md.
/// </summary>
public sealed class RelaySqlServerAdapter : IPullAdapter
{
    public const string Kind = "cipherazzi.relay-sqlserver";
    public const long SupportedSchemaVersion = 6;
    /// <summary>Larger requests are reduced to this size, because each row can carry 64 KiB of metadata.</summary>
    public const int MaxPageSize = 2_000;

    private static readonly AdapterDescriptor Descriptor = new()
    {
        Kind = Kind,
        AdapterVersion = "1.0.0",
        SupportedSchemaVersions = ["6"],
        AcceptedContentTypes = [],
        RecordKinds = [RecordKinds.CaptureHealth, RecordKinds.Certificate, RecordKinds.Flow, RecordKinds.EndpointReport, RecordKinds.CertificateUse],
        EvidenceStates = [EvidenceState.Observed],
        IdStrategy = "Native key from the Relay database_id plus run_id and flow_id, event id or certificate fingerprint. Revision is the central change_revision, comparable only within one Relay database and never with a journal revision.",
        DeletionSemantics = "none",
        MinimumPrivileges = "SELECT on the listed columns of cipherazzi.metadata, capture_sessions, connections, endpoint_events, certificates, connection_certificates and endpoint_certificates. No other permission.",
        HealthCheck = "Reads cipherazzi.metadata at id=1, checks the schema version and database identity, and runs each page query for zero rows.",
        FieldAllowlist = RelayRowMapper.FieldAllowlist,
    };

    private sealed record SourceState(Guid DatabaseId, long SchemaVersion, long Revision);

    public AdapterDescriptor Describe() => Descriptor;

    public IReadOnlyList<ConfigIssue> ValidateConfig(JsonElement? config) => RelayConnectionOptions.Validate(config);

    public async Task<ConnectionTestResult> TestConnectionAsync(SourceConnection connection, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        try
        {
            var options = RelayConnectionOptions.Parse(connection.Config);
            return await ReadConsistentlyAsync(connection, options, async (sql, transaction, consistency) =>
            {
                var state = await ReadStateAsync(sql, transaction, options, cancellationToken).ConfigureAwait(false);
                foreach (var table in RelayTable.All)
                    await ReadRowsAsync(sql, transaction, table, 0, 0, null, 0, (_, _, _) => { }, cancellationToken).ConfigureAwait(false);
                return new ConnectionTestResult(true, "ok", "The Relay database is readable and its schema version is supported.", new Dictionary<string, string>
                {
                    ["databaseId"] = state.DatabaseId.ToString("D"),
                    ["schemaVersion"] = Text(state.SchemaVersion),
                    ["revision"] = Text(state.Revision),
                    ["consistency"] = consistency,
                    ["serverVersion"] = sql.ServerVersion,
                    ["serverCertificateVerified"] = options.TrustServerCertificate ? "false" : "true",
                    ["accountCanWrite"] = await CanWriteAsync(sql, transaction, cancellationToken).ConfigureAwait(false) ? "true" : "false",
                });
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (AdapterDocumentException refused)
        {
            return new ConnectionTestResult(false, refused.Code, refused.Message);
        }
    }

    public async Task<SourcePage> ReadPageAsync(SourceConnection connection, Checkpoint? checkpoint, int pageSize, bool fullReconciliation,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentOutOfRangeException.ThrowIfLessThan(pageSize, 1);
        var options = RelayConnectionOptions.Parse(connection.Config);
        var previous = RelayCheckpoint.Parse(checkpoint);
        return await ReadConsistentlyAsync(connection, options, async (sql, transaction, consistency) =>
        {
            var state = await ReadStateAsync(sql, transaction, options, cancellationToken).ConfigureAwait(false);
            RequireSameSource(previous, state);
            var progress = Begin(previous, state, options, consistency, fullReconciliation);
            return await ReadWindowPageAsync(sql, transaction, state.DatabaseId, progress, Math.Min(pageSize, MaxPageSize), cancellationToken).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Continues the open window, or opens the next one up to the current central revision.</summary>
    private static RelayCheckpoint Begin(RelayCheckpoint? previous, SourceState state, RelayConnectionOptions options, string consistency, bool full)
    {
        var committed = previous?.Committed ?? 0;
        var id = state.DatabaseId.ToString("D");
        if (previous?.Window is { } open && (open.Full || !full))
        {
            // One page without a snapshot makes the whole window an overlapping one.
            var weakest = previous.Consistency == RelayCheckpoint.Overlap ? RelayCheckpoint.Overlap : consistency;
            return previous with { Consistency = weakest };
        }
        var overlap = consistency == RelayCheckpoint.Overlap || previous?.Consistency == RelayCheckpoint.Overlap;
        var from = full ? 0
            : overlap && state.Revision > committed ? Math.Max(0, committed - options.OverlapRevisions)
            : committed;
        return new RelayCheckpoint(RelayCheckpoint.CurrentVersion, id, state.SchemaVersion, committed, consistency,
            new RelayWindow(from, state.Revision, full, new RelayPosition(RelayTable.All[0].Name), 0));
    }

    private static async Task<SourcePage> ReadWindowPageAsync(SqlConnection sql, SqlTransaction transaction, Guid databaseId,
        RelayCheckpoint progress, int pageSize, CancellationToken cancellationToken)
    {
        var window = progress.Window!;
        var mapper = new RelayRowMapper(databaseId, AdapterLimits.Default);
        var rows = new List<AdapterRow>();
        var position = window.Position;
        var index = RelayTable.All.ToList().FindIndex(t => t.Name == position.Table);

        while (window.To > window.From && index < RelayTable.All.Count && rows.Count < pageSize)
        {
            var table = RelayTable.All[index];
            var wanted = pageSize - rows.Count;
            var read = await ReadRowsAsync(sql, transaction, table, window.From, window.To, position, wanted, (row, revision, key) =>
            {
                rows.Add(mapper.Map(table, row, revision, key, window.Rows + rows.Count));
                position = new RelayPosition(table.Name, revision, key);
            }, cancellationToken).ConfigureAwait(false);
            // A full page may end exactly at the table's last row. The next page then finds nothing more in it.
            if (read == wanted) break;
            if (++index < RelayTable.All.Count) position = new RelayPosition(RelayTable.All[index].Name);
        }

        var complete = window.To <= window.From || index == RelayTable.All.Count;
        var next = complete
            ? progress with { Committed = window.To, Window = null }
            : progress with { Window = window with { Position = position, Rows = window.Rows + rows.Count } };
        return new SourcePage(rows, next.ToCheckpoint(), More: !complete, WindowComplete: complete);
    }

    private static void RequireSameSource(RelayCheckpoint? previous, SourceState state)
    {
        if (previous is null) return;
        if (Guid.Parse(previous.DatabaseId) != state.DatabaseId)
            throw new AdapterDocumentException(ErrorCodes.SourceIdentityChanged,
                "The Relay database is not the one this source was reading. Reading has stopped until the source is reconciled.");
        // An open window was captured from this database too, so the central revision can never be below its end.
        if (state.Revision < Math.Max(previous.Committed, previous.Window?.To ?? 0))
            throw new AdapterDocumentException(ErrorCodes.SourceIdentityChanged,
                "The Relay database is older than the data already read, for example after a restore. Reading has stopped until the source is reconciled.");
    }

    private static async Task<SourceState> ReadStateAsync(SqlConnection sql, SqlTransaction transaction, RelayConnectionOptions options,
        CancellationToken cancellationToken)
    {
        await using var command = Command(sql, transaction, "SELECT database_id,schema_version,revision FROM cipherazzi.metadata WHERE id=1");
        try
        {
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                throw new AdapterDocumentException(ErrorCodes.UnsupportedSchema, "The Relay metadata row (id 1) is missing.");
            // The version decides whether the other columns can be trusted at all.
            if (reader.GetValue(1) is not long version || version != SupportedSchemaVersion)
                throw new AdapterDocumentException(ErrorCodes.UnsupportedSchema, "The Relay database schema version is not supported. This adapter supports version 6.");
            if (reader.GetValue(0) is not Guid id || id == Guid.Empty || reader.GetValue(2) is not long revision || revision < 0)
                throw new AdapterDocumentException(ErrorCodes.UnsupportedSchema, "The Relay metadata row does not contain a usable identity and revision.");
            if (options.DatabaseId is { } expected && expected != id)
                throw new AdapterDocumentException(ErrorCodes.SourceIdentityChanged, "The Relay database is not the one registered for this source.");
            return new SourceState(id, version, revision);
        }
        catch (SqlException error)
        {
            throw Refusal(error, "metadata", cancellationToken);
        }
    }

    /// <summary>Runs one page query and returns the number of rows. Rows are mapped as they arrive and not kept.</summary>
    private static async Task<int> ReadRowsAsync(SqlConnection sql, SqlTransaction transaction, RelayTable table, long after, long upper,
        RelayPosition? position, int take, Action<RelayRow, long, IReadOnlyList<string>> onRow, CancellationToken cancellationToken)
    {
        var resume = position?.Revision is not null;
        await using var command = Command(sql, transaction, table.PageSql(resume));
        command.Parameters.Add("@take", SqlDbType.Int).Value = take;
        command.Parameters.Add("@after", SqlDbType.BigInt).Value = after;
        command.Parameters.Add("@upper", SqlDbType.BigInt).Value = upper;
        if (resume)
        {
            command.Parameters.Add("@lastRevision", SqlDbType.BigInt).Value = position!.Revision!.Value;
            for (var i = 0; i < table.Keys.Count; i++)
                if (table.Keys[i].Numeric) command.Parameters.Add("@key" + Text(i), SqlDbType.BigInt).Value = long.Parse(position.Key![i], CultureInfo.InvariantCulture);
                else command.Parameters.Add("@key" + Text(i), SqlDbType.NVarChar, 128).Value = position.Key![i];
        }
        try
        {
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            var count = 0;
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var values = new Dictionary<string, object?>(reader.FieldCount, StringComparer.Ordinal);
                for (var i = 1; i < reader.FieldCount; i++)
                    values[reader.GetName(i)] = await reader.IsDBNullAsync(i, cancellationToken).ConfigureAwait(false) ? null : reader.GetValue(i);
                string[] key = [.. table.Keys.Select(k => Convert.ToString(values[k.Name], CultureInfo.InvariantCulture)!)];
                onRow(new RelayRow(values), reader.GetInt64(0), key);
                count++;
            }
            return count;
        }
        catch (SqlException error)
        {
            throw Refusal(error, table.Name, cancellationToken);
        }
    }

    /// <summary>Reported, not enforced: a reader that can write has more access than COVE asks for.</summary>
    private static async Task<bool> CanWriteAsync(SqlConnection sql, SqlTransaction transaction, CancellationToken cancellationToken)
    {
        await using var command = Command(sql, transaction, """
            SELECT CASE WHEN EXISTS (
                SELECT 1 FROM (VALUES (N'INSERT'),(N'UPDATE'),(N'DELETE'),(N'ALTER')) p(name)
                WHERE HAS_PERMS_BY_NAME(N'cipherazzi',N'SCHEMA',p.name)=1) THEN 1 ELSE 0 END
            """);
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is 1;
    }

    private static SqlCommand Command(SqlConnection sql, SqlTransaction transaction, string text)
    {
        var command = sql.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = text;
        return command;
    }

    /// <summary>
    /// Runs <paramref name="read"/> in one read-only transaction: a snapshot when the database allows it, otherwise
    /// read committed with overlapping windows.
    /// </summary>
    private static async Task<T> ReadConsistentlyAsync<T>(SourceConnection connection, RelayConnectionOptions options,
        Func<SqlConnection, SqlTransaction, string, Task<T>> read, CancellationToken cancellationToken)
    {
        var password = await connection.ResolveSecret(options.PasswordSecret, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrEmpty(password))
            throw new AdapterDocumentException(RelayErrorCodes.CredentialUnavailable, "The credential named for this source could not be resolved.");
        var text = options.BuildConnectionString(password);
        try
        {
            return await AttemptAsync(IsolationLevel.Snapshot, RelayCheckpoint.Snapshot).ConfigureAwait(false);
        }
        catch (SnapshotUnavailableException)
        {
            return await AttemptAsync(IsolationLevel.ReadCommitted, RelayCheckpoint.Overlap).ConfigureAwait(false);
        }

        async Task<T> AttemptAsync(IsolationLevel level, string consistency)
        {
            try
            {
                await using var sql = new SqlConnection(text);
                await sql.OpenAsync(cancellationToken).ConfigureAwait(false);
                await using var transaction = (SqlTransaction)await sql.BeginTransactionAsync(level, cancellationToken).ConfigureAwait(false);
                // Nothing is written, so the transaction is never committed. Disposing it ends it.
                return await read(sql, transaction, consistency).ConfigureAwait(false);
            }
            catch (SqlException error)
            {
                throw Refusal(error, null, cancellationToken);
            }
        }
    }

    private sealed class SnapshotUnavailableException : Exception;

    /// <summary>Server messages can name logins, hosts and values, so only their numbers are used.</summary>
    private static Exception Refusal(SqlException error, string? table, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested) return new OperationCanceledException(cancellationToken);
        var subject = table is null ? "the Relay database" : $"cipherazzi.{table}";
        return error.Number switch
        {
            // Not allowed in this database, or still being switched on.
            3952 or 3956 => new SnapshotUnavailableException(),
            229 or 230 or 297 or 300 => new AdapterDocumentException(RelayErrorCodes.PermissionDenied, $"The account is not permitted to read {subject}."),
            207 or 208 => new AdapterDocumentException(ErrorCodes.UnsupportedSchema, $"A required object or column of {subject} does not exist."),
            916 or 4060 or 4064 or 18452 or 18456 or 18470 or 18486 or 18487 or 18488 =>
                new AdapterDocumentException(RelayErrorCodes.LoginFailed, "The Relay database refused the login."),
            _ => new AdapterDocumentException(RelayErrorCodes.SourceUnavailable, $"Reading {subject} failed or timed out. The same position can be retried."),
        };
    }

    private static string Text(long value) => value.ToString(CultureInfo.InvariantCulture);
}

public static class RelayConnectorRegistration
{
    /// <summary>Adds the Relay adapter to the registry created by <c>AddCoveConnectors</c>.</summary>
    public static IServiceCollection AddCoveRelayConnector(this IServiceCollection services) =>
        services.AddSingleton<ISourceAdapter, RelaySqlServerAdapter>();
}
