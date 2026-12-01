using IAM.BuildingBlocks.Persistence;
using IAM.Modules.Audit.Contracts;
using IAM.Modules.Lifecycle.Application.HrEvents;
using IAM.Modules.Lifecycle.Infrastructure.HrEvents;
using IAM.Modules.Lifecycle.Infrastructure.Persistence;
using IAM.Modules.Lifecycle.Infrastructure.Plans;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace IAM.Modules.Lifecycle.Infrastructure;

/// <summary>
/// Registers the HR event log (DL-111). The host then needs <c>ConnectionStrings:lifecycle</c> and an <c>IPersonRegistry</c> from
/// Identity; <see cref="AddMockHrSync"/> adds the mock source and the sync pass.
/// </summary>
public static class LifecycleInfrastructure
{
    public static IServiceCollection AddLifecycleInfrastructure(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddIamDbContext<LifecycleDbContext>(LifecycleDbContext.SchemaName);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddScoped<IHrEventProcessor, HrEventProcessor>();
        services.TryAddScoped<JoinerPlanner>();
        services.TryAddScoped<IAM.Modules.Lifecycle.Contracts.IJoinerPlanItems, JoinerPlanItems>();
        foreach (var action in HrEventAuditActions.All.Concat(JoinerPlanAuditActions.All))
        {
            services.AddSingleton(new AuditActionRegistration(action));
        }

        return services;
    }

    /// <summary>The mock HR source (not production-ready, rule 10) and the sync pass over it.</summary>
    public static IServiceCollection AddMockHrSync(this IServiceCollection services, MockHrSettings source, HrSyncSettings sync)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton(source);
        services.AddSingleton(sync);
        services.AddSingleton<IHrSource, MockHrSource>();
        services.AddSingleton<HrSync>();
        return services;
    }
}
