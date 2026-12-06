using IAM.BuildingBlocks.Abstractions.SecondPerson;
using IAM.Modules.Identity.Application.People;
using IAM.Modules.Identity.Domain.People;
using Shouldly;

namespace IAM.Persistence.Tests.Identity;

/// <summary>Linking a person to a sign-in id without a database (DL-116): a second person approves; nobody links themselves.</summary>
public sealed class PersonLinkTests
{
    private const string Evidence = "Checked the HR start date with the manager";
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void ASecondPersonWhoIsNotThePersonBeingLinkedApproves()
    {
        var person = NewPerson();
        var request = PersonLinkRequest.Propose(Guid.CreateVersion7(), person, "jdoe", "maker", "New joiner", Evidence, Now);
        request.ShouldSatisfyAllConditions(r => r.SignInId.ShouldBe("jdoe"), r => r.PersonId.ShouldBe(person.Id), r => r.State.ShouldBe(SecondPersonState.Proposed));
        Should.Throw<PersonLinkRefusedException>(() => request.Approve("maker", null, person, Now)).Refusal.ShouldBe(PersonLinkRefusal.MakerCannotDecide);
        Should.Throw<PersonLinkRefusedException>(() => request.Approve("jdoe", null, person, Now)).Refusal.ShouldBe(PersonLinkRefusal.SelfLink);
        Should.Throw<PersonLinkRefusedException>(() => request.Approve("checker", null, NewPerson(), Now)).Refusal.ShouldBe(PersonLinkRefusal.InvalidRecord);
        request.State.ShouldBe(SecondPersonState.Proposed, "a refusal changes nothing");

        request.Approve("checker", "Matches the HR record", person, Now);
        request.ShouldSatisfyAllConditions(r => r.State.ShouldBe(SecondPersonState.Approved), r => r.Checker.ShouldBe("checker"));
        Should.Throw<PersonLinkRefusedException>(() => request.Reject("other", "Too late", Now)).Refusal.ShouldBe(PersonLinkRefusal.NotProposed);
    }

    [Fact]
    public void NobodyProposesTheirOwnLinkOrALinkToAnAnonymisedPersonOrAMalformedId()
    {
        Should.Throw<PersonLinkRefusedException>(() => PersonLinkRequest.Propose(Guid.CreateVersion7(), NewPerson(), "maker", "maker", "Me", Evidence, Now)).Refusal.ShouldBe(PersonLinkRefusal.SelfLink);
        Should.Throw<PersonLinkRefusedException>(() => PersonLinkRequest.Propose(Guid.CreateVersion7(), NewPerson(), " jdoe", "maker", "x", Evidence, Now)).Refusal.ShouldBe(PersonLinkRefusal.InvalidSignInId);
        Should.Throw<PersonLinkRefusedException>(() => PersonLinkRequest.Propose(Guid.CreateVersion7(), NewPerson(), string.Empty, "maker", "x", Evidence, Now)).Refusal.ShouldBe(PersonLinkRefusal.InvalidSignInId);
        foreach (var reserved in new[] { "person:" + Guid.CreateVersion7().ToString("D"), "Person:x", "system:provisioning", "SYSTEM:hr-sync" })
        {
            Should.Throw<PersonLinkRefusedException>(() => PersonLinkRequest.Propose(Guid.CreateVersion7(), NewPerson(), reserved, "maker", "x", Evidence, Now)).Refusal.ShouldBe(PersonLinkRefusal.InvalidSignInId, reserved);
            Should.Throw<PersonLinkRefusedException>(() => PersonLinkRequest.Restore(
                Guid.CreateVersion7(), Guid.CreateVersion7(), reserved, "maker", "r", Now, SecondPersonState.Approved, "checker", null, Now)).Refusal.ShouldBe(PersonLinkRefusal.InvalidRecord, reserved);
        }

        new IAM.Modules.Identity.Endpoints.ProposePersonLinkBodyValidator().Validate(new IAM.Modules.Identity.Endpoints.ProposePersonLinkBody("person:" + Guid.CreateVersion7().ToString("D"), "x", "Checked the HR start date")).IsValid.ShouldBeFalse();
        new IAM.Modules.Identity.Endpoints.ProposePersonLinkBodyValidator().Validate(new IAM.Modules.Identity.Endpoints.ProposePersonLinkBody("jdoe", "x", "Checked the HR start date")).IsValid.ShouldBeTrue();
        Should.Throw<PersonLinkRefusedException>(() => PersonLinkRequest.Propose(Guid.CreateVersion7(), NewPerson(), "jdoe", "maker", null, Evidence, Now)).Refusal.ShouldBe(PersonLinkRefusal.InvalidReason);
        Should.Throw<PersonLinkRefusedException>(() => PersonLinkRequest.Propose(Guid.Empty, NewPerson(), "jdoe", "maker", "x", Evidence, Now)).Refusal.ShouldBe(PersonLinkRefusal.InvalidRecord);

        var gone = NewPerson();
        PersonAnonymisationRequest.Propose(Guid.CreateVersion7(), gone, "a", "Data subject request", Now).Approve("b", true, null, gone, Now);
        Should.Throw<PersonLinkRefusedException>(() => PersonLinkRequest.Propose(Guid.CreateVersion7(), gone, "jdoe", "maker", "x", Evidence, Now)).Refusal.ShouldBe(PersonLinkRefusal.PersonAnonymised);

        var person = NewPerson();
        var request = PersonLinkRequest.Propose(Guid.CreateVersion7(), person, "jdoe", "maker", "x", Evidence, Now);
        PersonAnonymisationRequest.Propose(Guid.CreateVersion7(), person, "a", "Data subject request", Now).Approve("b", true, null, person, Now);
        Should.Throw<PersonLinkRefusedException>(() => request.Approve("checker", null, person, Now)).Refusal.ShouldBe(PersonLinkRefusal.PersonAnonymised, "anonymised while waiting");
    }

