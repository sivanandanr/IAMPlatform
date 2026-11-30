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
        services.TryAddScoped<IApprovalMatrixAdministration, ApprovalMatrixService>();
        services.TryAddScoped<IApprovalMatrix, ApprovalMatrixSelector>();
        services.TryAddScoped<BirthrightCompiler>();
        services.TryAddScoped<BirthrightChecks>();
        services.TryAddScoped<IBirthrightPolicyAdministration, BirthrightPolicyService>();
        services.TryAddScoped<IBirthrightPolicies, BirthrightPolicyDirectory>();
        services.TryAddScoped<BirthrightEvaluator>();
        services.TryAddScoped<IBirthrightEvaluator>(sp => sp.GetRequiredService<BirthrightEvaluator>());
        services.TryAddScoped<IBirthrightPreview, BirthrightPreviewService>();
        services.TryAddScoped<ISodRuleAdministration, SodRuleService>();
        services.TryAddScoped<ISodRules, SodRuleDirectory>();
        foreach (var action in MatrixAuditActions.All.Concat(PolicyChangeAuditActions.All).Append(BirthrightPreviewService.PreviewedAction))
        {
            services.AddSingleton(new AuditActionRegistration(action));
        }

        return services;
    }
}
