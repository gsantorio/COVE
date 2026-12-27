using System.Text.Json;
using Cove.Domain.Normalized;

namespace Cove.Connectors.Abstractions;

/// <summary>Registration data for one versioned adapter (COVE-Build.md §4 "Common behavior").</summary>
public sealed record AdapterDescriptor
{
    /// <summary>Stable adapter kind, for example "cipherazzi.publisher-jsonl".</summary>
    public required string Kind { get; init; }
    public required string AdapterVersion { get; init; }
    /// <summary>Upstream schema or product versions this adapter has tests for.</summary>
    public required IReadOnlyList<string> SupportedSchemaVersions { get; init; }
    public required IReadOnlyList<string> AcceptedContentTypes { get; init; }
    public required IReadOnlyList<string> RecordKinds { get; init; }
    /// <summary>Evidence states this adapter may assert. The pipeline rejects any other state from this source.</summary>
    public required IReadOnlyList<string> EvidenceStates { get; init; }
    /// <summary>How record identity is derived (native key, revision or digest).</summary>
    public required string IdStrategy { get; init; }
    /// <summary>"none" (incremental; omission never deletes) or "fullSnapshotTombstone" (complete authoritative snapshot may retire scoped records).</summary>
    public required string DeletionSemantics { get; init; }
    public required string MinimumPrivileges { get; init; }
    public required string HealthCheck { get; init; }
    public IReadOnlyList<string> FieldAllowlist { get; init; } = [];
}

public sealed record ConfigIssue(string Field, string Code, string SafeMessage);

/// <summary>Bounds applied while parsing. Exceeding one rejects the row or the document with <c>limit_exceeded</c>.</summary>
public sealed record AdapterLimits(long MaxBytes, int MaxRecords, int MaxStringLength, int MaxJsonDepth, int MaxLineBytes = 1 << 20)
{
    public static AdapterLimits Default { get; } = new(64L * 1024 * 1024, 100_000, 4096, 32);
}

/// <summary>Scoped manifest that accompanies a file. The site is never taken from here; it comes from the registered source.</summary>
public sealed record FileManifest
{
    public required string SourceCode { get; init; }
    public string? FileName { get; init; }
    public string? ContentType { get; init; }
    /// <summary>Format hint such as "jsonl", "json" or "csv". Content is still verified independently.</summary>
    public string? Format { get; init; }
    /// <summary>True when the file is a full, complete authoritative snapshot of its declared scope.</summary>
    public bool CompleteSnapshot { get; init; }
    /// <summary>Expected lower-case hex SHA-256 of the file, when the sender supplies one.</summary>
    public string? ExpectedSha256 { get; init; }
    /// <summary>Expected record count, when the sender supplies one. A shortfall marks an interrupted transfer.</summary>
    public int? ExpectedRecords { get; init; }
    /// <summary>Adapter-specific, non-secret options (for example a named CSV mapping).</summary>
    public JsonElement? Options { get; init; }
}

/// <summary>A rejection that is safe to show and store: it never contains the rejected value itself.</summary>
public sealed record RowRejection(string Code, string SafeMessage, string? Field = null);

/// <summary>Outcome of normalizing one source row. Exactly one of Record and Rejection is set.</summary>
public sealed record AdapterRow
{
    /// <summary>Permitted locator such as "line:12" or "$.items[4]".</summary>
    public required string RowLocator { get; init; }
    /// <summary>Record offset for file checkpoints (zero-based index of the row within the document).</summary>
    public required long Offset { get; init; }
    public NormalizedRecord? Record { get; init; }
    public RowRejection? Rejection { get; init; }

    public static AdapterRow Accept(long offset, NormalizedRecord record) =>
        new() { Offset = offset, RowLocator = record.RowLocator, Record = record };
    public static AdapterRow Reject(long offset, string locator, string code, string safeMessage, string? field = null) =>
        new() { Offset = offset, RowLocator = locator, Rejection = new RowRejection(code, safeMessage, field) };
}

