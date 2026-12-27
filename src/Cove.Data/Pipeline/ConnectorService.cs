using System.Text.Json;
using Cove.Connectors.Abstractions;
using Cove.Data.Policy;
using Cove.Domain.Entities;
using Cove.Domain.Normalized;
using Cove.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Pipeline;

/// <summary>Resolves a credential reference to its value at the moment a connector needs it.</summary>
public interface ISecretResolver
{
    Task<string?> ResolveAsync(string reference, CancellationToken ct);
}

/// <summary>Reads mounted secret files. A reference is a plain file name; anything that could leave the directory is refused.</summary>
public sealed class FileSecretResolver(string? directory) : ISecretResolver
{
    public async Task<string?> ResolveAsync(string reference, CancellationToken ct)
    {
        if (directory is null || string.IsNullOrEmpty(reference) || reference.Length > 128 || reference is "." or ".." ||
            !reference.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.')) return null;
        var path = Path.Combine(directory, reference);
        return File.Exists(path) ? (await File.ReadAllTextAsync(path, ct)).Trim() : null;
    }
}

public sealed record ConnectorCreate(string Code, string Name, string AdapterKind, JsonElement? Config, IReadOnlyList<string>? PermittedEvidenceStates, bool Authoritative,
    int? FreshnessLimitMinutes, int? ScheduleMinutes);
public sealed record ConnectorUpdate(bool? Paused, int? ScheduleMinutes, bool? ClearSchedule, int? FreshnessLimitMinutes, JsonElement? Config, bool? ResetCheckpoint, string? Version,
    string? Name = null, bool? Authoritative = null);

/// <summary>Source profiles, connection tests and pull runs. Sources are bound to the site in scope when they are created.</summary>
public sealed class ConnectorService(CoveDbContext db, ISiteContext site, IAdapterRegistry adapters, ISecretResolver secrets, TimeProvider clock)
{
    /// <summary>
    /// Settings hold the names of credentials, never credentials. The values are checked, and each named credential has to be stored
    /// already: a password typed where a name belongs can look like a name, and looking it up is the only sure way to tell.
    /// </summary>
    private async Task CheckConfigAsync(ISourceAdapter adapter, JsonElement? config, CancellationToken ct)
    {
        if (config is { ValueKind: not (JsonValueKind.Object or JsonValueKind.Null or JsonValueKind.Undefined) }) throw WorkflowException.Invalid("invalid_configuration", "Configuration must be a JSON object.");
        if (config is { ValueKind: JsonValueKind.Object } obj)
        {
            if (obj.GetRawText().Length > 16_384) throw WorkflowException.Invalid("invalid_configuration", "Configuration is too large.");
            if (ConnectionSettings.Problem(obj) is var (code, message)) throw WorkflowException.Invalid(code, message);
        }
        var issues = adapter.ValidateConfig(config);
        if (issues.Count > 0) throw WorkflowException.Invalid("invalid_configuration", string.Join(" ", issues.Select(i => $"{i.Field}: {i.SafeMessage}")));
        if (config is not { ValueKind: JsonValueKind.Object } named) return;
        foreach (var reference in ConnectionSettings.References(named))
            if (string.IsNullOrEmpty(await secrets.ResolveAsync(reference, ct)))
                throw WorkflowException.Invalid("credential_not_stored", "Nothing was saved: no credential is stored under a name you gave. Give the name, not the credential itself. "
                    + ConnectionSettings.WhereToStore + ConnectionSettings.Answer(await ConnectionSettings.AnswersAsync(named, ct)));
    }

