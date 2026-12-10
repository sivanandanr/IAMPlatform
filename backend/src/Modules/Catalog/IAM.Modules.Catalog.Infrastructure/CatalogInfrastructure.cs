using IAM.BuildingBlocks.Persistence;
using IAM.Modules.Audit.Contracts;
using IAM.Modules.Catalog.Application.Applications;
using IAM.Modules.Catalog.Application.Entitlements;
using IAM.Modules.Catalog.Contracts;
using IAM.Modules.Catalog.Infrastructure.Applications;
using IAM.Modules.Catalog.Infrastructure.Entitlements;
using IAM.Modules.Catalog.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace IAM.Modules.Catalog.Infrastructure;

/// <summary>Registers the application catalog (DL-066). Called by <c>CatalogModule</c>; the host then needs <c>ConnectionStrings:catalog</c>.</summary>
public static class CatalogInfrastructure
{
    public static IServiceCollection AddCatalogInfrastructure(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddIamDbContext<CatalogDbContext>(CatalogDbContext.SchemaName);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddScoped<IApplicationApproverDirectory, ApplicationApproverDirectory>();
        services.TryAddScoped<IEntitlementDirectory, EntitlementDirectory>();
        foreach (var action in CatalogAuditActions.All.Concat(EntitlementAuditActions.All))
        {
            services.AddSingleton(new AuditActionRegistration(action));
        }

        return services;
    }

    /// <summary>
    /// The catalog administration the API offers (DL-128). It checks owners and role holders against the workgroup directory,
    /// so the host also registers the Organization module; workers read the catalog only and don't register these.
    /// </summary>
    public static IServiceCollection AddCatalogAdministration(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddCatalogInfrastructure();
        services.TryAddScoped<IApplicationCatalogAdministration, ApplicationCatalogAdministrationService>();
        services.TryAddScoped<IEntitlementCatalogAdministration, EntitlementCatalogAdministrationService>();
        return services;
    }
}
