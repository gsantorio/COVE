using Cove.OfflineTool;

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    stop.Cancel();
};
return await Cli.RunAsync(args, Console.Out, Console.Error, stop.Token);
