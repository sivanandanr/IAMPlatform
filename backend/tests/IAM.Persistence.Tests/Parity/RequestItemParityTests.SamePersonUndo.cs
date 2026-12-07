using IAM.Connectors.Sdk;
using IAM.Modules.Provisioning.Domain.Items;
using IAM.Modules.Provisioning.Infrastructure.Items;
using IAM.Modules.Workflow.Contracts;
using IAM.Modules.Workflow.Infrastructure.Approvals;
using IAM.Workers.Provisioning;
using Shouldly;

namespace IAM.Persistence.Tests.Parity;

/// <summary>
/// DL-122(h) review fix, on both engines: an approval found to have a same-person problem while a run is under way plans nothing new,
/// but the account name it recorded still stands behind the undo, so a link approved later never leaves a half-made account behind.
/// </summary>
public sealed partial class RequestItemParityTests
{
    [Fact]
    public async Task ALinkApprovedDuringARunDoesNotStopTheUndoOfTheAccountItMade()
    {
        var (item, name, mock, group) = await PlannedNewAccountAsync();
        await using var workflow = TestSupport.CreateWorkflow(db.Provider, db.WorkflowAppConnectionString);
        await using var audit = TestSupport.CreateAudit(db.Provider, db.AuditAppConnectionString);
        var integrity = new SamePersonFrom(new ApprovalIntegrityCheck(workflow, TestAudit.Trail(audit), new SamePersonRule(PersonLinkReader())));

        // The approval reads as one person under two sign-in ids from the moment the enable is tried, which the target then refuses.
        var target = new HookedTarget(new RejectingTarget(new ConnectorTarget(mock), ProvisioningPlanner.AccountEnable), step =>
        {
            if (step.Action == ProvisioningPlanner.AccountEnable)
            {
                integrity.Now = true;
            }

            return Task.CompletedTask;
        });
        (await RunAsync(item, target, integrity: integrity)).ShouldBeTrue();
        integrity.Now.ShouldBeTrue();

        var (failed, steps) = await PlannedAsync(item);
        failed.ShouldSatisfyAllConditions(i => i.State.ShouldBe(ProvisioningState.Failed), i => i.Problem.ShouldBe("Refused"));
        steps.Where(s => s.Step > 10).ShouldNotBeEmpty("the undo still ran");
        steps.Where(s => s.Step > 10).ShouldAllBe(s => s.State == ProvisioningState.Succeeded);
        var account = (await mock.ReadAsync(new ObjectRef(ObjectTypes.Account, $"CN={name},{AccountContainer}"), Ct)).ShouldNotBeNull();
        account.Enabled.ShouldBe(false);
        account.Links.ShouldNotContain(l => string.Equals(l.Id, group, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The real check, which from <see cref="Now"/> on reports what it found as a same-person problem.</summary>
    private sealed class SamePersonFrom(IApprovalIntegrity inner) : IApprovalIntegrity
    {
        public bool Now { get; set; }

        public async Task<ApprovalIntegrityReport> CheckAsync(Guid instanceId, CancellationToken cancellationToken)
        {
            var report = await inner.CheckAsync(instanceId, cancellationToken);
            return Now && report.Status == ApprovalIntegrityStatus.Verified ? report with { Status = ApprovalIntegrityStatus.SamePerson, Problem = "SamePerson" } : report;
        }
    }
}
