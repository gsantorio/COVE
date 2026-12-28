using System.Text.Json;
using Cove.Data;
using Cove.Data.Retention;
using Cove.Data.Storage;
using Cove.Domain.Configuration;
using Cove.Domain.Entities;
using Cove.Domain.Vocabulary;
using Cove.Reporting;
using Cove.Worker;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Cove.IntegrationTests;

/// <summary>
/// Retention against real PostgreSQL as the application login. The hold register is a stand-in: this release has none, so
/// these tests show how the purge treats holds, not that COVE can record one.
/// </summary>
[Collection("cove")]
[Trait("Category", "Integration")]
public sealed class RetentionTests(CoveFixture fx)
{
    private static readonly DateTimeOffset Old = new(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);
    /// <summary>Older than the seeded rows, younger than <see cref="Old"/>: other tests' data is never due.</summary>
    private const int Days = 1500;

    private sealed class Register(params LegalHold[] holds) : ILegalHoldRegister
    {
        public bool Available => true;
        public Task<IReadOnlyList<LegalHold>> ActiveAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<LegalHold>>(holds);
    }

    private sealed record Seeded(Guid Source, Guid PreviewId, string File, Guid RejectedId, Guid AcceptedId, Guid AuditId);

    private async Task<T> InWestAsync<T>(Func<IServiceProvider, CoveDbContext, SiteContext, Task<T>> work)
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
        var site = scope.ServiceProvider.GetRequiredService<SiteContext>();
        site.Set((await db.Sites.FirstAsync(s => s.Code == "west")).Id, "test", "system");
        return await work(scope.ServiceProvider, db, site);
    }

    private Task<Seeded> SeedAsync(string source) => InWestAsync(async (sp, db, site) =>
    {
        var store = sp.GetRequiredService<IEvidenceStore>();
        var staged = await store.StageAsync(site.SiteId!.Value, new MemoryStream([1, 2, 3]), 100, default);
        var src = await db.SourceInstances.FirstAsync(s => s.Code == source);
        var run = new ImportRun { SourceInstanceId = src.Id, Mode = "preview", Status = ImportStatus.Previewed, AdapterKind = src.AdapterKind, AdapterVersion = "1.0.0", RequestedBy = "test", StagedObjectRef = staged.Reference, ContentDigest = staged.Sha256, CreatedAt = Old, FinishedAt = Old };
        db.ImportRuns.Add(run);
        ImportRowOutcome Row(string outcome) => new() { ImportRunId = run.Id, RowLocator = "row", Outcome = outcome };
        var (rejected, accepted) = (Row(RowOutcomeKind.Rejected), Row(RowOutcomeKind.Accepted));
        var audit = new AuditEvent { SiteId = site.SiteId, Actor = "test", ActorKind = "system", Action = "test.old", ResourceKind = "test", At = Old };
        db.AddRange(rejected, accepted, audit);
        await db.SaveChangesAsync();
        return new Seeded(src.Id, run.Id, staged.Reference, rejected.Id, accepted.Id, audit.Id);
    });

    private Task<int> PurgeAsync(ILegalHoldRegister holds) => InWestAsync((sp, db, site) =>
    {
        var options = new CoveOptions { Retention = { StagedUploadDays = Days, RejectedRowDays = Days, AuditEventDays = Days } };
        return new RetentionPurge(db, site, sp.GetRequiredService<IEvidenceStore>(), holds, options, TimeProvider.System).RunAsync(default);
    });

    /// <summary>Which of the four records and the file are still there.</summary>
    private Task<(bool Staged, bool File, bool Rejected, bool Accepted, bool Audit)> LeftAsync(Seeded s) => InWestAsync(async (sp, db, site) =>
    {
        bool file;
        try { await using var f = await sp.GetRequiredService<IEvidenceStore>().OpenStagedAsync(site.SiteId!.Value, s.File, default); file = true; }
        catch (FileNotFoundException) { file = false; }
        return ((await db.ImportRuns.AsNoTracking().FirstAsync(r => r.Id == s.PreviewId)).StagedObjectRef is not null, file, await db.ImportRowOutcomes.AnyAsync(o => o.Id == s.RejectedId),
            await db.ImportRowOutcomes.AnyAsync(o => o.Id == s.AcceptedId), await db.AuditEvents.AnyAsync(e => e.Id == s.AuditId));
    });

    [Fact]
    public async Task Held_records_survive_and_each_deletion_batch_is_audited()
    {
        var held = await SeedAsync("west-cmdb");
        var free = await SeedAsync("west-cipherazzi");
        var all = (true, true, true, true, true);

        // A hold on the whole site: nothing goes, and nothing is recorded as deleted.
        Assert.Equal(0, await PurgeAsync(new Register(new LegalHold(Guid.NewGuid(), null))));
        Assert.Equal(all, await LeftAsync(held));
        Assert.Equal(all, await LeftAsync(free));

        // A hold on one source: its records stay, the other source's go. Audit events stay while any hold is active.
        var before = DateTimeOffset.UtcNow;
        Assert.Equal(2, await PurgeAsync(new Register(new LegalHold(Guid.NewGuid(), held.Source))));
        Assert.Equal(all, await LeftAsync(held));
        Assert.Equal((false, false, false, true, true), await LeftAsync(free));
        var events = await InWestAsync((_, db, _) => db.AuditEvents.AsNoTracking().Where(e => e.Action == RetentionPurge.AuditAction && e.At >= before).ToListAsync());
        Assert.Equal(["rejectedRows", "stagedUploads"], events.Select(e => e.ResourceId!).Order(StringComparer.Ordinal));
        Assert.All(events, e => Assert.Equal(1, JsonDocument.Parse(e.DetailsJson!).RootElement.GetProperty("deleted").GetInt32()));

        // No hold: the rest goes, and the records of the earlier deletions stay.
        Assert.Equal(4, await PurgeAsync(new Register()));
        Assert.Equal((false, false, false, true, false), await LeftAsync(held));
        Assert.Equal(0, await PurgeAsync(new Register()));
        Assert.Equal(5, await InWestAsync((_, db, _) => db.AuditEvents.CountAsync(e => e.Action == RetentionPurge.AuditAction && e.At >= before)));
    }

    [Fact]
    public async Task Workers_that_purge_at_the_same_time_delete_and_record_each_thing_once()
    {
        await PurgeAsync(new Register());
        var before = DateTimeOffset.UtcNow;
        var seeded = await SeedAsync("west-cmdb");
        var deleted = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => PurgeAsync(new Register())));
        Assert.Equal(3, deleted.Sum());
        Assert.Equal((false, false, false, true, false), await LeftAsync(seeded));
        Assert.Equal(3, await InWestAsync((_, db, _) => db.AuditEvents.CountAsync(e => e.Action == RetentionPurge.AuditAction && e.At >= before)));
    }

    [Fact]
    public async Task Rows_that_were_already_stored_go_with_the_rejected_ones_and_what_waits_for_review_stays()
    {
        var held = await SeedAsync("west-cmdb");
        var free = await SeedAsync("west-cipherazzi");
        var rows = await InWestAsync(async (_, db, _) =>
        {
            ImportRowOutcome Row(Guid run, string outcome, string? code = null, bool unresolved = false) => new() { ImportRunId = run, RowLocator = "row", Outcome = outcome, Code = code, Unresolved = unresolved };
            var made = new[] { Row(free.PreviewId, RowOutcomeKind.Duplicate), Row(free.PreviewId, RowOutcomeKind.Accepted, "would_add"), Row(free.PreviewId, RowOutcomeKind.Accepted, "ambiguous_revision", true), Row(held.PreviewId, RowOutcomeKind.Duplicate) };
            db.AddRange(made);
            await db.SaveChangesAsync();
            return made.Select(r => r.Id).ToList();
        });
        await PurgeAsync(new Register(new LegalHold(Guid.NewGuid(), held.Source)));
        var left = await InWestAsync((_, db, _) => db.ImportRowOutcomes.Where(o => rows.Contains(o.Id)).Select(o => o.Id).ToListAsync());
        Assert.Equal(rows[2..].Order(), left.Order());
        await PurgeAsync(new Register());
    }

    [Fact]
    public async Task Without_a_hold_register_nothing_can_be_deleted()
    {
        var seeded = await SeedAsync("west-context");
        Assert.IsType<NoLegalHoldRegister>(fx.Factory.Services.GetRequiredService<ILegalHoldRegister>());
        await Assert.ThrowsAsync<InvalidOperationException>(() => PurgeAsync(new NoLegalHoldRegister()));
        Assert.Equal((true, true, true, true, true), await LeftAsync(seeded));
        await PurgeAsync(new Register());
    }

    [Fact]
    public async Task Run_report_generates_a_queued_job_without_the_queue_and_only_in_its_site()
    {
        var number = await InWestAsync(async (_, db, site) =>
        {
            var binding = await db.RoleBindings.FirstAsync(b => b.Subject == "demo:ana.west");
            var at = DateTimeOffset.UtcNow;
            var parameters = new ReportParameters(at.AddDays(-1), at, at, null, null, null, [], new ReportGrant([binding.Id], [binding.Role]));
            // No outbox row: only the command can finish this job.
            var job = new ReportJob { Kind = ReportKinds.ExecutiveReadiness, Format = ReportFormats.Json, Status = ReportStatus.Queued, RequestedBy = "demo:ana.west", ParametersJson = JsonSerializer.Serialize(parameters, Domain.Normalized.Canonical.Json), CreatedAt = at };
            db.ReportJobs.Add(job);
            await db.SaveChangesAsync();
            await db.Entry(job).ReloadAsync();
            return job.PublicId;
        });
        Assert.Equal(64, await RunReportCommand.RunAsync(fx.Factory.Services, ["run-report"], default));
        Assert.Equal(66, await RunReportCommand.RunAsync(fx.Factory.Services, ["run-report", "--site", "east", "--report", number], default));
        Assert.Equal(0, await RunReportCommand.RunAsync(fx.Factory.Services, ["run-report", "--site", "west", "--report", number], default));
    }
}
