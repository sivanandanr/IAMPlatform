using IAM.Modules.Administration.Contracts;
using IAM.Modules.Audit.Contracts;
using IAM.Modules.Audit.Infrastructure;
using IAM.Modules.Identity.Application.People;
using IAM.Modules.Identity.Domain.People;
using IAM.Modules.Identity.Infrastructure.People;
using Microsoft.EntityFrameworkCore;
using Shouldly;

namespace IAM.Persistence.Tests.Parity;

/// <summary>
/// DL-120 h, after the independent reviews: what the link check does not catch (said, not hidden), that other events on a person never
/// make their link untrusted, that a person's former sign-in id and a maker and checker who are one person are refused, that sensitive
/// values are withheld from the evidence, and that anonymising the person erases the notes about them, once.
/// </summary>
public sealed partial class RequestItemParityTests
{
    [Fact]
    public async Task TheIdentityLoginAloneCanNoLongerForgeALinkTogetherWithMatchingAuditRecords()
    {
        // R-046, closed by P0-013b (DL-121): the Identity login can still write a link row, approve it and insert a proposal and an approval
        // record that agree with it, but it doesn't hold the audit key, so its records carry no valid proof and are no evidence.
        var tag = Guid.NewGuid().ToString("N")[..8];
        var source = $"pilot_{tag}";
        var (_, key) = await PublishAttributeAsync(source);
        var person = await RecordJoinerAsync(source, "e-1", "00181", key, Department, Guid.NewGuid().ToString("N"));
        var forged = Guid.CreateVersion7();
        var forgedCorrelation = Guid.NewGuid().ToString("N");
        var signIn = $"forge-{tag}";
        var now = IsSqlServer ? "SYSDATETIMEOFFSET()" : "now()";
        await db.ExecuteAsync(db.IdentityAppConnectionString,
            $"INSERT INTO {IdentityTable("PersonLinkRequest")} ({Col("Id")}, {Col("PersonId")}, {Col("SignInId")}, {Col("Maker")}, {Col("Reason")}, {Col("EvidenceNote")}, {Col("ProposedAtUtc")}, {Col("State")}, "
            + $"{Col("CreatedAtUtc")}, {Col("CreatedBy")}, {Col("ModifiedAtUtc")}, {Col("ModifiedBy")}, {Col("Version")}) VALUES ('{forged}', '{person}', '{signIn}', 'a', 'r', 'n', {now}, 'Proposed', {now}, 'x', {now}, 'x', 1)",
            Ct);
        await ApproveInTablesAsync(forged);
        (await LinkIntegrity().ProblemAsync(forged, Ct)).ShouldBe("AuditMissing", "the row alone is caught");

        await using (var connection = db.OpenConnection(db.IdentityAppConnectionString))
        await using (var tx = await connection.BeginTransactionAsync(Ct))
        {
            foreach (var (actor, action, state) in new[] { ("a", PersonLinkAuditActions.Proposed, "Proposed"), ("mallory", PersonLinkAuditActions.Approved, "Approved") })
            {
                var writer = new AuditWriter(TestAudit.Forger, TestSupport.ProviderFor(db.Provider), TimeProvider.System, new FixedActor(actor), new AuditActionCatalog(PersonLinkAuditActions.All.Select(a => new AuditActionRegistration(a))));
                await writer.AppendAsync(tx, new AuditEventRecord
                {
                    Action = action,
                    TargetType = PersonAuditActions.Target,
                    TargetId = person.ToString(),
                    Outcome = AuditOutcome.Succeeded,
                    OccurredAtUtc = DateTimeOffset.UtcNow,
                    CorrelationId = forgedCorrelation,
                    Payload =
                    [
                        Plain("requestId", forged.ToString()), Plain("signInId", signIn), Plain("maker", "a"), Plain("state", state), Plain("evidenceHash", PersonLinkEvidence.Hash("n")),
                    ],
                }, Ct);
            }

            await tx.CommitAsync(Ct);
        }

        (await LinkIntegrity().ProblemAsync(forged, Ct)).ShouldBe("AuditMissing", "records without a valid proof are no evidence (DL-121)");

        // An auditor still sees the forged records, as not intact.
        await using (var traces = Traces(Auditor))
        {
            var page = await traces.Service.ForCorrelationAsync(forgedCorrelation, null, 10, Ct);
            page.Entries.Count.ShouldBe(2);
            page.Entries.ShouldAllBe(e => !e.Intact);
        }

        // And records a forger adds to a genuine link, a second proposal and approval naming it, no longer make it untrusted.
        var genuineSignIn = $"genuine-{tag}";
        var other = await RecordJoinerAsync(source, "e-2", "00186", key, Department, Guid.NewGuid().ToString("N"));
        await LinkAsync(other, genuineSignIn);
        var genuine = await ActiveLinkAsync(genuineSignIn);
        (await LinkIntegrity().ProblemAsync(genuine, Ct)).ShouldBeNull();
        await using (var connection = db.OpenConnection(db.IdentityAppConnectionString))
        await using (var tx = await connection.BeginTransactionAsync(Ct))
        {
            foreach (var (actor, action, state) in new[] { ("a", PersonLinkAuditActions.Proposed, "Proposed"), ("mallory", PersonLinkAuditActions.Approved, "Approved") })
            {
                var writer = new AuditWriter(TestAudit.Forger, TestSupport.ProviderFor(db.Provider), TimeProvider.System, new FixedActor(actor), new AuditActionCatalog(PersonLinkAuditActions.All.Select(a => new AuditActionRegistration(a))));
                await writer.AppendAsync(tx, new AuditEventRecord
                {
                    Action = action,
                    TargetType = PersonAuditActions.Target,
                    TargetId = other.ToString(),
                    Outcome = AuditOutcome.Succeeded,
                    OccurredAtUtc = DateTimeOffset.UtcNow,
                    CorrelationId = Guid.NewGuid().ToString("N"),
                    Payload = [Plain("requestId", genuine.ToString()), Plain("signInId", genuineSignIn), Plain("maker", "a"), Plain("state", state)],
                }, Ct);
            }

            await tx.CommitAsync(Ct);
        }

        (await LinkIntegrity().ProblemAsync(genuine, Ct)).ShouldBeNull("R-046: a module login can no longer make a genuine link untrusted by adding records (DL-121)");
    }

