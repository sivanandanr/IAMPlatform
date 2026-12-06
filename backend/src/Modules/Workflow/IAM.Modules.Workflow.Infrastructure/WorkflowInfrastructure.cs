using IAM.BuildingBlocks.Persistence;
using IAM.Modules.Audit.Contracts;
using IAM.Modules.Workflow.Application.Approvals;
using IAM.Modules.Workflow.Application.Approvers;
using IAM.Modules.Workflow.Contracts;
using IAM.Modules.Workflow.Infrastructure.Approvals;
using IAM.Modules.Workflow.Infrastructure.Approvers;
using IAM.Modules.Workflow.Infrastructure.Persistence;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace IAM.Modules.Workflow.Infrastructure;

/// <summary>
/// Registers durable approval workflows (DL-072), approver resolution (DL-069) and the escalation gate (DL-070). Called by
/// <c>WorkflowModule</c> in the API and by the workflow worker (DL-074); either needs <c>ConnectionStrings:workflow</c>, the
/// Catalog and Organization infrastructure for resolution, and Identity's person links (<c>IPersonLinks</c>, DL-122).
/// </summary>
public static class WorkflowInfrastructure
{
    /// <summary>The configured fallback workgroup's key (DL-068c); <c>iam_managers</c> when not set.</summary>
    public const string FallbackWorkgroupSetting = "Workflow:FallbackWorkgroup";

    public static IServiceCollection AddWorkflowInfrastructure(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddIamDbContext<WorkflowDbContext>(WorkflowDbContext.SchemaName);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(sp => new ApproverResolutionSettings(sp.GetRequiredService<IConfiguration>()[FallbackWorkgroupSetting]));
        services.TryAddScoped<IApproverResolver, ApproverResolver>();
        services.TryAddScoped<IApprovalEscalation, ApprovalEscalationService>();
        services.TryAddScoped<SamePersonRule>();
        services.TryAddScoped<ApprovalWorkflowService>();
        services.TryAddScoped<IApprovalWorkflow>(sp => sp.GetRequiredService<ApprovalWorkflowService>());
        services.TryAddScoped<IApprovalStageChecks, ApprovalStageChecks>();
        services.TryAddScoped<IDueApprovals, DueApprovals>();
        foreach (var action in WorkflowAuditActions.All)
        {
            services.AddSingleton(new AuditActionRegistration(action));
        }

        return services;
    }

    /// <summary>
    /// Registers only the R-037 integrity check (DL-093), for a host that acts on approvals without running them: it needs
    /// <c>ConnectionStrings:workflow</c> to read the log, the audit trail (<c>AddAuditTrail</c>, the audit login) and Identity's person
    /// links (<c>IPersonLinks</c>, the identity login, DL-122).
    /// </summary>
    public static IServiceCollection AddApprovalIntegrity(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddIamDbContext<WorkflowDbContext>(WorkflowDbContext.SchemaName);
        services.TryAddScoped<SamePersonRule>();
        services.TryAddScoped<IApprovalIntegrity, ApprovalIntegrityCheck>();
        return services;
    }
}
