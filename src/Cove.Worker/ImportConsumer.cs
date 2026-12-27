using Cove.Data.Pipeline;
using Cove.Data.Telemetry;
using Cove.Domain.Configuration;

namespace Cove.Worker;

/// <summary>Works on import jobs. The import itself is idempotent.</summary>
public sealed class ImportConsumer(IServiceScopeFactory scopes, JobQueue queue, CoveOptions options, TimeProvider clock, CoveMetrics metrics, SiteCodes codes, ILogger<ImportConsumer> log)
    : QueueConsumer<ImportMessage>(ConsumerName, Topics.ImportRun, scopes, queue, options, clock, metrics, codes, log)
{
    public const string ConsumerName = "import";

    protected override Guid WorkId(ImportMessage message) => message.ImportRunId;

    protected override Task WorkAsync(IServiceProvider services, Guid importRunId, CancellationToken ct) => services.GetRequiredService<ImportProcessor>().ProcessAsync(importRunId, ct);

    protected override Task IsolateAsync(IServiceProvider services, Guid importRunId, CancellationToken ct) => services.GetRequiredService<ImportProcessor>().SetAsideAsync(importRunId, ct);
}
