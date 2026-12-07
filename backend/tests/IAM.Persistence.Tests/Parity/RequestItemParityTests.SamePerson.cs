using IAM.BuildingBlocks.Messaging;
using IAM.Modules.Provisioning.Domain.Items;
using IAM.Modules.Request.Application.Items;
using IAM.Modules.Workflow.Contracts;
using Shouldly;

namespace IAM.Persistence.Tests.Parity;

/// <summary>
/// DL-122: nobody approves what they asked for or get under another sign-in id. Identity's real person links decide who is one HR person:
/// every approved link of a sign-in id, in force or ended.
/// </summary>
public sealed partial class RequestItemParityTests
{
    [Fact]
    public async Task AnApproverWhoIsTheBeneficiaryUnderAnotherSignInIdIsNotListed()
    {
        var world = await WorldAsync();
        var tag = Guid.NewGuid().ToString("N")[..8];
        var source = $"pilot_{tag}";
        var (_, key) = await PublishAttributeAsync(source);
        var person = await RecordJoinerAsync(source, "e-1", "00211", key, Department, Guid.NewGuid().ToString("N"));

        // The entitlement owner's sign-in id was this person's once; now the beneficiary's is.
        await LinkAsync(person, world.EntitlementOwner);
        await EndLinkAsync(await ActiveLinkAsync(world.EntitlementOwner));
        await LinkAsync(person, world.Beneficiary);

        RequestItemView item;
        await using (var scope = Service(world.Beneficiary, new FixedMatrix(Route(Stage("EntitlementOwner")))))
        {
            item = await scope.Service.SubmitAsync(new SubmitItem(world.Beneficiary, world.Standard, world.Primary, null, null, null), Ct);
        }

        await StartAsync(item.Id);
        var (workflow, context) = Workflow(world.EntitlementOwner);
        await using (context)
        {
            var instance = (await workflow.FindAsync(item.Id, Ct)).ShouldNotBeNull();
            instance.Stages.ShouldAllBe(s => !s.Candidates.Contains(world.EntitlementOwner), "left off the list when the level opened");
            instance.State.ShouldNotBe("Approved");

            // Not listed, so they can't even tell the approval exists.
            var stage = instance.Stages.First(s => s.Kind == "Decision").StageId;
            await Should.ThrowAsync<IAM.Modules.Workflow.Application.Approvals.ApprovalInstanceNotFoundException>(
                () => workflow.DecideAsync(item.Id, instance.Version, Guid.CreateVersion7(), stage, true, null, Ct));
        }
    }

    [Fact]
    public async Task AnApprovalIsNotActedOnOnceItsApproverIsLinkedToTheBeneficiarysPerson()
    {
        var world = await WorldAsync();
        var tag = Guid.NewGuid().ToString("N")[..8];
        var source = $"pilot_{tag}";
        var (_, key) = await PublishAttributeAsync(source);
        var person = await RecordJoinerAsync(source, "e-1", "00212", key, Department, Guid.NewGuid().ToString("N"));
        await LinkAsync(person, world.Beneficiary);
        var item = await ApprovedAsync(world, new SubmitItem(world.Beneficiary, world.Standard, world.Primary, null, null, null));
        (await IntegrityAsync(item)).Status.ShouldBe(ApprovalIntegrityStatus.Verified, "the approver was nobody's other sign-in id when they decided");

        // A link approved after the decision makes the approver the beneficiary under another sign-in id: as linked now, it counts.
        await EndLinkAsync(await ActiveLinkAsync(world.Beneficiary));
        await LinkAsync(person, world.EntitlementOwner);
        (await IntegrityAsync(item)).ShouldSatisfyAllConditions(
            r => r.Status.ShouldBe(ApprovalIntegrityStatus.SamePerson), r => r.Problem.ShouldBe("SamePerson"), r => r.RequestItemId.ShouldBe(item, "the report stays whole, so an undo can still use it (DL-122 h)"));

        (await HandleAsync(world, await WorkflowEnvelopeAsync(item, ApprovalAuthorized.MessageType))).ShouldBe(MessageOutcome.Processed);
        (await PlannedAsync(item)).Item.ShouldSatisfyAllConditions(
            i => i.State.ShouldBe(ProvisioningState.Blocked), i => i.Problem.ShouldBe(nameof(BlockReason.Integrity)), i => i.IntegrityProblem.ShouldBe("SamePerson"));
    }
}
