using Microsoft.Extensions.Hosting;

namespace IAM.Workers.Lifecycle;

/// <summary>
/// DL-111: the HR sync worker. No HTTP surface. An explicit entry point rather than top-level statements, so its type doesn't clash
/// with other hosts' <c>Program</c> in test projects.
/// </summary>
internal static class WorkerEntryPoint
{
    public static async Task Main(string[] args)
    {
        using var host = LifecycleWorkerHost.Build(args);
        await host.RunAsync().ConfigureAwait(false);
    }
}