    [Fact]
    public void OnlyTheMakerWithdrawsARejectionNeedsAReasonAndAStoredSelfLinkIsDamage()
    {
        var request = PersonLinkRequest.Propose(Guid.CreateVersion7(), NewPerson(), "jdoe", "maker", "x", Evidence, Now);
        Should.Throw<PersonLinkRefusedException>(() => request.Withdraw("someone", null, Now)).Refusal.ShouldBe(PersonLinkRefusal.NotMaker);
        Should.Throw<PersonLinkRefusedException>(() => request.Reject("checker", null, Now)).Refusal.ShouldBe(PersonLinkRefusal.InvalidReason);
        request.Withdraw("maker", null, Now);
        request.State.ShouldBe(SecondPersonState.Withdrawn);

        Should.Throw<PersonLinkRefusedException>(() => PersonLinkRequest.Restore(
            Guid.CreateVersion7(), Guid.CreateVersion7(), "jdoe", "jdoe", "r", Now, SecondPersonState.Proposed, null, null, null)).Refusal.ShouldBe(PersonLinkRefusal.InvalidRecord);
        Should.Throw<PersonLinkRefusedException>(() => PersonLinkRequest.Restore(
            Guid.CreateVersion7(), Guid.CreateVersion7(), "jdoe", "maker", "r", Now, SecondPersonState.Approved, "jdoe", null, Now)).Refusal.ShouldBe(PersonLinkRefusal.InvalidRecord);
        Should.Throw<PersonLinkRefusedException>(() => PersonLinkRequest.Restore(
            Guid.CreateVersion7(), Guid.CreateVersion7(), "jdoe", "maker", "r", Now, SecondPersonState.Approved, "maker", null, Now)).Refusal.ShouldBe(PersonLinkRefusal.InvalidRecord);
    }

    [Fact]
    public void RefusalsAnswerWithAStatusAndACodeOnly()
    {
        PersonLinkApi.Status(new PersonLinkRefusedException(PersonLinkRefusal.SelfLink), out var code).ShouldBe(403);
        code.ShouldBe("SelfLink");
        PersonLinkApi.Status(new PersonLinkRefusedException(PersonLinkRefusal.PersonAlreadyLinked), out _).ShouldBe(409);
        PersonLinkApi.Status(new PersonLinkRefusedException(PersonLinkRefusal.LinkNotActive), out var ended).ShouldBe(409);
        ended.ShouldBe("LinkNotActive");
        PersonLinkApi.Status(new PersonLinkRefusedException(PersonLinkRefusal.InvalidSignInId), out _).ShouldBe(422);
        PersonLinkApi.Status(new PersonLinkRefusedException(PersonLinkRefusal.InvalidRecord), out _).ShouldBe(503);
        PersonLinkApi.Status(new PersonLinkNotFoundException(), out _).ShouldBe(404);
        PersonLinkApi.Status(new InvalidOperationException(), out _).ShouldBeNull();
    }

