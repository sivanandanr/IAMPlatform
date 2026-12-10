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

        // People linked to sign-in ids by a second person (DL-116): requests for a linked sign-in id read the person's current HR values.
        services.TryAddScoped<IPersonLinks, PersonLinks>();
        services.TryAddSingleton(IAM.Modules.Identity.Application.People.PersonLinkEvidenceSettings.None);
        services.TryAddScoped<IPersonAttributeSource, LinkedPersonAttributeSource>();
        foreach (var action in PersonAuditActions.All.Concat(PersonAnonymisationAuditActions.All).Concat(PersonLinkAuditActions.All))
        {
            services.AddSingleton(new AuditActionRegistration(action));
        }

        return services;
    }

    /// <summary>
    /// The administration services the API offers (DL-128): anonymisation (DL-113), proposing and deciding links (DL-116) and the
    /// link integrity check. Workers don't register these, so they don't need what these need, such as the audit trail.
    /// The host also calls <c>AddAuditTrail</c>.
    /// </summary>
    public static IServiceCollection AddIdentityAdministration(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddIdentityInfrastructure();
        services.TryAddScoped<IAM.Modules.Identity.Application.People.IPersonAnonymisationAdministration, PersonAnonymisationService>();
        services.TryAddScoped<IAM.Modules.Identity.Application.People.IPersonLinkAdministration, PersonLinkService>();
        return services.AddPersonLinkIntegrity();
    }

    /// <summary>
    /// The check that a person's link agrees with its audit records (DL-120), for modules that act on a link (requests,
    /// provisioning). It reads the audit trail: the host also calls <c>AddAuditTrail</c>, with the audit reader login.
    /// </summary>
    public static IServiceCollection AddPersonLinkIntegrity(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddScoped<IPersonLinkIntegrity, PersonLinkIntegrityCheck>();
        return services;
    }
}