    public async Task<SourceInstance> CreateAsync(ConnectorCreate request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Code) || request.Code.Length > 64 || !request.Code.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
            throw WorkflowException.Invalid("invalid_code", "A connection's code is 1-64 letters, digits, '-' or '_'.");
        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Length > 200) throw WorkflowException.Invalid("invalid_name", "Give the connection a name (200 characters at most).");
        var adapter = adapters.Find(request.AdapterKind) ?? throw WorkflowException.Invalid("unknown_adapter", "No adapter of that kind is built into this release.");
        var descriptor = adapter.Describe();
        var states = request.PermittedEvidenceStates ?? descriptor.EvidenceStates;
        if (states.Count == 0 || states.Any(s => !descriptor.EvidenceStates.Contains(s)))
            throw WorkflowException.Invalid("invalid_evidence_states", "A connection may only assert evidence states its adapter supports: " + string.Join(", ", descriptor.EvidenceStates) + ".");
        if (request.ScheduleMinutes is < 5 or > 44640) throw WorkflowException.Invalid("invalid_schedule", "The schedule interval is between 5 minutes and 31 days.");
        if (request.ScheduleMinutes is not null && adapter is not IPullAdapter) throw WorkflowException.Invalid("invalid_schedule", "A connection that receives files cannot have a schedule.");
        await CheckConfigAsync(adapter, request.Config, ct);
        if (await db.SourceInstances.AnyAsync(s => s.Code == request.Code && s.RemovedAt == null, ct)) throw WorkflowException.Conflict("code_in_use", "A connection with this code already exists in this site.");
        // Two sources with one name cannot be told apart on any screen.
        var name = request.Name.Trim();
        await CheckNameAsync(name, null, ct);
        var now = clock.GetUtcNow();
        var source = new SourceInstance
        {
            Code = request.Code,
            Name = request.Name.Trim(),
            AdapterKind = descriptor.Kind,
            PermittedEvidenceStates = string.Join(',', states),
            Authoritative = request.Authoritative,
            ConfigJson = request.Config is { ValueKind: JsonValueKind.Object } c ? c.GetRawText() : null,
            FreshnessLimitMinutes = request.FreshnessLimitMinutes,
            ScheduleMinutes = request.ScheduleMinutes,
            NextRunAt = request.ScheduleMinutes is null ? null : now,
            Verification = "unverified",
            CreatedAt = now,
        };
        db.SourceInstances.Add(source);
        db.AuditEvents.Add(Audit.Event(site, now, "connector.created", "connector", source.Id.ToString(), null, new { source.Code, source.AdapterKind }));
        await db.SaveChangesAsync(ct);
        return source;
    }

    /// <summary>A removed connection keeps its name in the evidence and does not hold on to it.</summary>
    private async Task CheckNameAsync(string name, Guid? except, CancellationToken ct)
    {
        if (await db.SourceInstances.AnyAsync(s => s.Name == name && s.Id != except && s.RemovedAt == null, ct))
            throw WorkflowException.Conflict("name_in_use", "A connection with this name already exists in this site. Give this one a different name, or open the existing one.");
    }

    public async Task<SourceInstance> UpdateAsync(Guid id, ConnectorUpdate request, CancellationToken ct)
    {
        var source = await db.SourceInstances.FirstOrDefaultAsync(s => s.Id == id && s.RemovedAt == null, ct) ?? throw WorkflowException.NotFound("Source");
        if (request.Version is null) throw WorkflowException.Invalid("version_required", "State the version of the connection you are changing, as returned when you last read it.");
        if (!string.Equals(WorkflowService.Version(source.RowVersion), request.Version, StringComparison.OrdinalIgnoreCase)) throw WorkflowException.Conflict("stale_version", "The connection changed after you read it. Read it again and retry.");
        var adapter = adapters.Find(source.AdapterKind) ?? throw WorkflowException.Conflict("unknown_adapter", "The connection's adapter is not part of this release.");
        var now = clock.GetUtcNow();
        var was = source.Name;
        if (request.Name is not null)
        {
            var name = request.Name.Trim();
            if (name.Length is 0 or > 200) throw WorkflowException.Invalid("invalid_name", "Give the connection a name (200 characters at most).");
            await CheckNameAsync(name, id, ct);
            source.Name = name;
            // A diver and its connection are one thing on every screen.
            foreach (var d in await db.Divers.Where(d => d.SourceInstanceId == id).ToListAsync(ct)) d.Name = name;
        }
        if (request.Authoritative is { } authoritative && authoritative != source.Authoritative)
        {
            source.Authoritative = authoritative;
            // Names from a system of record need no second opinion, and neither do the ones it already gave.
            if (authoritative)
                foreach (var a in await db.AssetAliases.Where(a => a.Status == "candidate" && a.Origin == "authoritative" && db.Assets.Any(x => x.Id == a.AssetId && x.SourceInstanceId == id)).ToListAsync(ct)) a.Status = "approved";
        }
        if (request.Paused is { } paused) source.Paused = paused;
        if (request.ClearSchedule == true) { source.ScheduleMinutes = null; source.NextRunAt = null; }
        if (request.ScheduleMinutes is { } minutes)
        {
            if (minutes is < 5 or > 44640) throw WorkflowException.Invalid("invalid_schedule", "The schedule interval is between 5 minutes and 31 days.");
            if (adapter is not IPullAdapter) throw WorkflowException.Invalid("invalid_schedule", "A connection that receives files cannot have a schedule.");
            source.ScheduleMinutes = minutes;
            source.NextRunAt = now;
        }
        if (request.FreshnessLimitMinutes is { } limit) source.FreshnessLimitMinutes = limit <= 0 ? null : limit;
        if (request.Config is { } config) { await CheckConfigAsync(adapter, config, ct); source.ConfigJson = config.ValueKind == JsonValueKind.Object ? config.GetRawText() : null; source.Verification = "unverified"; }
        if (request.ResetCheckpoint == true)
        {
            // Reconciliation after an identity change or rollback: a new epoch keeps the old records apart from what is read next.
            source.CheckpointJson = null;
            if (source.StoppedReason is not null) source.SourceEpoch++;
            source.StoppedReason = null;
        }
        db.AuditEvents.Add(Audit.Event(site, now, "connector.updated", "connector", source.Id.ToString(), null, new { request.Paused, request.ScheduleMinutes, request.ResetCheckpoint, configChanged = request.Config is not null, request.Authoritative, name = source.Name == was ? null : source.Name, previousName = source.Name == was ? null : was }));
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw WorkflowException.Conflict("stale_version", "The connection changed while your request was being applied. Read it again and retry."); }
        return source;
    }

    /// <summary>Validates access to the source. A source is only marked live-verified by a test that really reached it.</summary>
    public async Task<ConnectionTestResult> TestAsync(Guid id, CancellationToken ct)
    {
        var source = await db.SourceInstances.FirstOrDefaultAsync(s => s.Id == id && s.RemovedAt == null, ct) ?? throw WorkflowException.NotFound("Source");
        var adapter = adapters.Find(source.AdapterKind);
        ConnectionTestResult result;
        if (adapter is IPullAdapter pull)
        {
            using var config = JsonDocument.Parse(string.IsNullOrWhiteSpace(source.ConfigJson) ? "{}" : source.ConfigJson);
            try { result = await pull.TestConnectionAsync(new SourceConnection(config.RootElement, secrets.ResolveAsync), ct); }
            catch (AdapterDocumentException ex) { result = new ConnectionTestResult(false, ex.Code, ex.Message); }
            // The credential is only half of it: say as well whether the address answers, so both can be put right in one go.
            if (result is { Ok: false, Code: "credential_unavailable" })
                result = result with { SafeMessage = "No usable credential is stored under a name in this connection's settings. " + ConnectionSettings.WhereToStore + ConnectionSettings.Answer(await ConnectionSettings.AnswersAsync(config.RootElement, ct)) };
            if (result.Ok && source.Verification == "unverified") source.Verification = "live";
        }
        else if (adapter is IFileAdapter)
            result = new ConnectionTestResult(true, "file_source", "This connection receives files, so there is no address to test. Send a file: it is checked before anything is saved.");
        else result = new ConnectionTestResult(false, "unknown_adapter", "The connection's adapter is not part of this release.");
        db.AuditEvents.Add(Audit.Event(site, clock.GetUtcNow(), "connector.tested", "connector", source.Id.ToString(), null, new { result.Ok, result.Code }));
        await db.SaveChangesAsync(ct);
        return result;
    }

    /// <summary>Queues an incremental or full pull. One run per source at a time: a second request returns the run already in progress.</summary>
    public async Task<(ImportRun Run, bool Existing)> RequestRunAsync(Guid id, bool full, string trigger, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null)
            return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                db.ChangeTracker.Clear();
                await using var tx = await db.Database.BeginTransactionAsync(ct);
                var requested = await RequestRunAsync(id, full, trigger, ct);
                await tx.CommitAsync(ct);
                return requested;
            });
        // Reading does not wait for another request's uncommitted run, so two at the same moment would both see none.
        await db.LockRunRequestsAsync(id, ct);
        var source = await db.SourceInstances.FirstOrDefaultAsync(s => s.Id == id && s.RemovedAt == null, ct) ?? throw WorkflowException.NotFound("Source");
        if (adapters.Find(source.AdapterKind) is not IPullAdapter pull) throw WorkflowException.Conflict("not_a_pull_source", "This connection receives files; upload one instead of requesting a run.");
        if (source.Paused) throw WorkflowException.Conflict("source_paused", "The connection is paused.");
        if (source.StoppedReason is not null) throw WorkflowException.Conflict("source_stopped", "The connection stopped for reconciliation (" + source.StoppedReason + "). Review it and reset its checkpoint before running it again.");
        var active = await db.ImportRuns.Where(r => r.SourceInstanceId == source.Id && (r.Status == ImportStatus.Queued || r.Status == ImportStatus.Running)).OrderByDescending(r => r.Number).FirstOrDefaultAsync(ct);
        if (active is not null) return (active, true);
        var descriptor = pull.Describe();
        var now = clock.GetUtcNow();
        var run = new ImportRun
        {
            SourceInstanceId = source.Id,
            Mode = "commit",
            Status = ImportStatus.Queued,
            AdapterKind = descriptor.Kind,
            AdapterVersion = descriptor.AdapterVersion,
            RequestedBy = site.Actor,
            CreatedAt = now,
            Trigger = trigger,
            PullKind = full ? "full" : "incremental",
        };
        db.ImportRuns.Add(run);
        db.Outbox.Add(new OutboxMessage { SiteId = source.SiteId, Topic = Topics.ImportRun, PayloadJson = JsonSerializer.Serialize(new ImportMessage(run.Id), Canonical.Json), CreatedAt = now });
        db.AuditEvents.Add(Audit.Event(site, now, "connector.run_requested", "import", run.Id.ToString(), null, new { source = source.Code, full, trigger }));
        await db.SaveChangesAsync(ct);
        await db.Entry(run).ReloadAsync(ct);
        return (run, false);
    }

    /// <summary>
    /// Claims one due scheduled source for this worker. The claim is an optimistic update on the source row, so when two
    /// workers race for the same run exactly one wins and the other moves on.
    /// </summary>
    /// <summary>
    /// Claims one due occurrence and queues its run in a single transaction: the schedule moves on, the occurrence is
    /// recorded under a unique key and the run and its message are written, or none of it happens. A replica that
    /// read the same due time afterwards finds nothing to update, and the unique key refuses it even if it did not check.
    /// A worker that stops part-way leaves the occurrence due for the next scheduler pass.
    /// </summary>
    public async Task<bool> ClaimAndQueueDueAsync(Guid sourceId, string worker, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var seen = await db.SourceInstances.AsNoTracking().FirstOrDefaultAsync(s => s.Id == sourceId, ct);
        if (seen is null || seen.Paused || seen.StoppedReason is not null || seen.ScheduleMinutes is not { } minutes || seen.NextRunAt is not { } due || due > now) return false;
        try
        {
            return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                db.ChangeTracker.Clear();
                await using var tx = await db.Database.BeginTransactionAsync(ct);
                var next = now.AddMinutes(minutes);
                if (await db.SourceInstances.Where(s => s.Id == sourceId && !s.Paused && s.StoppedReason == null && s.NextRunAt == due)
                        .ExecuteUpdateAsync(u => u.SetProperty(s => s.NextRunAt, next).SetProperty(s => s.LeaseOwner, worker).SetProperty(s => s.LeaseUntil, (DateTimeOffset?)null), ct) == 0) return false;
                var occurrence = new ScheduleOccurrence { SiteId = seen.SiteId, SubjectKind = "connector", SubjectId = sourceId, DueAt = due, ClaimedBy = worker, ClaimedAt = now };
                db.ScheduleOccurrences.Add(occurrence);
                await db.SaveChangesAsync(ct);
                var (run, existing) = await RequestRunAsync(sourceId, false, "scheduled", ct);
                // A run already in progress absorbs this occurrence; no second run is queued behind it.
                occurrence.StartedId = existing ? null : run.Id;
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
                return !existing;
            });
        }
        catch (DbUpdateException) { db.ChangeTracker.Clear(); return false; }
    }
}
