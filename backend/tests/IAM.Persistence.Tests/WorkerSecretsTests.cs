using IAM.BuildingBlocks.Messaging.RabbitMq;
using IAM.BuildingBlocks.Persistence;
using IAM.TestSupport;
using IAM.Workers.Lifecycle;
using IAM.Workers.Notification;
using IAM.Workers.Provisioning;
using IAM.Workers.Request;
using IAM.Workers.Workflow;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Shouldly;

namespace IAM.Persistence.Tests;

/// <summary>
/// DL-124: outside Development every worker takes its secrets only from its secret files, and joins a login's password to its
/// connection string with the driver's builder. No database or broker needed.
/// </summary>
public sealed class WorkerSecretsTests
{
    private const string Value = "from-the-command-line-never-echoed";

    public static TheoryData<string> Workers => ["lifecycle", "notification", "provisioning", "request", "workflow"];

    [Theory]
    [MemberData(nameof(Workers))]
    public void AWorkerRefusesASecretFromTheCommandLine(string worker)
    {
        var refused = Should.Throw<InvalidOperationException>(() => Build(worker, [$"--DatabasePasswords:audit={Value}"], []));
        refused.Message.ShouldContain("command line");
        refused.Message.ShouldNotContain(Value);
    }

    [Fact]
    public void AWorkerRefusesAConnectionStringCarryingAPasswordFromTheCommandLine()
    {
        var refused = Should.Throw<InvalidOperationException>(() =>
            NotificationWorkerHost.Build([$"--ConnectionStrings:notification=Host=db;Database=iam;Username=u;Password={Value}"], []));
        refused.Message.ShouldContain("DatabasePasswords__notification");
        refused.Message.ShouldNotContain(Value);
    }

    [Fact]
    public void AWorkerStartsFromItsSecretFilesWithThePasswordJoinedByTheDriver()
    {
        using var secrets = new TestSecretFiles()
            .Add("Messaging:RabbitMq:Password", "broker-pass")
            .Add("DatabasePasswords:notification", "db;pass");
        KeyValuePair<string, string?>[] settings =
        [
            .. NotificationWorkerHostTests.Complete.Where(s => s.Key is not ("Messaging:RabbitMq:Password" or "ConnectionStrings:notification")),
            new("ConnectionStrings:notification", "Host=localhost;Database=iam;Username=u"),
            new("Secrets:Directory", secrets.Directory),
        ];

        using var host = NotificationWorkerHost.Build([], settings);

        host.Services.GetRequiredService<RabbitMqSettings>().Password.ShouldBe("broker-pass");
        var joined = new System.Data.Common.DbConnectionStringBuilder { ConnectionString = host.Services.GetRequiredService<IIamConnectionStrings>().ForSchema("notification") };
        joined["password"].ShouldBe("db;pass");
    }

    private static IHost Build(string worker, string[] args, KeyValuePair<string, string?>[] settings) => worker switch
    {
        "lifecycle" => LifecycleWorkerHost.Build(args, settings),
        "notification" => NotificationWorkerHost.Build(args, settings),
        "provisioning" => ProvisioningWorkerHost.Build(args, settings),
        "request" => RequestWorkerHost.Build(args, settings),
        _ => WorkflowWorkerHost.Build(args, settings),
    };
}