    [Fact]
    public async Task OtherEventsOnThePersonNeverMakeTheirLinkUntrusted()
    {
        // DL-120 h: refusals anyone with the link permission can cause, evidence reads and HR events are not the link's decision records,
        // so however many there are, the link is still judged by its own records.
        var tag = Guid.NewGuid().ToString("N")[..8];
        var source = $"pilot_{tag}";
        var (_, key) = await PublishAttributeAsync(source);
        var person = await RecordJoinerAsync(source, "e-1", "00182", key, Department, Guid.NewGuid().ToString("N"));
        await LinkAsync(person, $"many-{tag}");
        var link = await ActiveLinkAsync($"many-{tag}");
        await using (var scope = Links(LinkMaker))
        {
            for (var i = 0; i < PersonLinkIntegrityCheck.MaxAuditEvents + 10; i++)
            {
                (await Should.ThrowAsync<PersonLinkRefusedException>(() => scope.Service.ProposeAsync(person, $"again-{tag}-{i}", "Again", LinkEvidence, Ct)))
                    .Refusal.ShouldBe(PersonLinkRefusal.PersonAlreadyLinked);
            }
        }

        (await AuditCountAsync(person.ToString(), PersonLinkAuditActions.Refused, "Denied")).ShouldBe(PersonLinkIntegrityCheck.MaxAuditEvents + 10);
        (await LinkIntegrity().ProblemAsync(link, Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task APersonsFormerSignInIdAndAMakerAndCheckerWhoAreOnePersonAreRefused()
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        var source = $"pilot_{tag}";
        var (_, key) = await PublishAttributeAsync(source);
        var person = await RecordJoinerAsync(source, "e-1", "00183", key, Department, Guid.NewGuid().ToString("N"));

        // The person's link to their old sign-in id was ended; under it they may not propose, read or approve their own new link.
        var old = $"old-{tag}";
        await LinkAsync(person, old);
        await EndLinkAsync(await ActiveLinkAsync(old));
        Guid proposed;
        await using (var scope = Links(LinkMaker))
        {
            proposed = (await scope.Service.ProposeAsync(person, $"new-{tag}", "Moved to a new sign-in id", LinkEvidence, Ct)).Id;
        }

        await using (var scope = Links(old, (old, AccessActions.PeopleLink), (old, AccessActions.PeopleApproveLink)))
        {
            (await Should.ThrowAsync<PersonLinkRefusedException>(() => scope.Service.EvidenceAsync(proposed, Ct))).Refusal.ShouldBe(PersonLinkRefusal.SamePerson);
            (await Should.ThrowAsync<PersonLinkRefusedException>(() => scope.Service.ApproveAsync(proposed, null, Ct))).Refusal.ShouldBe(PersonLinkRefusal.SamePerson);
            (await Should.ThrowAsync<PersonLinkRefusedException>(() => scope.Service.RejectAsync(proposed, "No", Ct))).Refusal.ShouldBe(PersonLinkRefusal.SamePerson);
        }

        (await AuditCountAsync(person.ToString(), PersonLinkAuditActions.Refused, "Denied")).ShouldBe(3);

        // Two sign-in ids that were both linked to one HR person are that person: one proposes, the other may not decide.
        var other = await RecordJoinerAsync(source, "e-2", "00184", key, Department, Guid.NewGuid().ToString("N"));
        var subject = await RecordJoinerAsync(source, "e-3", "00185", key, Department, Guid.NewGuid().ToString("N"));
        var (makerAlt, checkerAlt) = ($"mk-{tag}", $"ck-{tag}");
        await LinkAsync(other, makerAlt);
        await EndLinkAsync(await ActiveLinkAsync(makerAlt));
        await LinkAsync(other, checkerAlt);
        Guid second;
        await using (var scope = Links(makerAlt, (makerAlt, AccessActions.PeopleLink)))
        {
            second = (await scope.Service.ProposeAsync(subject, $"s-{tag}", "New joiner", LinkEvidence, Ct)).Id;
        }

        await using (var scope = Links(checkerAlt, (checkerAlt, AccessActions.PeopleApproveLink), (makerAlt, AccessActions.PeopleLink)))
        {
            (await Should.ThrowAsync<PersonLinkRefusedException>(() => scope.Service.ApproveAsync(second, null, Ct))).Refusal.ShouldBe(PersonLinkRefusal.SamePerson);
            (await Should.ThrowAsync<PersonLinkRefusedException>(() => scope.Service.EvidenceAsync(second, Ct))).Refusal.ShouldBe(PersonLinkRefusal.SamePerson);
        }

        // Someone else decides it.
        await using (var scope = Links(LinkChecker, (LinkChecker, AccessActions.PeopleApproveLink), (makerAlt, AccessActions.PeopleLink)))
        {
            (await scope.Service.ApproveAsync(second, null, Ct)).State.ShouldBe("Approved");
        }
    }

    [Fact]
    public async Task AnUnknownRequestRefusedForWantOfPermissionIsAuditedToo()
    {
        var stranger = $"stranger-{Guid.NewGuid().ToString("N")[..8]}";
        var unknown = Guid.CreateVersion7();
        await using (var scope = Links(stranger, (stranger, AccessActions.PeopleLink)))
        {
            (await Should.ThrowAsync<PersonLinkRefusedException>(() => scope.Service.EvidenceAsync(unknown, Ct))).Refusal.ShouldBe(PersonLinkRefusal.NotAllowed);
        }

        await using var audit = TestSupport.CreateAudit(db.Provider, db.AuditAppConnectionString);
        (await audit.Events.AsNoTracking().CountAsync(e => e.Action == PersonLinkAuditActions.Refused && e.TargetType == PersonLinkAuditActions.RequestTarget
            && e.TargetId == unknown.ToString() && e.ActorId == stranger && e.Outcome == "Denied", Ct)).ShouldBe(1);
    }

    [Fact]
    public async Task ASensitiveValueIsWithheldFromTheEvidence()
    {
        // DL-120 h (rule 9): the sensitivity is read as published now, and only Public and Internal values are shown. HR stores no Confidential
        // value yet (DL-030), so a Confidential key listed by the deployment is named and withheld, never read.
        var tag = Guid.NewGuid().ToString("N")[..8];
        var source = $"pilot_{tag}";
        var (_, key) = await PublishAttributeAsync(source);
        var (_, secret) = await PublishAttributeAsync(source, "Confidential");
        var person = await RecordJoinerAsync(source, "e-1", "00186", key, Department, Guid.NewGuid().ToString("N"));
        var evidence = PersonLinkEvidenceSettings.Create([key, secret]);
        Guid proposed;
        await using (var scope = Links(LinkMaker, evidence))
        {
            proposed = (await scope.Service.ProposeAsync(person, $"sv-{tag}", "New joiner", LinkEvidence, Ct)).Id;
        }

        await using (var scope = Links(LinkChecker, evidence))
        {
            var shown = (await scope.Service.EvidenceAsync(proposed, Ct)).ShouldNotBeNull();
            shown.Values.Select(v => (v.Key, v.Value, v.Withheld)).ShouldBe([(key, Department, false), (secret, (string?)null, true)]);
        }

        await using var audit = TestSupport.CreateAudit(db.Provider, db.AuditAppConnectionString);
        (await audit.Events.AsNoTracking().CountAsync(e => e.Action == PersonLinkAuditActions.EvidenceRead && e.TargetId == person.ToString()
            && e.PayloadCanonical.Contains("\"valuesWithheld\":\"1\""), Ct)).ShouldBe(1);
    }

    [Fact]
    public async Task AnonymisingThePersonErasesTheirLinkNotesOnceAndNothingElseChangesANote()
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        var source = $"pilot_{tag}";
        var (_, key) = await PublishAttributeAsync(source);
        var leaver = await RecordJoinerAsync(source, "e-1", "00187", key, Department, Guid.NewGuid().ToString("N"));
        var stays = await RecordJoinerAsync(source, "e-2", "00188", key, Department, Guid.NewGuid().ToString("N"));
        await LinkAsync(leaver, $"lv-{tag}");
        await LinkAsync(stays, $"st-{tag}");
        var leaverLink = await ActiveLinkAsync($"lv-{tag}");
        var staysLink = await ActiveLinkAsync($"st-{tag}");

        // Before anonymisation nobody may write the marker, and a decided note never changes.
        var marker = PersonLinkEvidence.Erased.Replace("'", "''", StringComparison.Ordinal);
        foreach (var (id, value) in new[] { (leaverLink, marker), (staysLink, marker), (staysLink, "changed") })
        {
            var sql = $"UPDATE {IdentityTable("PersonLinkRequest")} SET {Col("EvidenceNote")} = '{value}' WHERE {Col("Id")} = '{id}'";
            (await Should.ThrowAsync<Exception>(() => db.ExecuteAsync(db.IdentityAppConnectionString, sql, Ct), sql)).Message.ShouldContain("DL-120)", Case.Sensitive, sql);
        }

        await AnonymiseAsync(leaver);
        await using (var identity = TestSupport.CreateIdentity(db.Provider, db.IdentityAppConnectionString))
        {
            (await identity.PersonLinkRequests.AsNoTracking().SingleAsync(l => l.Id == leaverLink, Ct)).EvidenceNote.ShouldBe(PersonLinkEvidence.Erased);
            (await identity.PersonLinkRequests.AsNoTracking().SingleAsync(l => l.Id == staysLink, Ct)).EvidenceNote.ShouldBe(LinkEvidence, "only the anonymised person's notes");
        }

        await using (var audit = TestSupport.CreateAudit(db.Provider, db.AuditAppConnectionString))
        {
            (await audit.Events.AsNoTracking().CountAsync(e => e.Action == PersonAnonymisationAuditActions.Approved && e.TargetId == leaver.ToString()
                && e.PayloadCanonical.Contains("\"notesErased\":\"1\""), Ct)).ShouldBe(1);
        }

        // Once erased, the note stays erased: nothing writes another value over the marker.
        var back = $"UPDATE {IdentityTable("PersonLinkRequest")} SET {Col("EvidenceNote")} = 'restored' WHERE {Col("Id")} = '{leaverLink}'";
        (await Should.ThrowAsync<Exception>(() => db.ExecuteAsync(db.IdentityAppConnectionString, back, Ct), back)).Message.ShouldContain("DL-120)", Case.Sensitive, back);
        (await LinkIntegrity().ProblemAsync(leaverLink, Ct)).ShouldNotBeNull("an anonymised person's link is never trusted");
    }

    private static AuditPayloadField Plain(string name, string value) => new(name, value, AuditFieldClass.Plain);
}
