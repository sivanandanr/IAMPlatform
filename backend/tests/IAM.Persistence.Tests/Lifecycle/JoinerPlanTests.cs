using IAM.Modules.Lifecycle.Domain.Plans;
using IAM.Modules.Lifecycle.Infrastructure.Plans;
using IAM.Modules.Policy.Contracts;
using Shouldly;

namespace IAM.Persistence.Tests.Lifecycle;

/// <summary>A joiner plan's rules without a database (DL-114, IAM-FR-001B and 001G).</summary>
public sealed class JoinerPlanTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Start = new(2026, 12, 14);
    private static readonly string Hash = new('a', 64);

    [Fact]
    public void OnlyAnAutomaticItemCarriesAProvisionDateAndItIsTheStartLessTheLeadTime()
    {
        var plan = Plan(Item(BirthrightClassifications.BirthrightAuto, null), Item(BirthrightClassifications.Blocked, BirthrightReasons.MissingOrStaleData));
        plan.Items[0].ProvisionFrom.ShouldBe(Start.AddDays(-3));
        plan.Items[1].ProvisionFrom.ShouldBeNull();
        Plan(leadTimeDays: 0, items: [Item(BirthrightClassifications.BirthrightAuto, null)]).Items[0].ProvisionFrom.ShouldBe(Start);
    }

    [Fact]
    public void TheCodesMatchThePolicyModulesAndEachItemIsConsistent()
    {
        JoinerPlanRules.Classifications.ShouldBe(BirthrightClassifications.All);
        JoinerPlanRules.Reasons.ShouldBe(BirthrightReasons.All);

        foreach (var bad in new[]
        {
            Item(BirthrightClassifications.BirthrightAuto, BirthrightReasons.SodConflict),
            Item(BirthrightClassifications.Blocked, null),
            Item("GRANTED", null),
            Item(BirthrightClassifications.Blocked, "Whatever"),
            Item(BirthrightClassifications.Blocked, BirthrightReasons.PolicyHeld),
            Item(BirthrightClassifications.Blocked, BirthrightReasons.SodConflict) with { SodRuleId = Guid.CreateVersion7(), SodRuleContentHash = Hash },
            Item(BirthrightClassifications.ExceptionApproval, BirthrightReasons.SodConflict),
            Item(BirthrightClassifications.BirthrightAuto, null) with { Evidence = new string('x', JoinerPlanRules.MaxEvidenceLength + 1) },
        })
        {
            Should.Throw<ArgumentException>(() => Plan(bad), bad.ToString());
        }

        Plan(Item(BirthrightClassifications.Blocked, BirthrightReasons.PolicyHeld) with { EntitlementId = null, EntitlementVersion = null, EntitlementContentHash = null })
            .Items[0].EntitlementId.ShouldBeNull();
        Plan(Item(BirthrightClassifications.ExceptionApproval, BirthrightReasons.SodConflict) with { SodRuleId = Guid.CreateVersion7(), SodRuleContentHash = Hash })
            .Items[0].SodRuleId.ShouldNotBeNull();
    }

    [Fact]
    public void AnAnonymisedPersonsPlanHoldsNothingAndTheLeadTimeIsBounded()
    {
        Plan(anonymised: true).ShouldSatisfyAllConditions(p => p.Outcome.ShouldBe(JoinerPlanRules.PersonAnonymised), p => p.Items.ShouldBeEmpty());
        Should.Throw<ArgumentException>(() => Plan(anonymised: true, items: [Item(BirthrightClassifications.BirthrightAuto, null)]));
        Should.Throw<ArgumentException>(() => Plan(leadTimeDays: 31));
        JoinerPlanSettings.Create(null).LeadTimeDays.ShouldBe(3);
        Should.Throw<InvalidOperationException>(() => JoinerPlanSettings.Create(-1));
    }

    private static JoinerPlan Plan(params JoinerPlanItemData[] items) => Plan(false, 3, items);

    private static JoinerPlan Plan(bool anonymised = false, int leadTimeDays = 3, JoinerPlanItemData[]? items = null) =>
        JoinerPlan.Create(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), "mock_hr", "e-1", new string('b', 32), anonymised, Start, leadTimeDays, items ?? [], Now);

    private static JoinerPlanItemData Item(string classification, string? reason) =>
        new(Guid.CreateVersion7(), "standard_joiner", Guid.CreateVersion7(), 1, Hash, Hash, Guid.CreateVersion7(), 1, Hash, classification, reason, null, null, "{}");
}