    [Fact]
    public async Task ALinkedSignInIdHasOnlyItsPersonsCurrentValues()
    {
        var person = Guid.CreateVersion7();
        var current = new IAM.Modules.Identity.Contracts.PersonAttributeValue(Guid.CreateVersion7(), "department", "0Q10Z", Now) { Current = true };
        var stale = new IAM.Modules.Identity.Contracts.PersonAttributeValue(Guid.CreateVersion7(), "company_code", "0100", Now);
        var record = new IAM.Modules.Identity.Contracts.PersonRecord(person, "mock_hr", "E7Q01", new DateOnly(2026, 12, 1), "e-1", [current, stale]);
        var source = new IAM.Modules.Identity.Infrastructure.Attributes.LinkedPersonAttributeSource(new Links("jdoe", person), new Directory(record));

        (await source.FindAsync("jdoe", CancellationToken.None)).ShouldHaveSingleItem().Key.ShouldBe("department", "a stale value counts as missing");
        (await source.FindAsync("someone", CancellationToken.None)).ShouldBeEmpty("no link, no values");
        (await new IAM.Modules.Identity.Infrastructure.Attributes.LinkedPersonAttributeSource(new Links("jdoe", person), new Directory(record with { Anonymised = true }))
            .FindAsync("jdoe", CancellationToken.None)).ShouldBeEmpty("an anonymised person has none");
    }

    [Fact]
    public void ALinkIsEndedByTwoOtherPeopleOnceAndThenLinksNothing()
    {
        var person = NewPerson();
        var link = PersonLinkRequest.Propose(Guid.CreateVersion7(), person, "jdoe", "maker", "New joiner", Evidence, Now);
        Should.Throw<PersonLinkRefusedException>(() => PersonLinkEndRequest.Propose(Guid.CreateVersion7(), link, "maker", "Wrong person", Now)).Refusal
            .ShouldBe(PersonLinkRefusal.LinkNotActive, "a link still waiting can't be ended");
        link.Approve("checker", null, person, Now);
        link.IsActive.ShouldBeTrue();

        Should.Throw<PersonLinkRefusedException>(() => PersonLinkEndRequest.Propose(Guid.CreateVersion7(), link, "jdoe", "Not me", Now)).Refusal.ShouldBe(PersonLinkRefusal.SelfLink);
        var end = PersonLinkEndRequest.Propose(Guid.CreateVersion7(), link, "maker", "Wrong person", Now);
        Should.Throw<PersonLinkRefusedException>(() => end.Approve("maker", null, link, Now)).Refusal.ShouldBe(PersonLinkRefusal.MakerCannotDecide);
        Should.Throw<PersonLinkRefusedException>(() => end.Approve("jdoe", null, link, Now)).Refusal.ShouldBe(PersonLinkRefusal.SelfLink);
        Should.Throw<PersonLinkRefusedException>(() => end.Approve("other", null, PersonLinkRequest.Propose(Guid.CreateVersion7(), person, "jdoe", "maker", "x", Evidence, Now), Now)).Refusal
            .ShouldBe(PersonLinkRefusal.InvalidRecord, "only the link it names");
        link.IsActive.ShouldBeTrue("a refusal changes nothing");

        end.Approve("other", "HR confirmed", link, Now);
        end.State.ShouldBe(SecondPersonState.Approved);
        link.ShouldSatisfyAllConditions(l => l.IsActive.ShouldBeFalse(), l => l.EndRequestId.ShouldBe(end.Id), l => l.EndedAtUtc.ShouldBe(Now));
        Should.Throw<PersonLinkRefusedException>(() => PersonLinkEndRequest.Propose(Guid.CreateVersion7(), link, "maker", "Again", Now)).Refusal.ShouldBe(PersonLinkRefusal.LinkNotActive);
        Should.Throw<PersonLinkRefusedException>(() => link.End(end, Now)).Refusal.ShouldBe(PersonLinkRefusal.LinkNotActive, "a link ends once");

        // A stored link with half an end, or an end on a link that was never approved, is damage.
        Should.Throw<PersonLinkRefusedException>(() => PersonLinkRequest.Restore(
            Guid.CreateVersion7(), person.Id, "jdoe", "maker", "r", Now, SecondPersonState.Approved, "checker", null, Now, Guid.CreateVersion7(), null)).Refusal.ShouldBe(PersonLinkRefusal.InvalidRecord);
        Should.Throw<PersonLinkRefusedException>(() => PersonLinkRequest.Restore(
            Guid.CreateVersion7(), person.Id, "jdoe", "maker", "r", Now, SecondPersonState.Rejected, "checker", "no", Now, Guid.CreateVersion7(), Now)).Refusal.ShouldBe(PersonLinkRefusal.InvalidRecord);
    }

