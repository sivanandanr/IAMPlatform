using IAM.Modules.Provisioning.Domain.Items;
using IAM.Modules.Provisioning.Infrastructure.Items;
using Shouldly;

namespace IAM.Persistence.Tests.Provisioning;

/// <summary>A birthright provisioning item's rules without a database (DL-115).</summary>
public sealed class BirthrightItemTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly ItemDetails Details = new("person:" + Guid.Empty.ToString("D"), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), null, "Primary", "jdoe");

    [Fact]
    public void ABirthrightItemHasNoApprovalCountAndAnApprovalItemHasOne()
    {
        ProvisioningItem.Plan(Guid.CreateVersion7(), null, Details, "mock-ad", Now, ProvisioningBasis.Birthright)
            .ShouldSatisfyAllConditions(i => i.Basis.ShouldBe(ProvisioningBasis.Birthright), i => i.ApprovalActions.ShouldBeNull());
        Should.Throw<ArgumentException>(() => ProvisioningItem.Plan(Guid.CreateVersion7(), 1, Details, "mock-ad", Now, ProvisioningBasis.Birthright));
        Should.Throw<ArgumentException>(() => ProvisioningItem.Plan(Guid.CreateVersion7(), null, Details, "mock-ad", Now, ProvisioningBasis.Approval));
        ProvisioningItem.Plan(Guid.CreateVersion7(), 2, Details, "mock-ad", Now).Basis.ShouldBe(ProvisioningBasis.Approval, "approvals are unchanged");
    }

    [Fact]
    public void ABirthrightItemIsBlockedOnlyForItsOwnReasons()
    {
        foreach (var reason in ProvisioningItem.BirthrightReasons)
        {
            // DL-120 h: an unverified link carries the check's problem code, and only that reason does.
            var problem = reason == BlockReason.LinkUnverified ? "AuditMismatch" : null;
            var item = ProvisioningItem.Block(Guid.CreateVersion7(), null, reason, problem, null, Now, ProvisioningBasis.Birthright);
            item.Problem.ShouldBe(reason.ToString());
            item.IntegrityProblem.ShouldBe(problem);
            Should.Throw<ArgumentException>(() => ProvisioningItem.Block(Guid.CreateVersion7(), null, reason, problem is null ? "X" : null, null, Now, ProvisioningBasis.Birthright), reason.ToString());
        }

        ProvisioningItem.Block(Guid.CreateVersion7(), 2, BlockReason.LinkUnverified, "AuditChanged", null, Now).IntegrityProblem.ShouldBe("AuditChanged");
        Should.Throw<ArgumentException>(() => ProvisioningItem.Block(Guid.CreateVersion7(), 2, BlockReason.LinkUnverified, null, null, Now), "an unverified link says why");
        Should.Throw<ArgumentException>(() => ProvisioningItem.Block(Guid.CreateVersion7(), 2, BlockReason.LinkEnded, "AuditChanged", null, Now), "only that reason carries a code");

        foreach (var reason in new[] { BlockReason.Integrity, BlockReason.NotAuthorized, BlockReason.ItemMissing, BlockReason.ItemMismatch, BlockReason.NameNotApproved, BlockReason.NoAccountName })
        {
            Should.Throw<ArgumentException>(() => ProvisioningItem.Block(Guid.CreateVersion7(), null, reason, reason == BlockReason.Integrity ? "X" : null, null, Now, ProvisioningBasis.Birthright), reason.ToString());
        }

        Should.Throw<ArgumentException>(() => ProvisioningItem.Block(Guid.CreateVersion7(), 1, BlockReason.PlanChanged, null, null, Now, ProvisioningBasis.Birthright), "no approval count");
        Should.Throw<ArgumentException>(() => ProvisioningItem.Block(Guid.CreateVersion7(), 1, BlockReason.PlanChanged, null, null, Now), "an approval item can't use a birthright reason");
    }

    [Fact]
    public void TheOwnerIsTheHrPersonUntilPeopleAreLinkedAndThePlanCarriesTheBasis()
    {
        var person = Guid.CreateVersion7();
        BirthrightDecider.Owner(person).ShouldBe("person:" + person.ToString("D"));
        var binding = ConnectorBinding.Create(Details.ApplicationId, "mock-ad", "OU=Users,DC=corp,DC=test", "OU=Groups,DC=corp,DC=test");
        var plan = ProvisioningPlanner.ForNewAccount(Guid.CreateVersion7(), null, Details, "CN=g,OU=Groups,DC=corp,DC=test", binding, Now, ProvisioningBasis.Birthright);
        plan.Item.Basis.ShouldBe(ProvisioningBasis.Birthright);
        plan.Operations.Count.ShouldBe(3);
        BirthrightIntakeSettings.Create(null, null, null).ShouldBe(new BirthrightIntakeSettings(TimeSpan.FromSeconds(60), 100, 30));
        Should.Throw<InvalidOperationException>(() => BirthrightIntakeSettings.Create(null, null, 366));
    }
}
