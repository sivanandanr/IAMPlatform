using IAM.Workers.Lifecycle;
using IAM.Workers.Notification;
using IAM.Workers.Provisioning;
using IAM.Workers.Request;
using IAM.Workers.Workflow;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OpenTelemetry.Trace;
using Shouldly;

namespace IAM.Persistence.Tests;

/// <summary>
/// DL-123(k): every worker reads its telemetry settings after all its settings are in, so a collector set the way a test or a deployment
/// sets it is checked (and refused when not allowed) before anything else starts. No database or broker needed.
/// </summary>
public sealed class WorkerTelemetryTests
{
    public static TheoryData<string> Workers => ["lifecycle", "notification", "provisioning", "request", "workflow"];

    [Theory]
    [MemberData(nameof(Workers))]
    public void AWorkerRefusesACollectorThatIsNotAllowed(string worker)
    {
        var refused = Should.Throw<InvalidOperationException>(() => Build(worker, [new("Telemetry:OtlpEndpoint", "http://collector.example:4317")]));
        refused.Message.ShouldContain("AllowedHosts");
        refused.Message.ShouldNotContain("collector.example");
    }

    [Fact]
    public void AWorkerExportsOnlyWhenACollectorIsSet()
    {
        using (var off = NotificationWorkerHost.Build([], NotificationWorkerHostTests.Complete))
        {
            off.Services.GetService<TracerProvider>().ShouldBeNull();
        }

        using var on = NotificationWorkerHost.Build([], [.. NotificationWorkerHostTests.Complete, new("Telemetry:OtlpEndpoint", "http://127.0.0.1:9")]);
        on.Services.GetService<TracerProvider>().ShouldNotBeNull();
    }

    private static IHost Build(string worker, KeyValuePair<string, string?>[] settings) => worker switch
    {
        "lifecycle" => LifecycleWorkerHost.Build([], settings),
        "notification" => NotificationWorkerHost.Build([], settings),
        "provisioning" => ProvisioningWorkerHost.Build([], settings),
        "request" => RequestWorkerHost.Build([], settings),
        _ => WorkflowWorkerHost.Build([], settings),
    };
}
