using IAM.BuildingBlocks.Abstractions.SecondPerson;
using IAM.Modules.Identity.Contracts;
using IAM.Modules.Identity.Domain.People;
using Shouldly;

namespace IAM.Persistence.Tests.Identity;

/// <summary>Anonymising a person without a database (DL-113, M5): a second person approves, confirming no legal hold applies.</summary>
public sealed class PersonAnonymisationTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void ASecondPersonApprovesConfirmingNoLegalHoldAndTheHrIdIsReplaced()
    {
        var person = NewPerson();
        var request = PersonAnonymisationRequest.Propose(Guid.CreateVersion7(), person, "maker", "Data subject request", Now);
        Should.Throw<AnonymisationRefusedException>(() => request.Approve("maker", true, null, person, Now)).Refusal.ShouldBe(AnonymisationRefusal.MakerCannotDecide);
        Should.Throw<AnonymisationRefusedException>(() => request.Approve("checker", false, null, person, Now)).Refusal.ShouldBe(AnonymisationRefusal.LegalHoldNotCleared);
        person.IsAnonymised.ShouldBeFalse("a refusal changes nothing");

        request.Approve("checker", true, "No legal hold", person, Now);
        request.ShouldSatisfyAllConditions(r => r.State.ShouldBe(SecondPersonState.Approved), r => r.LegalHoldCleared.ShouldBeTrue());
        person.ShouldSatisfyAllConditions(
            p => p.IsAnonymised.ShouldBeTrue(),
            p => p.AnonymisedByRequestId.ShouldBe(request.Id),
            p => p.EmployeeId.ShouldMatch("^anon:[0-9a-f]{32}$"),
            p => PersonRules.IsEmployeeId(p.EmployeeId).ShouldBeFalse("an HR id can never look like the token"));

        Should.Throw<AnonymisationRefusedException>(() => PersonAnonymisationRequest.Propose(Guid.CreateVersion7(), person, "maker", "Again", Now)).Refusal.ShouldBe(AnonymisationRefusal.AlreadyAnonymised);
        Should.Throw<InvalidOperationException>(() => person.Apply(new DateOnly(2026, 12, 1), Now.AddDays(1), "e-9"), "an anonymised person never changes");
    }

    [Fact]
    public void OnlyTheMakerWithdrawsAndARejectionNeedsAReason()
    {
        var person = NewPerson();
        var request = PersonAnonymisationRequest.Propose(Guid.CreateVersion7(), person, "maker", "Data subject request", Now);
        Should.Throw<AnonymisationRefusedException>(() => request.Withdraw("someone", null, Now)).Refusal.ShouldBe(AnonymisationRefusal.NotMaker);
        Should.Throw<AnonymisationRefusedException>(() => request.Reject("checker", null, Now)).Refusal.ShouldBe(AnonymisationRefusal.InvalidReason);
        request.Reject("checker", "Legal hold applies", Now);
        Should.Throw<AnonymisationRefusedException>(() => request.Approve("checker", true, null, person, Now)).Refusal.ShouldBe(AnonymisationRefusal.NotProposed);
        person.IsAnonymised.ShouldBeFalse();
    }

    [Fact]
    public void AStoredRequestWhoseLegalHoldFlagDoesntMatchItsStateIsDamage()
    {
        Should.Throw<AnonymisationRefusedException>(() => PersonAnonymisationRequest.Restore(
            Guid.CreateVersion7(), Guid.CreateVersion7(), true, "maker", "r", Now, SecondPersonState.Proposed, null, null, null)).Refusal.ShouldBe(AnonymisationRefusal.InvalidRecord);
        Should.Throw<AnonymisationRefusedException>(() => PersonAnonymisationRequest.Restore(
            Guid.CreateVersion7(), Guid.CreateVersion7(), false, "maker", "r", Now, SecondPersonState.Approved, "checker", null, Now)).Refusal.ShouldBe(AnonymisationRefusal.InvalidRecord);
        Should.Throw<AnonymisationRefusedException>(() => PersonAnonymisationRequest.Restore(
            Guid.CreateVersion7(), Guid.CreateVersion7(), true, "maker", "r", Now, SecondPersonState.Approved, "maker", null, Now)).Refusal.ShouldBe(AnonymisationRefusal.InvalidRecord);
    }

    [Fact]
    public void AValueIsCurrentOnlyWhenSaidSo()
    {
        new IAM.Modules.Identity.Contracts.PersonAttributeValue(Guid.CreateVersion7(), "company_code", "0100", Now).Current.ShouldBeFalse("the default fails closed");
        new PersonRecord(Guid.CreateVersion7(), "mock_hr", "anon:" + new string('a', 32), new DateOnly(2026, 12, 1), "e-1", []).Anonymised.ShouldBeFalse();
    }

    private static Person NewPerson() => Person.Join(Guid.CreateVersion7(), "mock_hr", "00123", new DateOnly(2026, 12, 1), Now, "e-1");
}