/// <summary>
/// Thrown when the whole document must be refused (unsupported schema, wrong content, integrity or size failure).
/// Nothing from such a document may be published. The message must be safe to show.
/// </summary>
public sealed class AdapterDocumentException(string code, string safeMessage) : Exception(safeMessage)
{
    public string Code { get; } = code;
}

public interface ISourceAdapter
{
    AdapterDescriptor Describe();
    /// <summary>Validates non-secret source configuration. Never evaluates configuration as code.</summary>
    IReadOnlyList<ConfigIssue> ValidateConfig(JsonElement? config);
}

/// <summary>
/// File adapters use a manifest and record offset in place of remote paging.
/// <see cref="ReadAsync"/> is both <c>preview</c> (count outcomes, publish nothing) and <c>normalize</c>;
/// the pipeline decides whether rows are staged for commit.
/// </summary>
public interface IFileAdapter : ISourceAdapter
{
    /// <summary>
    /// Streams the document incrementally and yields one <see cref="AdapterRow"/> per source row, in document order.
    /// Must not buffer the whole document, fetch external references or persist anything.
    /// Starts after <paramref name="resumeAfterOffset"/> when resuming an interrupted run.
    /// </summary>
    IAsyncEnumerable<AdapterRow> ReadAsync(Stream content, FileManifest manifest, AdapterLimits limits,
        long? resumeAfterOffset = null, CancellationToken cancellationToken = default);
}

public sealed record ConnectionTestResult(bool Ok, string Code, string SafeMessage, IReadOnlyDictionary<string, string>? Facts = null);

/// <summary>Opaque, serializable progress marker. Only published after the page's work is durable.</summary>
public sealed record Checkpoint(string Json);

public sealed record SourcePage(IReadOnlyList<AdapterRow> Rows, Checkpoint Next, bool More, bool WindowComplete);

/// <summary>Resolved connection for a pull adapter. Credentials are resolved by the host from references, never stored in config.</summary>
public sealed record SourceConnection(JsonElement Config, Func<string, CancellationToken, Task<string?>> ResolveSecret);

/// <summary>Remote, paged, read-only sources (Relay database, Tenable SC, ServiceNow).</summary>
public interface IPullAdapter : ISourceAdapter
{
    Task<ConnectionTestResult> TestConnectionAsync(SourceConnection connection, CancellationToken cancellationToken = default);
    /// <summary>Reads the next deterministic page after <paramref name="checkpoint"/>. Replaying the same checkpoint returns the same rows.</summary>
    Task<SourcePage> ReadPageAsync(SourceConnection connection, Checkpoint? checkpoint, int pageSize, bool fullReconciliation,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// The one way out: every HTTPS call COVE makes uses a handler from here, so all of them trust the same certificate authorities, and a change of
/// those holds from the next call on.
/// </summary>
public interface IOutgoingHttp
{
    /// <param name="shape">Redirects, cookies and time limits. It must leave the TLS settings alone.</param>
    HttpMessageHandler Handler(Action<SocketsHttpHandler>? shape = null);
}

/// <summary>Registry of adapters compiled into COVE. Uploaded code is never loaded.</summary>
public interface IAdapterRegistry
{
    IReadOnlyList<AdapterDescriptor> List();
    ISourceAdapter? Find(string kind);
}

public sealed class AdapterRegistry(IEnumerable<ISourceAdapter> adapters) : IAdapterRegistry
{
    private readonly Dictionary<string, ISourceAdapter> _byKind =
        adapters.ToDictionary(a => a.Describe().Kind, StringComparer.Ordinal);
    public IReadOnlyList<AdapterDescriptor> List() => [.. _byKind.Values.Select(a => a.Describe()).OrderBy(d => d.Kind, StringComparer.Ordinal)];
    public ISourceAdapter? Find(string kind) => _byKind.GetValueOrDefault(kind);
}
