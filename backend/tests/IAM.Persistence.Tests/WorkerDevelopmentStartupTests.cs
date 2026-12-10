using IAM.Connectors.ActiveDirectory.Mock;
using IAM.Connectors.Sdk;
using IAM.Tools.LocalSeed;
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
/// DL-128: in Development .NET checks every registered service when a host starts (ValidateOnBuild), so a worker that
/// registers a service whose dependencies it doesn't have can't start locally, even if it never uses that service. Each
/// worker is built here as in Development, with the connection strings the local setup gives it and its other settings, so a missing or needless registration fails here first.
/// No database or broker needed: nothing is opened while the host is built.
/// </summary>
public sealed class WorkerDevelopmentStartupTests
{
    private const string Connection = "Host=localhost;Database=iam;Username=u;Password=p";
    private static readonly string[] Development = ["--environment", "Development"];

    public static TheoryData<string> Workers => ["lifecycle", "notification", "provisioning", "request", "workflow"];

    [Theory]
    [MemberData(nameof(Workers))]
    public void EveryWorkerStartsInDevelopmentWithItsFullSettings(string worker)
    {
        using var host = Build(worker);

        host.Services.GetType().Name.ShouldNotBeNull();
    }

    /// <summary>
    /// Outside Development nothing is checked at start, so a missing dependency shows only when a service is created.
    /// The provisioning worker's runner and birthright intake re-check SoD for every item (DL-112, DL-115).
    /// </summary>
    [Fact]
    public void TheProvisioningWorkerCreatesItsRunnerAndIntakeOutsideDevelopment()
    {
        using var host = ProvisioningWorkerHost.Build([], ProvisioningSettings);
        using var scope = host.Services.CreateScope();

        scope.ServiceProvider.GetRequiredService<IAM.Modules.Provisioning.Infrastructure.Items.ProvisioningRunner>().ShouldNotBeNull();
        scope.ServiceProvider.GetRequiredService<IAM.Modules.Provisioning.Infrastructure.Items.BirthrightIntake>().ShouldNotBeNull();
    }

    /// <summary>
    /// DL-129: the worker built with the settings local setup writes holds the seed's OUs and every seed directory group,
    /// so an approved seed request (or a birthright grant) has somewhere to go. Before, the mock started empty under another base DN.
    /// </summary>
    [Fact]
    public async Task TheProvisioningWorkersMockHoldsTheSeedDirectory()
    {
        using var host = ProvisioningWorkerHost.Build(Development, ProvisioningSettings);
        var directory = host.Services.GetRequiredService<MockActiveDirectoryConnector>();

        directory.BaseDn.ShouldBe(SeedPlan.DirectoryBaseDn);
        foreach (var container in new[] { SeedPlan.AccountContainer, SeedPlan.GroupContainer })
        {
            (await directory.ReadAsync(new ObjectRef(ObjectTypes.Container, container), CancellationToken.None)).ShouldNotBeNull(container);
        }

        SeedPlan.DirectoryGroups.Count.ShouldBe(SeedPlan.Applications.Single(a => a.Key == SeedPlan.DirectoryApplication).Entitlements.Length);
        foreach (var group in SeedPlan.DirectoryGroups)
        {
            (await directory.ReadAsync(new ObjectRef(ObjectTypes.Entitlement, group), CancellationToken.None)).ShouldNotBeNull(group);
        }
    }

    /// <summary>The seed's directory application, bound to the mock exactly as local setup binds it (DL-129).</summary>
    private static readonly Guid SeedDirectoryApplication = Guid.Parse("0193f1c0-5eed-7000-8000-00000000a001");

    private static KeyValuePair<string, string?>[] ProvisioningSettings =>
    [
        .. SeedPlan.ProvisioningSettings(SeedDirectoryApplication).Select(s => new KeyValuePair<string, string?>(s.Key, s.Value)),
        .. Schemas("IAM.Workers.Provisioning"),
        .. Broker("iam-provisioning"),
        .. TestLedgerKeys.Settings,
        .. TestAudit.Settings,
    ];

    private static IHost Build(string worker) => worker switch
    {
        "lifecycle" => LifecycleWorkerHost.Build(Development,
        [
            .. Schemas("IAM.Workers.Lifecycle"),
            .. Broker("iam-lifecycle"),
            new("Lifecycle:MockHr:Source", "mock_hr"),
            new("Lifecycle:MockHr:Path", Path.Combine(Path.GetTempPath(), "iam-mock-hr.json")),
            new("Lifecycle:HrHash:ActiveKeyId", "k1"),
            new("Lifecycle:HrHash:Keys:k1", Convert.ToBase64String(Enumerable.Repeat((byte)1, 32).ToArray())),
            .. TestAudit.Settings,
        ]),
        "notification" => NotificationWorkerHost.Build(Development, [.. Schemas("IAM.Workers.Notification"), .. Broker("iam-notification")]),
        "provisioning" => ProvisioningWorkerHost.Build(Development, ProvisioningSettings),
        "request" => RequestWorkerHost.Build(Development, [.. Schemas("IAM.Workers.Request"), .. Broker("iam-request")]),
        _ => WorkflowWorkerHost.Build(Development,
        [
            .. Schemas("IAM.Workers.Workflow"),
            .. Broker("iam-workflow"),
            .. TestAudit.Settings,
        ]),
    };

    /// <summary>
    /// Exactly the connection strings the local setup gives the worker (DL-127), so a schema the setup leaves out fails here (DL-128).
    /// </summary>
    private static KeyValuePair<string, string?>[] Schemas(string host) =>
    [
        new("IAM_DB_PROVIDER", "PostgreSql"),
        .. LocalHosts.Named(host).Logins.Keys.Select(schema => new KeyValuePair<string, string?>($"ConnectionStrings:{schema}", Connection)),
    ];

    private static KeyValuePair<string, string?>[] Broker(string user) =>
    [
        new("Messaging:RabbitMq:Host", "localhost"),
        new("Messaging:RabbitMq:VirtualHost", "iam"),
        new("Messaging:RabbitMq:UserName", user),
        new("Messaging:RabbitMq:Password", "p"),
        new("Messaging:RabbitMq:UseTls", "false"),
    ];
}
