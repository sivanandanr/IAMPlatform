using IAM.BuildingBlocks.Messaging;
using IAM.Modules.Administration.Contracts;
using IAM.Modules.Audit.Infrastructure;
using IAM.Modules.Identity.Application.People;
using IAM.Modules.Identity.Contracts;
using IAM.Modules.Identity.Domain.People;
using IAM.Modules.Identity.Infrastructure.People;
using IAM.Modules.Provisioning.Domain.Items;
using IAM.Modules.Request.Application.Items;
using IAM.Modules.Request.Contracts;
using IAM.Modules.Request.Domain.Items;
using IAM.Modules.Request.Infrastructure.Items;
using IAM.Modules.Workflow.Contracts;
using Microsoft.EntityFrameworkCore;
using Shouldly;

namespace IAM.Persistence.Tests.Parity;

/// <summary>
/// DL-120: a person link is trusted only when its row and its audit records agree (read through two logins); the checker sees the
/// maker's evidence; and nobody acts on a link, an end or an account review about the HR person they are under another sign-in id.
/// </summary>
public sealed partial class RequestItemParityTests
{
    [Fact]
    public async Task ALinkIsTrustedOnlyWhenItsRowAndItsAuditRecordsAgree()
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        var source = $"pilot_{tag}";
        var (_, key) = await PublishAttributeAsync(source);
        var real = await RecordJoinerAsync(source, "e-1", "00161", key, Department, Guid.NewGuid().ToString("N"));
        var halfForged = await RecordJoinerAsync(source, "e-2", "00162", key, Department, Guid.NewGuid().ToString("N"));
        var forged = await RecordJoinerAsync(source, "e-3", "00163", key, Department, Guid.NewGuid().ToString("N"));

        // Made by the two-person steps: trusted.
        await LinkAsync(real, $"real-{tag}");
        var link = await ActiveLinkAsync($"real-{tag}");
        (await LinkIntegrity().ProblemAsync(link, Ct)).ShouldBeNull();

        // Proposed by the service, then approved in the identity tables alone with a made-up checker: the approval has no audit record.
        Guid proposed;
        await using (var scope = Links(LinkMaker))
        {
            proposed = (await scope.Service.ProposeAsync(halfForged, $"half-{tag}", "New joiner", LinkEvidence, Ct)).Id;
        }

        await ApproveInTablesAsync(proposed);
        (await LinkIntegrity().ProblemAsync(proposed, Ct)).ShouldBe("AuditMissing");

        // Written and approved in the identity tables alone: neither step has an audit record.
        var inserted = Guid.CreateVersion7();
        var now = IsSqlServer ? "SYSDATETIMEOFFSET()" : "now()";
        await db.ExecuteAsync(db.IdentityAppConnectionString,
            $"INSERT INTO {IdentityTable("PersonLinkRequest")} ({Col("Id")}, {Col("PersonId")}, {Col("SignInId")}, {Col("Maker")}, {Col("Reason")}, {Col("EvidenceNote")}, {Col("ProposedAtUtc")}, {Col("State")}, "
            + $"{Col("CreatedAtUtc")}, {Col("CreatedBy")}, {Col("ModifiedAtUtc")}, {Col("ModifiedBy")}, {Col("Version")}) VALUES ('{inserted}', '{forged}', 'forged-{tag}', 'a', 'r', 'n', {now}, 'Proposed', {now}, 'x', {now}, 'x', 1)",
            Ct);
        await ApproveInTablesAsync(inserted);
        (await LinkIntegrity().ProblemAsync(inserted, Ct)).ShouldBe("AuditMissing");

