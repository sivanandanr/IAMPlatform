using IAM.BuildingBlocks.Persistence;
using IAM.Modules.Audit.Contracts;
using IAM.Modules.Policy.Application.Changes;
using IAM.Modules.Policy.Application.Matrix;
using IAM.Modules.Policy.Contracts;
using IAM.Modules.Policy.Infrastructure.Birthright;
using IAM.Modules.Policy.Infrastructure.Matrix;
using IAM.Modules.Policy.Infrastructure.Persistence;
using IAM.Modules.Policy.Infrastructure.Sod;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace IAM.Modules.Policy.Infrastructure;

/// <summary>
/// Registers the approval matrix (DL-090), birthright policies and SoD rules (DL-112). Called by <c>PolicyModule</c>; the host
/// then needs <c>ConnectionStrings:policy</c>, and the Catalog, Organization and Identity contracts.
/// </summary>
public static class PolicyInfrastructure
{
    public static IServiceCollection AddPolicyInfrastructure(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddIamDbContext<PolicyDbContext>(PolicyDbContext.SchemaName);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddScoped<MatrixCompiler>();
        services.TryAddScoped<IApprovalMatrix, ApprovalMatrixSelector>();
        services.TryAddScoped<BirthrightCompiler>();
        services.TryAddScoped<IBirthrightPolicies, BirthrightPolicyDirectory>();
        services.TryAddScoped<BirthrightEvaluator>();
        services.TryAddScoped<IBirthrightEvaluator>(sp => sp.GetRequiredService<BirthrightEvaluator>());
        services.TryAddScoped<ISodRules, SodRuleDirectory>();
        foreach (var action in MatrixAuditActions.All.Concat(PolicyChangeAuditActions.All).Append(BirthrightPreviewService.PreviewedAction))
        {
            services.AddSingleton(new AuditActionRegistration(action));
        }

        return services;
    }

    /// <summary>
    /// The policy administration the API offers (DL-128): approval matrices, birthright policies and their preview, SoD rules.
    /// Their checks need the catalog and the workgroup directory, so the host also registers the Catalog and Organization
    /// modules. Workers evaluate published policy only and don't register these.
    /// </summary>
    public static IServiceCollection AddPolicyAdministration(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddPolicyInfrastructure();
        services.TryAddScoped<IApprovalMatrixAdministration, ApprovalMatrixService>();
        services.TryAddScoped<BirthrightChecks>();
        services.TryAddScoped<IBirthrightPolicyAdministration, BirthrightPolicyService>();
        services.TryAddScoped<IBirthrightPreview, BirthrightPreviewService>();
        services.TryAddScoped<ISodRuleAdministration, SodRuleService>();
        return services;
    }
}
