using Cove.Connectors.Relay;
using Cove.Connectors;
using Cove.Data;
using Cove.Data.Telemetry;
using Cove.Domain.Configuration;
using Cove.Reporting;
using Cove.Worker;

var builder = Host.CreateApplicationBuilder(args);
builder.Configuration.AddEnvironmentVariables();
builder.Logging.UseCoveJson("cove-worker"); // G4 logs: JSON lines, redacted
var options = builder.Configuration.GetSection(CoveOptions.Section).Get<CoveOptions>() ?? new CoveOptions();
var errors = CoveOptionsValidator.Validate(options);
if (errors.Count > 0)
{
    Console.Error.WriteLine("COVE configuration is invalid:");
    foreach (var e in errors) Console.Error.WriteLine("  - " + e);
    return 78;
}

if (await Cove.Data.Security.ServiceLogin.RefusalAsync(options.Database, CancellationToken.None) is { } unsafeLogin)
{
    Console.Error.WriteLine(unsafeLogin);
    return 78;
}

builder.Services.AddCoveConnectors().AddCoveRelayConnector();
builder.Services.AddCoveData(options);
if (args.FirstOrDefault() == RunReportCommand.Name)
{
    // The worker roles are not registered: this process does one thing and takes no job from the queue.
    builder.Services.AddCoveReporting();
    using var once = builder.Build();
    await once.Services.GetRequiredService<MainDatabase>().LookAsync(CancellationToken.None);
    return await RunReportCommand.RunAsync(once.Services, args, CancellationToken.None);
}
builder.Services.AddCoveWorker(options);
builder.Services.AddCoveMonitoring(builder.Configuration); // G4 metrics and probes on their own port
var host = builder.Build();
await host.Services.GetRequiredService<MainDatabase>().LookAsync(CancellationToken.None);
host.Run();
return 0;

// The ASP.NET Core generator would otherwise make this class public and clash with the API's in the integration tests.
internal partial class Program;
