using Cove.Data;
using Cove.Reporting;
using Microsoft.EntityFrameworkCore;

namespace Cove.Worker;

/// <summary>
/// One-shot command <c>run-report --site CODE --report rpt-000123</c>: generates one report job that is already queued, then exits.
/// No hosted service is started, so nothing is taken from the queue or scheduled. It lets an operator
/// check a restored database before a worker runs. When a worker takes the job up later it finds a finished job and does nothing.
/// </summary>
public static class RunReportCommand
{
    public const string Name = "run-report";

    public static async Task<int> RunAsync(IServiceProvider services, string[] args, CancellationToken ct)
    {
        string? Value(string option) => args.SkipWhile(a => a != option).Skip(1).FirstOrDefault();
        var (code, reportId) = (Value("--site"), Value("--report"));
        if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(reportId))
        {
            Console.Error.WriteLine("usage: run-report --site <site code> --report <rpt-number>");
            return 64;
        }
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
        var site = await db.Sites.AsNoTracking().FirstOrDefaultAsync(s => s.Code == code, ct);
        if (site is null)
        {
            Console.Error.WriteLine("run-report: the site does not exist.");
            return 66;
        }
        var context = scope.ServiceProvider.GetRequiredService<SiteContext>();
        context.Set(site.Id, "worker:report", "system");
        var requests = new ReportRequests(db, context, scope.ServiceProvider.GetRequiredService<TimeProvider>());
        if (await requests.FindAsync(reportId, ct) is not { } job)
        {
            Console.Error.WriteLine("run-report: the report does not exist in this site.");
            return 66;
        }
        await scope.ServiceProvider.GetRequiredService<ReportJobProcessor>().ProcessAsync(job.Id, ct);
        db.ChangeTracker.Clear();
        job = (await requests.FindAsync(reportId, ct))!;
        Console.WriteLine($"run-report: {job.PublicId} {job.Status} {job.Sha256 ?? job.FailureCode}");
        return job.Status == ReportStatus.Succeeded ? 0 : 1;
    }
}
