using IAM.Modules.Audit.Contracts;
using IAM.Modules.Identity.Application.People;
using IAM.Modules.Identity.Domain.Attributes;
using IAM.Modules.Identity.Domain.People;
using IAM.Modules.Identity.Infrastructure.People;
using IAM.Modules.Identity.Infrastructure.Persistence;
using Shouldly;

namespace IAM.Persistence.Tests.Identity;

/// <summary>DL-120 without a database: when a link row and its audit records agree, and what an evidence note may be.</summary>
public sealed class PersonLinkIntegrityTests
{
    private const string Note = "Checked the HR start date with the manager";
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 9, 0, 0, TimeSpan.Zero);
    private static long _seq;

    [Fact]
    public void ALinkMadeByItsTwoPeopleAgreesWithItsTrail()
    {
        var row = Row();
        PersonLinkIntegrityCheck.Compare(row, Trail(row)).ShouldBeNull();

        // Other people's records, refusals and end proposals that were turned down don't matter.
        PersonLinkIntegrityCheck.Compare(row, [
            .. Trail(row),
            Entry(PersonLinkAuditActions.Refused, "Denied", "someone", ("step", "approve")),
            Entry(PersonLinkAuditActions.Proposed, "Succeeded", "maker", ("requestId", Guid.CreateVersion7().ToString()), ("signInId", "other"), ("maker", "maker"), ("state", "Proposed")),
            Entry(PersonLinkAuditActions.EndRejected, "Succeeded", "checker", ("linkId", row.Id.ToString())),
        ]).ShouldBeNull();

        // A link from before DL-120 has neither a note nor a hash.
        var old = Row(note: null);
        PersonLinkIntegrityCheck.Compare(old, Trail(old)).ShouldBeNull();
    }

    [Fact]
    public void AnErasedNoteIsJudgedByWhetherThePersonIsAnonymised()
    {
        // DL-120 j: once the person is anonymised the erased note can't be checked against its hash, but the rest of the trail still is;
        // the marker on a person who isn't anonymised was written by someone else.
        var row = Row();
        var trail = Trail(row);
        var erased = Row(note: PersonLinkEvidence.Erased, id: row.Id);
        PersonLinkIntegrityCheck.Compare(erased, trail, personAnonymised: true).ShouldBeNull("the caller reports PersonAnonymised");
        PersonLinkIntegrityCheck.Compare(erased, trail).ShouldBe("EvidenceMismatch");
        PersonLinkIntegrityCheck.Compare(erased, [trail[0], trail[1] with { ActorId = "mallory" }], personAnonymised: true).ShouldBe("AuditMismatch", "a changed record is still found");
        PersonLinkIntegrityCheck.Compare(erased, [trail[0], With(trail[1], "evidenceHash", "0")], personAnonymised: true).ShouldBe("EvidenceMismatch", "the approval still names the proposal's note");
    }

    [Fact]
    public void ARowThatIsNotAnApprovedLinkInForceIsNotTrusted()
    {
        var waiting = Row();
        waiting.State = "Proposed";
        PersonLinkIntegrityCheck.Compare(waiting, Trail(Row())).ShouldBe("NotApproved");
        var unchecked_ = Row();
        unchecked_.Checker = null;
        PersonLinkIntegrityCheck.Compare(unchecked_, Trail(Row())).ShouldBe("NotApproved");
        var undated = Row();
        undated.DecidedAtUtc = null;
        PersonLinkIntegrityCheck.Compare(undated, Trail(Row())).ShouldBe("NotApproved");
        var ended = Row();
        ended.EndRequestId = Guid.CreateVersion7();
        ended.EndedAtUtc = Now;
        PersonLinkIntegrityCheck.Compare(ended, Trail(ended)).ShouldBe("Ended");
    }

    [Fact]
    public void ATrailThatIsChangedMissingOrDoubledIsNotTrusted()
    {
        var row = Row();
        var trail = Trail(row);
        PersonLinkIntegrityCheck.Compare(row, [trail[0] with { Intact = false }, trail[1]]).ShouldBe("AuditChanged");
        PersonLinkIntegrityCheck.Compare(row, [trail[0]]).ShouldBe("AuditMissing");
        PersonLinkIntegrityCheck.Compare(row, [trail[1]]).ShouldBe("AuditMissing");
        PersonLinkIntegrityCheck.Compare(row, []).ShouldBe("AuditMissing");
        PersonLinkIntegrityCheck.Compare(row, [trail[0], trail[1], trail[1] with { Id = Guid.CreateVersion7() }]).ShouldBe("AuditDuplicate");
        PersonLinkIntegrityCheck.Compare(row, [trail[0], trail[0] with { Id = Guid.CreateVersion7() }, trail[1]]).ShouldBe("AuditDuplicate");

        // A record that didn't succeed is no record of the step.
        PersonLinkIntegrityCheck.Compare(row, [trail[0], trail[1] with { Outcome = "Denied" }]).ShouldBe("AuditMissing");
    }

    [Fact]
    public void RecordsThatNameAnotherPersonSignInIdOrStateAreNotTrusted()
    {
        var row = Row();
        var trail = Trail(row);
        PersonLinkIntegrityCheck.Compare(row, [trail[0], trail[1] with { ActorId = "mallory" }]).ShouldBe("AuditMismatch", "approved by someone else than the row's checker");
        PersonLinkIntegrityCheck.Compare(row, [trail[0] with { ActorId = "mallory" }, trail[1]]).ShouldBe("AuditMismatch", "proposed by someone else than the row's maker");
        PersonLinkIntegrityCheck.Compare(row, [trail[0], trail[1] with { ActorId = null }]).ShouldBe("AuditMismatch");
        PersonLinkIntegrityCheck.Compare(row, [trail[0], With(trail[1], "signInId", "other")]).ShouldBe("AuditMismatch");
        PersonLinkIntegrityCheck.Compare(row, [With(trail[0], "signInId", "other"), trail[1]]).ShouldBe("AuditMismatch");
        PersonLinkIntegrityCheck.Compare(row, [trail[0], With(trail[1], "maker", "mallory")]).ShouldBe("AuditMismatch");
        PersonLinkIntegrityCheck.Compare(row, [trail[0], With(trail[1], "state", "Proposed")]).ShouldBe("AuditMismatch");
        PersonLinkIntegrityCheck.Compare(row, [With(trail[0], "state", "Approved"), trail[1]]).ShouldBe("AuditMismatch");
        PersonLinkIntegrityCheck.Compare(row, [trail[0], Without(trail[1], "signInId")]).ShouldBe("AuditMismatch");

        // The maker approving their own proposal, written into both stores, is still refused.
        var self = Row(checker: "maker");
        PersonLinkIntegrityCheck.Compare(self, Trail(self)).ShouldBe("AuditMismatch");
    }

    [Fact]
    public void TheStoredNoteMustBeTheOneWhoseHashWasRecorded()
    {
        var row = Row();
        var trail = Trail(row);
        PersonLinkIntegrityCheck.Compare(Row(note: "Something else entirely", id: row.Id), trail).ShouldBe("EvidenceMismatch");
        PersonLinkIntegrityCheck.Compare(Row(note: null, id: row.Id), trail).ShouldBe("EvidenceMismatch", "the note was removed");
        PersonLinkIntegrityCheck.Compare(row, [Without(trail[0], "evidenceHash"), trail[1]]).ShouldBe("EvidenceMismatch", "a note the proposal never recorded");
    }

    [Fact]
    public void ATrailThatTurnedTheRequestDownOrEndedTheLinkOverrulesTheRow()
    {
        var row = Row();
        var trail = Trail(row);
        PersonLinkIntegrityCheck.Compare(row, [.. trail, Entry(PersonLinkAuditActions.Rejected, "Succeeded", "checker", ("requestId", row.Id.ToString()))]).ShouldBe("AuditConflict");
        PersonLinkIntegrityCheck.Compare(row, [.. trail, Entry(PersonLinkAuditActions.Withdrawn, "Succeeded", "maker", ("requestId", row.Id.ToString()))]).ShouldBe("AuditConflict");
        PersonLinkIntegrityCheck.Compare(row, [.. trail, Entry(PersonLinkAuditActions.Ended, "Succeeded", "checker", ("linkId", row.Id.ToString()))]).ShouldBe("AuditConflict");
    }

    [Fact]
    public void TheApprovalComesAfterTheProposalAndRecordsTheSameNote()
    {
        // DL-120 h: records in the wrong order, or an approval naming another note (or none), are not the two people's decision.
        var row = Row();
        var trail = Trail(row);
        PersonLinkIntegrityCheck.Compare(row, [trail[0], trail[1] with { Seq = trail[0].Seq - 1 }]).ShouldBe("AuditMismatch");
        PersonLinkIntegrityCheck.Compare(row, [trail[0], trail[1] with { Seq = trail[0].Seq }]).ShouldBe("AuditMismatch");
        PersonLinkIntegrityCheck.Compare(row, [trail[0], With(trail[1], "evidenceHash", PersonLinkEvidence.Hash("another note"))]).ShouldBe("EvidenceMismatch");
        PersonLinkIntegrityCheck.Compare(row, [trail[0], Without(trail[1], "evidenceHash")]).ShouldBe("EvidenceMismatch");
    }

    [Fact]
    public void OnlyTheDecisionRecordsAreReadAndATamperCodeIsKnown()
    {
        PersonLinkIntegrityCheck.DecisionActions.ShouldBe(
            [PersonLinkAuditActions.Proposed, PersonLinkAuditActions.Approved, PersonLinkAuditActions.Rejected, PersonLinkAuditActions.Withdrawn, PersonLinkAuditActions.Ended]);
        PersonLinkIntegrityCheck.DecisionActions.ShouldNotContain(PersonLinkAuditActions.Refused, "refusals anyone can cause never count");
        PersonLinkIntegrityCheck.DecisionActions.ShouldNotContain(PersonLinkAuditActions.EvidenceRead);
        PersonLinkIntegrityCheck.TamperCodes.ShouldBe(["AuditChanged", "AuditMissing", "AuditDuplicate", "AuditMismatch", "EvidenceMismatch", "AuditConflict"], ignoreOrder: true);
        PersonLinkIntegrityCheck.MaxAuditEvents.ShouldBeLessThanOrEqualTo(100);
    }

    [Theory]
    [InlineData("right‮left", false)]
    [InlineData("isolate⁦x⁩", false)]
    [InlineData("zero​width", false)]
    [InlineData("bom﻿", false)]
    [InlineData("(erased: person anonymised)", false)]
    [InlineData("(ERASED: PERSON ANONYMISED)", false)]
    [InlineData("Checked the start date", true)]
    [InlineData("Line one\nline two", true)]
    [InlineData("Line one\r\nline two", true)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData(" padded", false)]
    [InlineData("padded ", false)]
    [InlineData("tab\there", false)]
    [InlineData("bell\u0007", false)]
    public void AnEvidenceNoteIsPlainTextThatSaysSomething(string note, bool valid) => PersonLinkEvidence.IsValid(note).ShouldBe(valid);

    [Fact]
    public void AnEvidenceNoteHasALimitAndIsRequiredForANewLink()
    {
        PersonLinkEvidence.IsValid(null).ShouldBeFalse();
        PersonLinkEvidence.IsValid("lone " + (char)0xD800 + " surrogate").ShouldBeFalse();
        PersonLinkEvidence.IsValid("pair " + char.ConvertFromUtf32(0x1F600)).ShouldBeTrue();
        PersonLinkEvidence.IsValid(new string('n', PersonLinkEvidence.MaxLength)).ShouldBeTrue();
        PersonLinkEvidence.IsValid(new string('n', PersonLinkEvidence.MaxLength + 1)).ShouldBeFalse();
        PersonLinkEvidence.Hash(Note).ShouldBe(PersonLinkEvidence.Hash(Note));
        PersonLinkEvidence.Hash(Note).Length.ShouldBe(64);
        PersonLinkEvidence.Hash(Note).ShouldNotBe(PersonLinkEvidence.Hash(Note + "."));

        var person = Person.Join(Guid.CreateVersion7(), "mock_hr", "00042", new DateOnly(2026, 12, 1), Now, "e-1");
        Should.Throw<PersonLinkRefusedException>(() => PersonLinkRequest.Propose(Guid.CreateVersion7(), person, "jdoe", "maker", "New joiner", null, Now)).Refusal.ShouldBe(PersonLinkRefusal.InvalidEvidence);
        PersonLinkRequest.Propose(Guid.CreateVersion7(), person, "jdoe", "maker", "New joiner", Note, Now).EvidenceNote.ShouldBe(Note);
        new IAM.Modules.Identity.Endpoints.ProposePersonLinkBodyValidator().Validate(new IAM.Modules.Identity.Endpoints.ProposePersonLinkBody("jdoe", "x", null)).IsValid.ShouldBeFalse();
        new IAM.Modules.Identity.Endpoints.ProposePersonLinkBodyValidator().Validate(new IAM.Modules.Identity.Endpoints.ProposePersonLinkBody("jdoe", "x", " ")).IsValid.ShouldBeFalse();
    }

    [Fact]
    public void TheDeploymentListsAtMostTenRegisteredKeysEachOnce()
    {
        PersonLinkEvidenceSettings.Create(null).AttributeKeys.ShouldBeEmpty();
        PersonLinkEvidenceSettings.Create(["department", "cost_center"]).AttributeKeys.ShouldBe(["department", "cost_center"]);
        Should.Throw<InvalidOperationException>(() => PersonLinkEvidenceSettings.Create(["department", "department"]));
        Should.Throw<InvalidOperationException>(() => PersonLinkEvidenceSettings.Create([.. Enumerable.Range(0, 11).Select(i => $"key_{i}")]));
        Should.Throw<AttributeDefinitionRejectedException>(() => PersonLinkEvidenceSettings.Create(["Employee Id"]));
    }

    private static PersonLinkRequestRow Row(string? note = Note, string checker = "checker", Guid? id = null) => new()
    {
        Id = id ?? Guid.CreateVersion7(),
        PersonId = Guid.CreateVersion7(),
        SignInId = "jdoe",
        Maker = "maker",
        Reason = "New joiner",
        EvidenceNote = note,
        ProposedAtUtc = Now,
        State = "Approved",
        Checker = checker,
        DecidedAtUtc = Now,
    };

    /// <summary>The two records the service writes for a link: its proposal by the maker and its approval by the checker.</summary>
    private static AuditTrailEntry[] Trail(PersonLinkRequestRow row)
    {
        (string, string?)[] common = [("requestId", row.Id.ToString()), ("signInId", row.SignInId), ("maker", row.Maker)];
        (string, string?)[] hash = row.EvidenceNote is { } note ? [("evidenceHash", PersonLinkEvidence.Hash(note))] : [];
        return
        [
            Entry(PersonLinkAuditActions.Proposed, "Succeeded", row.Maker, [.. common, ("state", "Proposed"), .. hash]),
            Entry(PersonLinkAuditActions.Approved, "Succeeded", row.Checker, [.. common, ("state", "Approved"), .. hash]),
        ];
    }

    private static AuditTrailEntry Entry(string action, string outcome, string? actor, params (string Name, string? Value)[] fields) =>
        new(Guid.CreateVersion7(), Interlocked.Increment(ref _seq), action, outcome, fields.ToDictionary(f => f.Name, f => f.Value, StringComparer.Ordinal), true, actor);

    private static AuditTrailEntry With(AuditTrailEntry entry, string field, string value) =>
        entry with { Payload = new Dictionary<string, string?>(entry.Payload, StringComparer.Ordinal) { [field] = value } };

    private static AuditTrailEntry Without(AuditTrailEntry entry, string field)
    {
        var payload = new Dictionary<string, string?>(entry.Payload, StringComparer.Ordinal);
        payload.Remove(field);
        return entry with { Payload = payload };
    }
}
