using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Cove.Api.Hosting;
using Cove.Connectors.Abstractions;
using Cove.Data;
using Cove.Data.Pipeline;
using Cove.Data.Storage;
using Cove.Data.Telemetry;
using Cove.Domain.Configuration;
using Cove.Domain.Entities;
using Cove.Reporting;
using Cove.Worker;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Cove.IntegrationTests;

/// <summary>Uploads and finished reports kept in the database (Cove:EvidenceStore:Kind=Database), and the command that moves an installation there.</summary>
[Collection("cove")]
[Trait("Category", "Integration")]
public sealed class StoredFilesTests(CoveFixture fx) : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("cove-files-").FullName;
    private string Evidence => Path.Combine(_dir, "evidence");
    private string Keys => Path.Combine(_dir, "keys");
    public void Dispose() => Directory.Delete(_dir, true);

    /// <summary>What another machine has: services of its own, with nothing in common but the database and its login.</summary>
    private ServiceProvider Machine(string? connection = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddCoveData(new CoveOptions
        {
            Environment = "Demo",
            Database = { ConnectionString = connection ?? fx.Options.Database.ConnectionString, PasswordFile = fx.Options.Database.PasswordFile },
            EvidenceStore = { Kind = "Database" },
        });
        services.AddCoveReporting();
        return services.BuildServiceProvider();
    }

    private static string Sha(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static async Task<byte[]> AllAsync(Stream stream)
    {
        await using (stream)
        {
            using var copy = new MemoryStream();
            await stream.CopyToAsync(copy);
            return copy.ToArray();
        }
    }

    /// <summary>A number, asked with the login of the application and with this site in the session, or with none.</summary>
    private async Task<long> CountAsync(Guid? site, string table, string where = "true")
    {
        await using var conn = new NpgsqlConnection(fx.AppConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand($"SELECT set_config('cove.site_id', '{site}', false); SELECT count(*) FROM \"{table}\" WHERE {where}", conn);
        await using var reader = await cmd.ExecuteReaderAsync();
        await reader.NextResultAsync();
        await reader.ReadAsync();
        return reader.GetInt64(0);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(DatabaseFiles.PieceBytes)]
    [InlineData(2 * DatabaseFiles.PieceBytes + 12_345)]
    public async Task An_upload_staged_on_one_machine_is_read_and_purged_on_another(int size)
    {
        await using var pair = new Pair(Machine(), Machine());
        var (one, two) = pair;
        var (site, bytes) = (Guid.NewGuid(), RandomNumberGenerator.GetBytes(size));
        var store = one.GetRequiredService<IEvidenceStore>();
        Assert.IsType<DatabaseEvidenceStore>(store);
        var staged = await store.StageAsync(site, new Dribble(bytes), size, default); // the limit itself is allowed
        Assert.Equal((Sha(bytes), (long)size), (staged.Sha256, staged.Length));

        var other = two.GetRequiredService<IEvidenceStore>();
        Assert.Equal(bytes, await AllAsync(await other.OpenStagedAsync(site, staged.Reference, default)));
        await using (var sync = await other.OpenStagedAsync(site, staged.Reference, default))
        {
            using var copy = new MemoryStream();
            sync.CopyTo(copy);
            Assert.Equal(bytes, copy.ToArray());
        }
        // A report is another area: neither finds the other's files.
        Assert.Null(await two.GetRequiredService<IReportStore>().ReadAsync(site, staged.Reference, default));
        await two.GetRequiredService<IReportStore>().DeleteAsync(site, staged.Reference, default);
        Assert.Equal((size + DatabaseFiles.PieceBytes - 1) / DatabaseFiles.PieceBytes, await CountAsync(site, "StoredFilePieces"));

        await other.PurgeStagedAsync(site, staged.Reference, default);
        await other.PurgeStagedAsync(site, staged.Reference, default);
        await Assert.ThrowsAsync<FileNotFoundException>(() => store.OpenStagedAsync(site, staged.Reference, default));
        Assert.Equal((0, 0), (await CountAsync(site, "StoredFiles"), await CountAsync(site, "StoredFilePieces")));
    }

    [Fact]
    public async Task An_upload_over_the_limit_or_cut_off_leaves_nothing_and_a_file_that_is_not_complete_cannot_be_opened()
    {
        await using var machine = Machine();
        var (site, store) = (Guid.NewGuid(), machine.GetRequiredService<IEvidenceStore>());
        var bytes = RandomNumberGenerator.GetBytes(DatabaseFiles.PieceBytes + 100);
        Assert.Equal(bytes.Length - 1, (await Assert.ThrowsAsync<UploadTooLargeException>(() => store.StageAsync(site, new MemoryStream(bytes), bytes.Length - 1, default))).Limit);
        await Assert.ThrowsAsync<EndOfStreamException>(() => store.StageAsync(site, new Dribble(bytes, breaksAt: DatabaseFiles.PieceBytes + 50), 1L << 30, default));
        Assert.Equal((0, 0), (await CountAsync(site, "StoredFiles"), await CountAsync(site, "StoredFilePieces")));

        // As a process that ended in the middle leaves it.
        var staged = await store.StageAsync(site, new MemoryStream(bytes), bytes.Length, default);
        await SqlAsync($"UPDATE \"StoredFiles\" SET \"Sha256\" = NULL, \"Length\" = NULL WHERE \"SiteId\" = '{site}'");
        await Assert.ThrowsAsync<FileNotFoundException>(() => store.OpenStagedAsync(site, staged.Reference, default));
        // A piece that is gone is an error, never a shorter file.
        staged = await store.StageAsync(site, new MemoryStream(bytes), bytes.Length, default);
        await SqlAsync($"DELETE FROM \"StoredFilePieces\" WHERE \"SiteId\" = '{site}' AND \"Number\" = 1");
        await Assert.ThrowsAsync<IOException>(async () => await AllAsync(await store.OpenStagedAsync(site, staged.Reference, default)));
        await Assert.ThrowsAsync<ArgumentException>(() => store.OpenStagedAsync(site, "../../etc/passwd", default));
    }

    [Fact]
    public async Task An_upload_that_lost_a_piece_while_it_was_written_is_refused()
    {
        await using var machine = Machine();
        var (site, store) = (Guid.NewGuid(), machine.GetRequiredService<IEvidenceStore>());
        var bytes = RandomNumberGenerator.GetBytes(3 * DatabaseFiles.PieceBytes + 100);
        // As when a standby takes over that the second piece had not reached: the rest goes there, and the file has a hole.
        var content = new Dribble(bytes, meanwhile: (3 * DatabaseFiles.PieceBytes, () => SqlAsync($"DELETE FROM \"StoredFilePieces\" WHERE \"SiteId\" = '{site}' AND \"Number\" = 1")));
        await Assert.ThrowsAsync<IOException>(() => store.StageAsync(site, content, bytes.Length, default));
        Assert.Equal((0, 0), (await CountAsync(site, "StoredFiles"), await CountAsync(site, "StoredFilePieces")));
    }

    [Fact]
    public async Task The_hourly_pass_removes_files_that_no_record_names_after_a_day_and_old_waits_of_the_sign_in()
    {
        await using var cove = await Installation.StartAsync(fx, extra: new() { ["Cove__EvidenceStore__Kind"] = "Database" });
        await cove.SetUpAsync();
        var site = await cove.InSiteAsync(null, db => db.Sites.Select(s => s.Id).SingleAsync());
        var store = cove.Factory.Services.GetRequiredService<IEvidenceStore>();
        async Task<Guid> FileAsync() => Guid.ParseExact((await store.StageAsync(site, new MemoryStream([1, 2, 3]), 100, default)).Reference, "N");
        var run = await UploadAsync(cove.Factory, "preview");
        var named = Guid.ParseExact(await cove.InSiteAsync("head-office", db => db.ImportRuns.Where(r => r.Id == run).Select(r => r.StagedObjectRef!).SingleAsync()), "N");
        var (report, complete, begun) = (await FileAsync(), await FileAsync(), await FileAsync());
        await cove.InSiteAsync("head-office", async db =>
        {
            db.Add(new ReportJob { Kind = ReportKinds.ExecutiveReadiness, Format = ReportFormats.Json, Status = "succeeded", RequestedBy = "test", ParametersJson = "{}", ObjectRef = report.ToString("N"), CreatedAt = DateTimeOffset.UtcNow });
            await db.StoredFiles.Where(f => f.Id == begun).ExecuteUpdateAsync(u => u.SetProperty(f => f.Sha256, (string?)null).SetProperty(f => f.Length, (long?)null));
            return await db.SaveChangesAsync();
        });
        await cove.SqlAsync("INSERT INTO \"SignInWaits\" (\"Key\", \"Failures\", \"LastAt\") VALUES ('a:old', 1, now() - interval '25 hours'), ('a:new', 1, now())");
        async Task<Guid[]> PassAsync()
        {
            using var pass = ActivatorUtilities.CreateInstance<RetentionWorker>(cove.Factory.Services);
            await pass.TickAsync(default);
            return await cove.InSiteAsync("head-office", db => db.StoredFiles.Select(f => f.Id).ToArrayAsync());
        }

        Assert.Equal(new[] { named, report, complete, begun }.Order(), (await PassAsync()).Order()); // none is a day old
        Assert.Equal(["a:new"], await cove.InSiteAsync(null, db => db.SignInWaits.Where(w => w.Key == "a:old" || w.Key == "a:new").Select(w => w.Key).ToListAsync()));
        cove.Time.Ahead += TimeSpan.FromHours(23);
        Assert.Equal(4, (await PassAsync()).Length);
        cove.Time.Ahead += TimeSpan.FromHours(2);
        Assert.Equal(new[] { named, report }.Order(), (await PassAsync()).Order());
        Assert.Equal([named, report], (await cove.InSiteAsync("head-office", db => db.StoredFilePieces.Select(p => p.FileId).Distinct().ToListAsync())).Order());
    }

    [Fact]
    public async Task A_report_saved_on_one_machine_is_read_on_another_and_never_in_another_site()
    {
        await using var pair = new Pair(Machine(), Machine());
        var (one, two) = pair;
        var (mine, other) = (Guid.NewGuid(), Guid.NewGuid());
        var bytes = RandomNumberGenerator.GetBytes(DatabaseFiles.PieceBytes + 7);
        var saved = await one.GetRequiredService<IReportStore>().SaveAsync(mine, bytes, default);
        Assert.Equal((Sha(bytes), (long)bytes.Length), (saved.Sha256, saved.Length));
        var reports = two.GetRequiredService<IReportStore>();
        Assert.IsType<DatabaseReportStore>(reports);
        Assert.Equal(bytes, await reports.ReadAsync(mine, saved.Reference, default));

        // Another site knows the reference and gets nothing, removes nothing.
        Assert.Null(await reports.ReadAsync(other, saved.Reference, default));
        await reports.DeleteAsync(other, saved.Reference, default);
        // The same asked of the database itself, as the application's login and without its code.
        var id = Guid.ParseExact(saved.Reference, "N");
        foreach (var (table, column, rows) in new[] { ("StoredFiles", "Id", 1L), ("StoredFilePieces", "FileId", 2L) })
        {
            Assert.Equal(rows, await CountAsync(mine, table, $"\"{column}\" = '{id}'"));
            Assert.Equal(0, await CountAsync(other, table, $"\"{column}\" = '{id}'"));
            Assert.Equal(0, await CountAsync(null, table));
        }
        // Nor can another site add a piece to it, or a file for it.
        foreach (var insert in new[] { $"INSERT INTO \"StoredFilePieces\" VALUES ('{mine}', '{id}', 9, 'x')", $"INSERT INTO \"StoredFiles\" (\"Id\", \"SiteId\", \"Area\", \"CreatedAt\") VALUES (gen_random_uuid(), '{mine}', 'report', now())" })
        {
            await using var conn = new NpgsqlConnection(fx.AppConnectionString);
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand($"SELECT set_config('cove.site_id', '{other}', false); {insert}", conn);
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Assert.ThrowsAsync<PostgresException>(() => cmd.ExecuteNonQueryAsync())).SqlState);
        }

        await reports.DeleteAsync(mine, saved.Reference, default);
        Assert.Null(await reports.ReadAsync(mine, saved.Reference, default));
        Assert.Equal(0, await CountAsync(mine, "StoredFilePieces"));
    }

    [Fact]
    public async Task An_upload_of_64_MiB_is_never_in_memory_as_a_whole()
    {
        const int Size = 64 << 20;
        await using var machine = Machine();
        var (site, store) = (Guid.NewGuid(), machine.GetRequiredService<IEvidenceStore>());
        await store.PurgeStagedAsync(site, Guid.NewGuid().ToString("N"), default); // everything is loaded once before it is measured
        var before = GC.GetTotalMemory(forceFullCollection: true);
        long most = 0;
        using var done = new CancellationTokenSource();
        // What is held is what counts, so each look collects first what nobody holds.
        var watch = Task.Run(async () => { while (!done.IsCancellationRequested) { most = Math.Max(most, GC.GetTotalMemory(forceFullCollection: true) - before); await Task.Delay(20); } });
        var staged = await store.StageAsync(site, new Pattern(Size), Size, default);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long read = 0;
        await using (var stream = await store.OpenStagedAsync(site, staged.Reference, default))
        {
            var buffer = new byte[81920];
            for (int n; (n = await stream.ReadAsync(buffer)) > 0; read += n) sha.AppendData(buffer, 0, n);
        }
        done.Cancel();
        await watch;
        Assert.Equal((Size, staged.Sha256), (read, Convert.ToHexStringLower(sha.GetHashAndReset())));
        Assert.Equal(64, await CountAsync(site, "StoredFilePieces"));
        await store.PurgeStagedAsync(site, staged.Reference, default);
        Assert.True(most is > 0 and < 24 << 20, $"{most >> 20} MiB more were held at once.");
    }

    [Fact]
    public async Task The_store_says_when_it_cannot_be_used()
    {
        await using (var machine = Machine()) Assert.True(await machine.GetRequiredService<IEvidenceStore>().IsAvailableAsync(default));
        // A database that was never migrated, and one that is not there.
        await using (var machine = Machine(new NpgsqlConnectionStringBuilder(fx.Options.Database.ConnectionString) { Database = "postgres" }.ConnectionString)) Assert.False(await machine.GetRequiredService<IEvidenceStore>().IsAvailableAsync(default));
        await using (var machine = Machine(new NpgsqlConnectionStringBuilder(fx.Options.Database.ConnectionString) { Port = 1 }.ConnectionString)) Assert.False(await machine.GetRequiredService<IEvidenceStore>().IsAvailableAsync(default));
    }

    // ---------- Whole installations ----------

    private static async Task<JsonElement> ReportAsync(Browser person)
    {
        var asked = await person.ExpectAsync(202, HttpMethod.Post, "/api/v1/reports", new { kind = "executiveReadiness", format = "json", from = "2026-12-01T00:00:00Z", to = "2026-12-02T00:00:00Z" });
        for (var i = 0; ; i++)
        {
            var job = await person.GetAsync("/api/v1/reports/" + asked.GetProperty("id").GetString());
            if (job.GetProperty("status").GetString() == "succeeded") return job;
            Assert.True(i < 240 && job.GetProperty("status").GetString() != "failed", job.GetRawText());
            await Task.Delay(250);
        }
    }

    private static async Task<string> DownloadedAsync(Browser person, JsonElement job)
    {
        var response = await person.SendAsync(HttpMethod.Get, $"/api/v1/reports/{job.GetProperty("id").GetString()}/download");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return Sha(await response.Content.ReadAsByteArrayAsync());
    }

    private static async Task<string> AnalystAsync(Installation cove, Browser root)
    {
        var id = await cove.AddPersonAsync(root, "ana.reports");
        await root.ExpectAsync(200, HttpMethod.Put, $"/api/v1/instance/accounts/{id}/sites/head-office", new { roles = new[] { "analyst" }, entitlements = new { evidence = true, export = true, approval = false } });
        return "ana.reports";
    }

    /// <summary>Accepts an upload on one host, as its API does.</summary>
    private async Task<Guid> UploadAsync(WebApplicationFactory<Program> host, string mode)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
        scope.ServiceProvider.GetRequiredService<SiteContext>().Set(db.Sites.Single().Id, "test", "user");
        var source = await db.SourceInstances.FirstOrDefaultAsync();
        if (source is null)
        {
            db.Add(source = new SourceInstance { Code = "cmdb", Name = "CMDB", AdapterKind = "cmdb.snapshot", Authoritative = true, PermittedEvidenceStates = "installed", CreatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        }
        var text = await File.ReadAllTextAsync(Path.Combine(fx.RepoRoot, "fixtures", "payroll", "west", "cmdb-snapshot.json"));
        using var file = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text.Replace("\"west\"", "\"head-office\"", StringComparison.Ordinal)));
        return (await scope.ServiceProvider.GetRequiredService<ImportIntake>().AcceptAsync(source, mode, new FileManifest { SourceCode = "cmdb", FileName = "cmdb-snapshot.json" }, file, null, "test", null, default)).Run.Id;
    }

    private static async Task<ImportRun> FinishedAsync(Installation cove, Guid run)
    {
        for (var i = 0; ; i++)
        {
            var now = await cove.InSiteAsync("head-office", db => db.ImportRuns.AsNoTracking().SingleAsync(r => r.Id == run));
            if (now.Status is "succeeded" or "previewed") return now;
            Assert.True(i < 240 && now.Status != "failed", now.Status + " " + now.FailureCode + " " + now.Accepted + "+" + now.Rejected);
            await Task.Delay(250);
        }
    }

    [Fact]
    public async Task Two_machines_share_uploads_and_reports_through_the_database()
    {
        Func<CoveOptions>? worker = null; // the first machine runs none
        await using var cove = await Installation.StartAsync(fx, services: s => { if (worker is not null) s.AddCoveWorker(worker()); }, extra: new()
        {
            ["Cove__EvidenceStore__Kind"] = "Database",
            ["Cove__EvidenceStore__DirectoryPath"] = "",
            ["Cove__Identity__SessionKeyRing"] = "Database",
        });
        var ready = await (await cove.Open().Http.GetAsync("/health/ready")).Content.ReadAsStringAsync();
        Assert.Contains("\"evidenceStore\":true", ready, StringComparison.Ordinal);
        Assert.Contains("\"status\":\"ready\"", ready, StringComparison.Ordinal);
        var root = await cove.SetUpAsync();
        var analyst = await AnalystAsync(cove, root);

        var run = await UploadAsync(cove.Factory, "commit");
        Assert.Equal(1, await cove.InSiteAsync("head-office", db => db.StoredFiles.CountAsync(f => f.Area == StoredFile.Staged && f.Sha256 != null)));
        worker = () => cove.Options;
        var second = cove.StartHost();
        var done = await FinishedAsync(cove, run);
        Assert.Equal(("succeeded", true, null), (done.Status, done.Accepted > 0, done.StagedObjectRef));
        for (var i = 0; i < 40 && await cove.InSiteAsync("head-office", db => db.StoredFilePieces.AnyAsync()); i++) await Task.Delay(100); // purged right after the commit
        Assert.False(await cove.InSiteAsync("head-office", db => db.StoredFiles.AnyAsync()));

        // Made by the second machine, asked for and downloaded on the first, and then on the second.
        var ana = await cove.SignInAsync(analyst);
        var report = await ReportAsync(ana);
        Assert.Equal(report.GetProperty("sha256").GetString(), await DownloadedAsync(ana, report));
        Assert.Equal(report.GetProperty("sha256").GetString(), await DownloadedAsync(await cove.SignInAsync(analyst, host: second), report));

        // The backup tool leaves the time of the last backup in the database.
        async Task<string> MetricsAsync()
        {
            await using var scope = second.Services.CreateAsyncScope();
            var sampler = ActivatorUtilities.CreateInstance<GaugeSampler>(scope.ServiceProvider);
            await sampler.EnsureFreshAsync(default);
            return scope.ServiceProvider.GetRequiredService<PrometheusExporter>().Write();
        }
        Assert.DoesNotContain("\ncove_backup_age_seconds ", await MetricsAsync(), StringComparison.Ordinal);
        await cove.SqlAsync("UPDATE \"InstanceState\" SET \"LastBackupAt\" = now() - interval '2 hours'");
        Assert.InRange(double.Parse((await MetricsAsync()).Split('\n').Single(l => l.StartsWith("cove_backup_age_seconds ", StringComparison.Ordinal)).Split(' ')[1], System.Globalization.CultureInfo.InvariantCulture), 7190, 7300);
        await cove.SqlAsync("UPDATE \"InstanceState\" SET \"LastBackupAt\" = now() + interval '2 hours'");
        Assert.DoesNotContain("\ncove_backup_age_seconds ", await MetricsAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_installation_of_one_machine_moves_its_files_and_keys_into_the_database_and_loses_nothing()
    {
        Directory.CreateDirectory(Evidence);
        Directory.CreateDirectory(Keys);
        Func<CoveOptions>? worker = null;
        await using var cove = await Installation.StartAsync(fx, services: s => { if (worker is not null) s.AddCoveWorker(worker()); }, extra: new()
        {
            ["Cove__EvidenceStore__Kind"] = "Directory",
            ["Cove__EvidenceStore__DirectoryPath"] = Evidence,
            ["Cove__Identity__SessionKeyRing"] = "Path",
            ["Cove__Identity__SessionKeyRingPath"] = Keys,
        });
        var before = cove.Factory;
        var root = await cove.SetUpAsync();
        var analyst = await AnalystAsync(cove, root);
        worker = () => cove.Options;
        var working = cove.StartHost();
        var report = await ReportAsync(await cove.SignInAsync(analyst));
        var run = await FinishedAsync(cove, await UploadAsync(before, "preview")); // checked, and still waiting for someone to save it
        Assert.NotNull(run.StagedObjectRef);
        var secret = before.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("test.move").Protect("kept");
        var site = await cove.InSiteAsync(null, db => db.Sites.Select(s => s.Id).SingleAsync());
        var orphan = Path.Combine(Evidence, "reports", site.ToString("N"), Guid.NewGuid().ToString("N"));
        await File.WriteAllTextAsync(orphan, "no record refers to this");
        await working.DisposeAsync();

        string Sources() => string.Join('\n', new[] { Evidence, Keys }.SelectMany(d => Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories)).Order(StringComparer.Ordinal).Select(f => f + " " + Sha(File.ReadAllBytes(f))));
        var source = Sources();
        worker = null;
        var host = cove.StartHost(); // the settings of before: the command runs first, and the switch comes when it has worked
        Task<(int Exit, string Out, string Error)> MoveAsync(params string[] more) => Installation.CommandAsync(() => FilesToDatabaseCommand.RunAsync(host.Services, cove.Options, ["files-to-database", .. more], default));
        async Task<string> RowsAsync()
        {
            var files = await cove.InSiteAsync("head-office", db => db.StoredFiles.AsNoTracking().OrderBy(f => f.Id).ToListAsync());
            var pieces = await cove.InSiteAsync("head-office", db => db.StoredFilePieces.CountAsync());
            await using var scope = host.Services.CreateAsyncScope();
            var keys = await scope.ServiceProvider.GetRequiredService<CoveDbContext>().ProtectionKeys.AsNoTracking().OrderBy(k => k.Id).ToListAsync();
            return JsonSerializer.Serialize(new { files, pieces, keys });
        }

        // A file that is missing is never passed over in silence. The rest arrives all the same.
        var staged = Path.Combine(Evidence, "transient", site.ToString("N"), run.StagedObjectRef);
        File.Move(staged, staged + ".away");
        var incomplete = await MoveAsync();
        Assert.Equal(65, incomplete.Exit);
        Assert.Contains("uploads waiting to be read: 0 copied, 0 in the database already, 1 MISSING", incomplete.Out, StringComparison.Ordinal);
        Assert.Contains("NOT complete", incomplete.Error, StringComparison.Ordinal);
        Assert.Equal(0, (await MoveAsync("--accept-missing")).Exit);
        // Nor is one that is not what the record says, or what an interrupted run left behind.
        await File.WriteAllTextAsync(staged, "something else");
        Assert.Contains("1 DAMAGED", (await MoveAsync()).Out, StringComparison.Ordinal);
        File.Move(staged + ".away", staged, overwrite: true);
        await cove.InSiteAsync("head-office", async db =>
        {
            db.Add(new StoredFile { Id = Guid.ParseExact(run.StagedObjectRef, "N"), Area = StoredFile.Staged, CreatedAt = DateTimeOffset.UtcNow });
            return await db.SaveChangesAsync();
        });
        var moved = await MoveAsync();
        Assert.Equal(0, moved.Exit);
        Assert.Contains("finished reports: 0 copied, 1 in the database already.", moved.Out, StringComparison.Ordinal);
        Assert.Contains("uploads waiting to be read: 1 copied, 0 in the database already.", moved.Out, StringComparison.Ordinal);
        Assert.Contains("1 file(s) in the folder belong to no record", moved.Out, StringComparison.Ordinal);
        var rows = await RowsAsync();
        Assert.Equal(0, (await MoveAsync()).Exit);
        Assert.Equal(rows, await RowsAsync());
        Assert.Equal(source, Sources());
        // It names no file and shows no key.
        foreach (var said in new[] { incomplete.Out, incomplete.Error, moved.Out, moved.Error })
        {
            Assert.DoesNotContain(run.StagedObjectRef, said, StringComparison.Ordinal);
            foreach (var key in Directory.EnumerateFiles(Keys, "*.xml")) Assert.DoesNotContain(Path.GetFileNameWithoutExtension(key), said, StringComparison.Ordinal);
        }

        // The switch, with both folders gone.
        await host.DisposeAsync();
        Directory.Move(_dir, _dir + "-gone");
        try
        {
            cove.Change("Cove__EvidenceStore__Kind", "Database");
            cove.Change("Cove__Identity__SessionKeyRing", "Database");
            worker = () => cove.Options;
            host = cove.StartHost();
            Assert.Equal("kept", host.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("test.move").Unprotect(secret));
            var ana = await cove.SignInAsync(analyst, host: host);
            Assert.Equal(report.GetProperty("sha256").GetString(), await DownloadedAsync(ana, report));
            await using (var scope = host.Services.CreateAsyncScope())
            {
                scope.ServiceProvider.GetRequiredService<SiteContext>().Set(site, "test", "user");
                var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
                var commit = await scope.ServiceProvider.GetRequiredService<ImportIntake>().CommitPreviewAsync(await db.ImportRuns.SingleAsync(r => r.Id == run.Id), null, default);
                for (var i = 0; i < 240 && commit.Status is not ("succeeded" or "failed"); i++) { await Task.Delay(250); await db.Entry(commit).ReloadAsync(); }
                Assert.Equal("succeeded", commit.Status);
            }
            // Without the folders the command says that they are not there.
            Assert.Equal(78, (await MoveAsync()).Exit);
        }
        finally { Directory.Move(_dir + "-gone", _dir); }
    }

    [Fact]
    public async Task The_move_is_not_complete_without_a_key_in_the_folder_and_names_no_file()
    {
        // The wrong folder for the key ring, or none, while COVE still works with a folder. The database has a key of its own, from an earlier try.
        await using var cove = await Installation.StartAsync(fx);
        Assert.True(await cove.InSiteAsync(null, db => db.ProtectionKeys.AnyAsync()));
        Task<(int Exit, string Out, string Error)> RunAsync(CoveOptions options) => Installation.CommandAsync(() => FilesToDatabaseCommand.RunAsync(cove.Factory.Services, options, ["files-to-database"], default));
        Directory.CreateDirectory(Path.Combine(_dir, "empty"));
        foreach (var folder in new[] { Path.Combine(_dir, "empty"), null })
        {
            var empty = await RunAsync(new CoveOptions { Identity = { SessionKeyRingPath = folder }, EvidenceStore = { DirectoryPath = _dir } });
            Assert.Equal(65, empty.Exit);
            Assert.Contains("two-step sign-in cannot be read", empty.Error, StringComparison.Ordinal);
        }
        Assert.Equal(0, (await RunAsync(new CoveOptions { Identity = { SessionKeyRing = "Database", SessionKeyRingPath = Path.Combine(_dir, "empty") }, EvidenceStore = { DirectoryPath = _dir } })).Exit);
        // What cannot be read is named by its kind, never by its path: a key's file name is its ID.
        Directory.CreateDirectory(Path.Combine(_dir, "broken"));
        File.CreateSymbolicLink(Path.Combine(_dir, "broken", "key-0f0f.xml"), Path.Combine(_dir, "nowhere"));
        var unreadable = await RunAsync(new CoveOptions { Identity = { SessionKeyRingPath = Path.Combine(_dir, "broken") }, EvidenceStore = { DirectoryPath = _dir } });
        Assert.Equal(1, unreadable.Exit);
        Assert.Contains("the folder of the key ring", unreadable.Error, StringComparison.Ordinal);
        Assert.DoesNotContain(_dir, unreadable.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_move_is_refused_when_there_is_nothing_to_move_from()
    {
        async Task<(int Exit, string Out, string Error)> RunAsync(CoveOptions options, params string[] more)
        {
            options.Database = fx.Options.Database;
            return await Installation.CommandAsync(() => FilesToDatabaseCommand.RunAsync(fx.Factory.Services, options, ["files-to-database", .. more], default));
        }
        Assert.Equal(64, (await RunAsync(new CoveOptions { EvidenceStore = { DirectoryPath = _dir } }, "--force")).Exit);
        Assert.Equal(78, (await RunAsync(new CoveOptions { EvidenceStore = { Kind = "S3", DirectoryPath = _dir } })).Exit);
        Assert.Equal(78, (await RunAsync(new CoveOptions { EvidenceStore = { Kind = "Database" } })).Exit);
        Assert.Contains("SessionKeyRingPath does not exist", (await RunAsync(new CoveOptions { EvidenceStore = { DirectoryPath = _dir }, Identity = { SessionKeyRingPath = Keys } })).Error, StringComparison.Ordinal);
    }

    private async Task SqlAsync(string sql)
    {
        await using var conn = new NpgsqlConnection(fx.AdminConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync();
    }

    private sealed class Pair(ServiceProvider one, ServiceProvider two) : IAsyncDisposable
    {
        public void Deconstruct(out ServiceProvider first, out ServiceProvider second) => (first, second) = (one, two);
        public async ValueTask DisposeAsync() { await one.DisposeAsync(); await two.DisposeAsync(); }
    }

    /// <summary>Gives its bytes in small, uneven parts, as a network does, and can break off.</summary>
    private sealed class Dribble(byte[] bytes, int breaksAt = int.MaxValue, (int At, Func<Task> Do)? meanwhile = null) : MemoryStream(bytes, writable: false)
    {
        private bool _done;
        public override int Read(Span<byte> buffer) => Position >= breaksAt ? throw new EndOfStreamException() : base.Read(buffer[..Math.Min(buffer.Length, 65_521)]);
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (meanwhile is { } other && !_done && Position >= other.At) { _done = true; await other.Do(); }
            return Read(buffer.Span);
        }
    }

    /// <summary>As many bytes as asked for, made while they are read.</summary>
    private sealed class Pattern(long size) : MemoryStream
    {
        private long _at;
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var count = (int)Math.Min(Math.Min(buffer.Length, 65_536), size - _at);
            for (var i = 0; i < count; i++) buffer.Span[i] = (byte)((_at + i) * 2_654_435_761 >> 13);
            _at += count;
            return new(count);
        }
    }
}
