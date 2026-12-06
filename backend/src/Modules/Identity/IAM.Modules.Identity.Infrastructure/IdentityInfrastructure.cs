using IAM.BuildingBlocks.Persistence;
using IAM.Modules.Audit.Contracts;
using IAM.Modules.Identity.Application.Attributes;
using IAM.Modules.Identity.Contracts;
using IAM.Modules.Identity.Infrastructure.Attributes;
using IAM.Modules.Identity.Infrastructure.People;
using IAM.Modules.Identity.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace IAM.Modules.Identity.Infrastructure;

public static class IdentityInfrastructure
{
    public static IServiceCollection AddIdentityInfrastructure(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddIamDbContext<IdentityDbContext>(IdentityDbContext.SchemaName);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddScoped<IAttributeCatalog, AttributeCatalogReader>();
        services.TryAddScoped<IAttributeCatalogAdministration, AttributeCatalogAdministrationService>();
        foreach (var action in AttributeAuditActions.All)
        {
            services.AddSingleton(new AuditActionRegistration(action));
        }

        // People from the HR source (DL-111): recorded only through this contract, read through the directory.
        services.TryAddScoped<PersonRegistry>();
        services.TryAddScoped<IPersonRegistry>(sp => sp.GetRequiredService<PersonRegistry>());
        services.TryAddScoped<IPersonDirectory>(sp => sp.GetRequiredService<PersonRegistry>());
        services.TryAddScoped<IAM.Modules.Identity.Application.People.IPersonAnonymisationAdministration, PersonAnonymisationService>();

        // People linked to sign-in ids by a second person (DL-116): requests for a linked sign-in id read the person's current HR values.
        services.TryAddScoped<IAM.Modules.Identity.Application.People.IPersonLinkAdministration, PersonLinkService>();
        services.TryAddScoped<IPersonLinks, PersonLinks>();
        services.TryAddScoped<IPersonLinkIntegrity, PersonLinkIntegrityCheck>();
        services.TryAddSingleton(IAM.Modules.Identity.Application.People.PersonLinkEvidenceSettings.None);
        services.TryAddScoped<IPersonAttributeSource, LinkedPersonAttributeSource>();
        foreach (var action in PersonAuditActions.All.Concat(PersonAnonymisationAuditActions.All).Concat(PersonLinkAuditActions.All))
        {
            services.AddSingleton(new AuditActionRegistration(action));
        }

        return services;
    }
}
