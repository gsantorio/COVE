using Cove.Data;
using Cove.Data.Pipeline;
using Microsoft.EntityFrameworkCore;

namespace Cove.Api.Hosting;

/// <summary><c>requeue</c>: puts jobs that were set aside after their last attempt back in the queue. Every one is audited.</summary>
public static class RequeueCommand
{
    private const string Usage = """
        usage: requeue --site CODE (--id ID | --queue import|report)
          --site   the site's short code
          --id     one job: the import or report number (imp-000042, rpt-000042), or the job's ID from the log
          --queue  every job of this queue in the site that was set aside
        """;

    public static async Task<int> RunAsync(IServiceProvider services, string[] args, CancellationToken ct)
    {
        string? Value(string option) => args.SkipWhile(a => a != option).Skip(1).FirstOrDefault()?.Trim();
        var (code, id, queue) = (Value("--site"), Value("--id"), Value("--queue"));
        if (string.IsNullOrEmpty(code) || string.IsNullOrEmpty(id) == string.IsNullOrEmpty(queue) || queue is not (null or "import" or "report"))
        {
            Console.Error.WriteLine(Usage);
            return 64; // EX_USAGE
        }
        await using var scope = services.CreateAsyncScope();
        var site = await scope.ServiceProvider.GetRequiredService<CoveDbContext>().Sites.AsNoTracking().FirstOrDefaultAsync(s => s.Code == code, ct);
        if (site is null)
        {
            Console.Error.WriteLine("requeue: the site does not exist.");
            return 66;
        }
        scope.ServiceProvider.GetRequiredService<SiteContext>().Set(site.Id, "command:requeue", "system");
        var topic = queue switch { "import" => Topics.ImportRun, "report" => JobRequeue.ReportTopic, _ => null };
        var jobs = await scope.ServiceProvider.GetRequiredService<JobRequeue>().RunAsync(id, topic, ct);
        foreach (var job in jobs) Console.WriteLine(job.Refusal is null ? $"requeue: {job.Work} is back in the queue." : $"requeue: {job.Work} stays set aside: {job.Refusal}.");
        if (jobs.Count == 0) Console.Error.WriteLine("requeue: no such job was set aside in this site.");
        return jobs.Count > 0 && jobs.All(j => j.Refusal is null) ? 0 : 1;
    }
}
