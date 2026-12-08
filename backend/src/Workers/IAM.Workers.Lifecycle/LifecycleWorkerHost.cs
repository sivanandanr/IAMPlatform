using IAM.BuildingBlocks.Messaging.RabbitMq;
using IAM.BuildingBlocks.Observability;
using IAM.BuildingBlocks.Persistence;
using IAM.BuildingBlocks.Security;
using IAM.Modules.Audit.Infrastructure;
using IAM.Modules.Catalog.Infrastructure;
using IAM.Modules.Identity.Infrastructure;
using IAM.Modules.Lifecycle.Contracts;
using IAM.Modules.Lifecycle.Infrastructure;
using IAM.Modules.Lifecycle.Infrastructure.HrEvents;
using IAM.Modules.Lifecycle.Infrastructure.Persistence;
using IAM.Modules.Lifecycle.Infrastructure.Plans;
using IAM.Modules.Policy.Infrastructure;
using IAM.Persistence.PostgreSql;
using IAM.Persistence.SqlServer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace IAM.Workers.Lifecycle;

/// <summary>
/// Builds the HR sync worker (DL-111): one database provider (<c>IAM_DB_PROVIDER</c>), the <c>lifecycle</c> and <c>identity</c>
/// connection strings (each module's own login), the mock HR source (<c>Lifecycle:MockHr</c>), the pass settings
/// (<c>Lifecycle:HrSync</c>), the broker (<c>Messaging:RabbitMq</c>, the lifecycle module's own broker user) and the relay settings
/// (<c>Lifecycle:Outbox</c>), all checked before it runs. It writes as the fixed system actor <c>system:hr-sync</c>, and every
/// permission check says no. The only source is the mock: never production-ready (rule 10).
/// </summary>
public static class LifecycleWorkerHost
{
    public const string Actor = "system:hr-sync";

    public const string OutboxSection = "Lifecycle:Outbox";

    public const string ConsumerSection = "Lifecycle:Consumer";

    public static IHost Build(string[] args, IEnumerable<KeyValuePair<string, string?>>? settings = null)
    {
        var builder = Host.CreateApplicationBuilder(args);
        if (settings is not null)
        {
            builder.Configuration.AddInMemoryCollection(settings);
        }

        // DL-123: once every setting is in (DL-123(k)), traces and metrics to an allowed collector when configured; the trace id never comes from a caller or leaves the host.
        builder.Services.AddIamTelemetry(builder.Configuration, "iam-worker-lifecycle");

        var configuration = builder.Configuration;
        var services = builder.Services;
        var provider = DatabaseProviderSetting.Parse(configuration[DatabaseProviderSetting.Key]);
        services.AddSingleton<IIamDatabaseProvider>(provider switch
        {
            DatabaseProvider.SqlServer => new SqlServerDatabaseProvider(),
            DatabaseProvider.PostgreSql => new PostgreSqlDatabaseProvider(),
            _ => throw new InvalidOperationException("Unsupported database provider."),
        });
        services.AddSingleton<IIamConnectionStrings>(new ConfigurationConnectionStrings(configuration));
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IAuditActorAccessor>(new SystemActor(Actor));
        services.TryAddSingleton<IPermissionEvaluator, NoPermissions>();

        // Each module with its own login: the HR event log (lifecycle) and the people (identity, through its contract only).
        services.AddAuditInfrastructure(configuration);
        services.AddIdentityInfrastructure();
        services.AddLifecycleInfrastructure();

        // DL-113 (M1): the HR hash keys from the worker's secret configuration; the worker doesn't start without a valid active key.
        services.AddSingleton(HrHashKeyring.From(configuration));
        var mock = configuration.GetSection(MockHrSettings.Section);
        var sync = configuration.GetSection(HrSyncSettings.Section);
        services.AddMockHrSync(
            MockHrSettings.Create(mock["Source"], mock["Path"]),
            HrSyncSettings.Create(sync.GetValue<int?>("IntervalSeconds"), sync.GetValue<int?>("BatchSize")));
        services.AddHostedService<HrSyncWorker>();

        // DL-114: the joiner plan, from lifecycle.joiner.recorded through the inbox. The Policy module classifies the grants, reading
        // published policies (policy login) and entitlements (catalog login) through their contracts only.
        services.AddCatalogInfrastructure();
        services.AddPolicyInfrastructure();
        services.AddSingleton(JoinerPlanSettings.Create(configuration.GetSection(JoinerPlanSettings.Section).GetValue<int?>("LeadTimeDays")));
        services.AddSingleton(ConsumerSettings.From(configuration, ConsumerSection));
        services.AddHostedService<RabbitMqConsumer<JoinerPlanner>>();

        services.AddSingleton(RabbitMqSettings.From(configuration));
        services.AddSingleton(OutboxRelaySettings.From(configuration, OutboxSection));
        services.AddSingleton<IMessagePublisher>(sp => new RabbitMqPublisher(sp.GetRequiredService<RabbitMqSettings>(), LifecycleEvents.Source));
        services.AddSingleton<OutboxRelay<LifecycleDbContext>>();
        services.AddHostedService<OutboxRelayWorker<LifecycleDbContext>>();

        var host = builder.Build();

        // Every schema the worker uses must have its own connection string, or it doesn't start (ADR-0017).
        var connectionStrings = host.Services.GetRequiredService<IIamConnectionStrings>();
        foreach (var schema in host.Services.GetService<IamPersistenceRegistry>()?.Schemas ?? [])
        {
            connectionStrings.ForSchema(schema);
        }

        return host;
    }

    private sealed class ConfigurationConnectionStrings(IConfiguration configuration) : IIamConnectionStrings
    {
        public string ForSchema(string schema)
        {
            var value = configuration.GetConnectionString(schema);
            return string.IsNullOrWhiteSpace(value)
                ? throw new InvalidOperationException(
                    $"ConnectionStrings:{schema} is not configured. Each module schema needs its own least-privilege login (ADR-0017).")
                : value;
        }
    }

    private sealed class SystemActor(string actor) : IAuditActorAccessor
    {
        public string? CurrentActor => actor;
    }

    /// <summary>The worker acts for nobody: every permission check fails closed.</summary>
    private sealed class NoPermissions : IPermissionEvaluator
    {
        public Task<bool> CanAsync(string subject, string action, CancellationToken cancellationToken) => Task.FromResult(false);
    }
}