        // An unknown link and an ended link are never trusted.
        (await LinkIntegrity().ProblemAsync(Guid.CreateVersion7(), Ct)).ShouldBe("NotFound");
        await EndLinkAsync(link);
        (await LinkIntegrity().ProblemAsync(link, Ct)).ShouldBe("Ended");
    }

    [Fact]
    public async Task ARequestRoutedByALinkThatDisagreesWithItsAuditIsRefusedAndNothingIsSubmitted()
    {
        var world = await WorldAsync();
        var tag = Guid.NewGuid().ToString("N")[..8];
        var source = $"pilot_{tag}";
        var (_, key) = await PublishAttributeAsync(source);
        var person = await RecordJoinerAsync(source, "e-1", "00164", key, Department, Guid.NewGuid().ToString("N"));
        Guid proposed;
        await using (var scope = Links(LinkMaker))
        {
            proposed = (await scope.Service.ProposeAsync(person, world.Beneficiary, "New joiner", LinkEvidence, Ct)).Id;
        }

        await ApproveInTablesAsync(proposed);
        await using (var scope = Service(world.Beneficiary, new FixedMatrix(Route(Stage("EntitlementOwner")))))
        {
            (await Should.ThrowAsync<RequestRefusedException>(() => scope.Service.SubmitAsync(new SubmitItem(world.Beneficiary, world.Standard, world.Primary, null, null, null), Ct)))
                .Refusal.ShouldBe(RequestRefusal.LinkUnverified);
        }

        await using (var audit = TestSupport.CreateAudit(db.Provider, db.AuditAppConnectionString))
        {
            (await audit.Events.AsNoTracking().CountAsync(e => e.Action == RequestAuditActions.Refused && e.ActorId == world.Beneficiary && e.PayloadCanonical.Contains("LinkUnverified"), Ct))
                .ShouldBe(1, "the refusal is audited");
            (await audit.Events.AsNoTracking().CountAsync(e => e.Action == RequestAuditActions.Refused && e.ActorId == world.Beneficiary && e.PayloadCanonical.Contains("\"linkProblem\":\"AuditMissing\""), Ct))
                .ShouldBe(1, "with why the link was not trusted (DL-120 h)");
        }

        await using var request = TestSupport.CreateRequest(db.Provider, db.RequestAppConnectionString);
        (await request.Items.AsNoTracking().AnyAsync(i => i.Beneficiary == world.Beneficiary, Ct)).ShouldBeFalse("nothing is submitted");
    }

    [Fact]
    public async Task AnApprovedItemIsBlockedWhenALinkItWasRoutedByIsNoLongerTrusted()
    {
        var world = await WorldAsync();
        var tag = Guid.NewGuid().ToString("N")[..8];
        var source = $"pilot_{tag}";
        var (_, key) = await PublishAttributeAsync(source);
        var person = await RecordJoinerAsync(source, "e-1", "00165", key, Department, Guid.NewGuid().ToString("N"));
        await LinkAsync(person, world.Beneficiary);
        var link = await ActiveLinkAsync(world.Beneficiary);
        var item = await ApprovedAsync(world, new SubmitItem(world.Beneficiary, world.ServiceAllowed, null, "Service", $"svc-{tag}", null));

        // The link no longer agrees with its audit records when the approved item is planned: blocked for a person.
        _linkIntegrity = new Distrusted(link);
        (await HandleAsync(world, await WorkflowEnvelopeAsync(item, ApprovalAuthorized.MessageType))).ShouldBe(MessageOutcome.Processed);
        (await PlannedAsync(item)).Item.ShouldSatisfyAllConditions(
            i => i.State.ShouldBe(ProvisioningState.Blocked), i => i.Problem.ShouldBe(nameof(BlockReason.LinkUnverified)), i => i.IntegrityProblem.ShouldBe("AuditMissing", "the check's code is kept (DL-120 h)"));
    }

    [Fact]
    public async Task TheCheckerSeesTheEvidenceTheMakerDoesNotAndEachReadIsAudited()
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        var source = $"pilot_{tag}";
        var (_, key) = await PublishAttributeAsync(source);
        var person = await RecordJoinerAsync(source, "e-1", "00166", key, Department, Guid.NewGuid().ToString("N"));
        var evidence = PersonLinkEvidenceSettings.Create([key, "not_registered"]);
        Guid proposed;
        await using (var scope = Links(LinkMaker, evidence))
        {
            var view = await scope.Service.ProposeAsync(person, $"ev-{tag}", "New joiner", LinkEvidence, Ct);
            view.HasEvidence.ShouldBeTrue();
            proposed = view.Id;
            (await Should.ThrowAsync<PersonLinkRefusedException>(() => scope.Service.EvidenceAsync(proposed, Ct))).Refusal.ShouldBe(PersonLinkRefusal.NotAllowed, "the maker may not decide");
        }

        await using (var scope = Links(LinkMaker, evidence, (LinkMaker, AccessActions.PeopleLink), (LinkMaker, AccessActions.PeopleApproveLink)))
        {
            (await Should.ThrowAsync<PersonLinkRefusedException>(() => scope.Service.EvidenceAsync(proposed, Ct))).Refusal.ShouldBe(PersonLinkRefusal.MakerCannotDecide);
        }

        await using (var scope = Links(LinkChecker, evidence))
        {
            var shown = (await scope.Service.EvidenceAsync(proposed, Ct)).ShouldNotBeNull();
            shown.ShouldSatisfyAllConditions(
                v => v.SignInId.ShouldBe($"ev-{tag}"),
                v => v.PersonId.ShouldBe(person),
                v => v.EvidenceNote.ShouldBe(LinkEvidence),
                v => v.Values.Select(x => (x.Key, x.Value, x.Current, x.Withheld)).ShouldBe([(key, Department, true, false), ("not_registered", (string?)null, false, true)]));
            (await scope.Service.EvidenceAsync(Guid.CreateVersion7(), Ct)).ShouldBeNull();
        }

        (await AuditCountAsync(person.ToString(), PersonLinkAuditActions.EvidenceRead, "Succeeded")).ShouldBe(1);
        await using (var scope = Links(LinkChecker, evidence))
        {
            await scope.Service.ApproveAsync(proposed, null, Ct);
            (await Should.ThrowAsync<PersonLinkRefusedException>(() => scope.Service.EvidenceAsync(proposed, Ct))).Refusal.ShouldBe(PersonLinkRefusal.NotProposed, "only for a waiting link");
        }

        // The proposal record carries the note's hash, and the stored note is the one recorded: the link is trusted.
        (await LinkIntegrity().ProblemAsync(proposed, Ct)).ShouldBeNull();
        (await AuditCountAsync(person.ToString(), PersonLinkAuditActions.Refused, "Denied")).ShouldBeGreaterThanOrEqualTo(3);
    }

    [Fact]
    public async Task ALinkRequestNeedsEvidenceAndTheDatabaseKeepsItUnchanged()
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        var source = $"pilot_{tag}";
        var (_, key) = await PublishAttributeAsync(source);
        var person = await RecordJoinerAsync(source, "e-1", "00167", key, Department, Guid.NewGuid().ToString("N"));
        var other = await RecordJoinerAsync(source, "e-2", "00171", key, Department, Guid.NewGuid().ToString("N"));
        Guid proposed;
        await using (var scope = Links(LinkMaker))
        {
            foreach (var bad in new[] { string.Empty, " padded", new string('n', PersonLinkEvidence.MaxLength + 1), "bell\u0007" })
            {
                (await Should.ThrowAsync<PersonLinkRefusedException>(() => scope.Service.ProposeAsync(person, $"nb-{tag}", "New joiner", bad, Ct))).Refusal.ShouldBe(PersonLinkRefusal.InvalidEvidence);
            }

            proposed = (await scope.Service.ProposeAsync(person, $"nb-{tag}", "New joiner", LinkEvidence, Ct)).Id;
        }

        var now = IsSqlServer ? "SYSDATETIMEOFFSET()" : "now()";
        foreach (var (sql, guard) in new[]
        {
            ($"UPDATE {IdentityTable("PersonLinkRequest")} SET {Col("EvidenceNote")} = 'changed' WHERE {Col("Id")} = '{proposed}'", "evidence notes are immutable"),
            ($"UPDATE {IdentityTable("PersonLinkRequest")} SET {Col("EvidenceNote")} = NULL WHERE {Col("Id")} = '{proposed}'", "evidence notes are immutable"),
            ($"INSERT INTO {IdentityTable("PersonLinkRequest")} ({Col("Id")}, {Col("PersonId")}, {Col("SignInId")}, {Col("Maker")}, {Col("Reason")}, {Col("ProposedAtUtc")}, {Col("State")}, "
                + $"{Col("CreatedAtUtc")}, {Col("CreatedBy")}, {Col("ModifiedAtUtc")}, {Col("ModifiedBy")}, {Col("Version")}) VALUES ('{Guid.CreateVersion7()}', '{other}', 'none-{tag}', 'a', 'r', {now}, 'Proposed', {now}, 'x', {now}, 'x', 1)",
                "says what the maker checked (DL-120)"),
            (InsertNote("'   '"), "says what the maker checked (DL-120)"),
            (InsertNote("'(erased: person anonymised)'"), "says what the maker checked (DL-120)"),
        })
        {
            (await Should.ThrowAsync<Exception>(() => db.ExecuteAsync(db.IdentityAppConnectionString, sql, Ct), sql)).Message.ShouldContain(guard, Case.Sensitive, sql);
        }

        // DL-120 h: a note of spaces only, or the erasure marker, is refused on insert on both engines.
        string InsertNote(string note) =>
            $"INSERT INTO {IdentityTable("PersonLinkRequest")} ({Col("Id")}, {Col("PersonId")}, {Col("SignInId")}, {Col("Maker")}, {Col("Reason")}, {Col("ProposedAtUtc")}, {Col("State")}, "
            + $"{Col("EvidenceNote")}, {Col("CreatedAtUtc")}, {Col("CreatedBy")}, {Col("ModifiedAtUtc")}, {Col("ModifiedBy")}, {Col("Version")}) "
            + $"VALUES ('{Guid.CreateVersion7()}', '{other}', 'none-{tag}', 'a', 'r', {now}, 'Proposed', {note}, {now}, 'x', {now}, 'x', 1)";
    }

    [Fact]
    public async Task NobodyProposesALinkForTheHrPersonTheyAreLinkedToThemselves()
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        var source = $"pilot_{tag}";
        var (_, key) = await PublishAttributeAsync(source);
        var person = await RecordJoinerAsync(source, "e-1", "00168", key, Department, Guid.NewGuid().ToString("N"));
        var own = $"own-{tag}";
        await LinkAsync(person, own);

        // Under their own linked sign-in id, the person proposes a second link for themselves: refused as the same person, and audited.
        await using (var scope = Links(own, (own, AccessActions.PeopleLink)))
        {
            (await Should.ThrowAsync<PersonLinkRefusedException>(() => scope.Service.ProposeAsync(person, $"second-{tag}", "Another me", LinkEvidence, Ct))).Refusal.ShouldBe(PersonLinkRefusal.SamePerson);
        }

        (await AuditCountAsync(person.ToString(), PersonLinkAuditActions.Refused, "Denied")).ShouldBe(1);
    }

    /// <summary>Approves a waiting link in the identity tables alone, as someone with only the Identity login could.</summary>
    private Task ApproveInTablesAsync(Guid request)
    {
        var now = IsSqlServer ? "SYSDATETIMEOFFSET()" : "now()";
        return db.ExecuteAsync(db.IdentityAppConnectionString,
            $"UPDATE {IdentityTable("PersonLinkRequest")} SET {Col("State")} = 'Approved', {Col("Checker")} = 'mallory', {Col("DecidedAtUtc")} = {now} WHERE {Col("Id")} = '{request}'", Ct);
    }

    /// <summary>The DL-120 check, answering that one link no longer agrees with its audit records.</summary>
    private sealed class Distrusted(Guid link) : IPersonLinkIntegrity
    {
        public Task<string?> ProblemAsync(Guid linkId, CancellationToken cancellationToken) => Task.FromResult(linkId == link ? "AuditMissing" : null);
    }
}