    [Fact]
    public void ARejectedOrWithdrawnEndLeavesTheLinkInForce()
    {
        var person = NewPerson();
        var link = PersonLinkRequest.Propose(Guid.CreateVersion7(), person, "jdoe", "maker", "New joiner", Evidence, Now);
        link.Approve("checker", null, person, Now);
        var rejected = PersonLinkEndRequest.Propose(Guid.CreateVersion7(), link, "maker", "Wrong person?", Now);
        Should.Throw<PersonLinkRefusedException>(() => rejected.Reject("jdoe", "No", Now)).Refusal.ShouldBe(PersonLinkRefusal.SelfLink);
        rejected.Reject("other", "It is the right person", Now);
        var withdrawn = PersonLinkEndRequest.Propose(Guid.CreateVersion7(), link, "maker", "Wrong person?", Now);
        Should.Throw<PersonLinkRefusedException>(() => withdrawn.Withdraw("other", null, Now)).Refusal.ShouldBe(PersonLinkRefusal.NotMaker);
        withdrawn.Withdraw("maker", null, Now);
        link.IsActive.ShouldBeTrue();
    }

    private sealed class Links(string signIn, Guid person) : IAM.Modules.Identity.Contracts.IPersonLinks
    {
        public Task<Guid?> FindPersonAsync(string signInId, CancellationToken cancellationToken) => Task.FromResult<Guid?>(signInId == signIn ? person : null);

        public Task<string?> FindSignInAsync(Guid personId, CancellationToken cancellationToken) => Task.FromResult<string?>(personId == person ? signIn : null);

        public Task<IReadOnlyList<IAM.Modules.Identity.Contracts.PersonLinkWindow>> LinkHistoryAsync(Guid personId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<IAM.Modules.Identity.Contracts.PersonLinkWindow>>(personId == person ? [new(signIn, DateTimeOffset.MinValue, null)] : []);

        public Task<Guid?> FindLinkIdAsync(string signInId, CancellationToken cancellationToken) => Task.FromResult<Guid?>(null);

        public Task<bool> HasEndedAsync(Guid linkId, CancellationToken cancellationToken) => Task.FromResult(false);

        public Task<DateTimeOffset?> LastEndedAsync(string signInId, CancellationToken cancellationToken) => Task.FromResult<DateTimeOffset?>(null);


        public Task<Guid?> LinkPersonAsync(Guid linkId, CancellationToken cancellationToken) => Task.FromResult<Guid?>(null);

        public Task<Guid?> FindLinkOfPersonAsync(Guid personId, CancellationToken cancellationToken) => Task.FromResult<Guid?>(null);

        public Task<IReadOnlyList<Guid>> PeopleOfSignInAsync(string signInId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<Guid>>([]);

        public Task<IReadOnlyList<string>> SignInIdsOfPersonAsync(Guid personId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<string>>([]);

        public Task<IReadOnlyList<string>> EndedSignInIdsAsync(Guid personId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<string>>([]);

        public Task<IReadOnlyList<IAM.Modules.Identity.Contracts.EndedPersonLink>> EndedLinksAsync(string signInId, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<IAM.Modules.Identity.Contracts.EndedPersonLink>>([]);
    }

    private sealed class Directory(IAM.Modules.Identity.Contracts.PersonRecord record) : IAM.Modules.Identity.Contracts.IPersonDirectory
    {
        public Task<IAM.Modules.Identity.Contracts.PersonRecord?> FindAsync(Guid personId, CancellationToken cancellationToken) =>
            Task.FromResult<IAM.Modules.Identity.Contracts.PersonRecord?>(personId == record.PersonId ? record : null);

        public Task<IReadOnlyList<Guid>> ListAnonymisedAsync(string source, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<Guid>>([]);

        public Task<IReadOnlyList<IAM.Modules.Identity.Contracts.PersonRecord>> ListAsync(int limit, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<IAM.Modules.Identity.Contracts.PersonRecord>>([record]);
    }

    private static Person NewPerson() => Person.Join(Guid.CreateVersion7(), "mock_hr", "00123", new DateOnly(2026, 12, 1), Now, "e-1");
}
