using Cove.Data.Telemetry;
using Cove.Domain.Configuration;
using Cove.Reporting;

namespace Cove.Worker;

/// <summary>Works on report jobs. A finished report is never made again.</summary>
public sealed class ReportConsumer(IServiceScopeFactory scopes, JobQueue queue, CoveOptions options, TimeProvider clock, CoveMetrics metrics, SiteCodes codes, ILogger<ReportConsumer> log)
    : QueueConsumer<ReportMessage>(ConsumerName, ReportTopics.Run, scopes, queue, options, clock, metrics, codes, log)
{
    public const string ConsumerName = "report";

    protected override Guid WorkId(ReportMessage message) => message.ReportJobId;

    protected override Task WorkAsync(IServiceProvider services, Guid reportJobId, CancellationToken ct) => services.GetRequiredService<ReportJobProcessor>().ProcessAsync(reportJobId, ct);

    protected override Task IsolateAsync(IServiceProvider services, Guid reportJobId, CancellationToken ct) => services.GetRequiredService<ReportJobProcessor>().FailAsync(reportJobId, "delivery_exhausted", ct);
}
