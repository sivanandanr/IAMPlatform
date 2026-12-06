using IAM.Modules.Administration.Contracts;
using IAM.Modules.Identity.Application.People;
using IAM.Modules.Identity.Domain.People;
using IAM.Modules.Identity.Infrastructure.People;
using Shouldly;

namespace IAM.Persistence.Tests.Parity;

/// <summary>
/// DL-120 i, after the re-reviews of DL-120 h: an anonymised person's links can still be ended and their pending requests closed, the
/// link check says why (not tampering), nobody links or decides about their own other sign-in id, and a database with items blocked
/// before DL-120 h still upgrades.
/// </summary>
public sealed partial class RequestItemParityTests
{
    [Fact]
    public async Task AnAnonymisedPersonsLinksCanStillBeEndedAndTheirPendingRequestClosed()
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        var source = $"pilot_{tag}";
        var (_, key) = await PublishAttributeAsync(source);
        var linked = await RecordJoinerAsync(source, "e-1", "00191", key, Department, Guid.NewGuid().ToString("N"));
        var pending = await RecordJoinerAsync(source, "e-2", "00192", key, Department, Guid.NewGuid().ToString("N"));
        var withdrawn = await RecordJoinerAsync(source, "e-3", "00193", key, Department, Guid.NewGuid().ToString("N"));
        var (signIn, pendingSignIn, withdrawnSignIn) = ($"an-{tag}", $"ap-{tag}", $"aw-{tag}");
        await LinkAsync(linked, signIn);
        var link = await ActiveLinkAsync(signIn);
        Guid toReject;
        Guid toWithdraw;
        await using (var scope = Links(LinkMaker))
        {
            toReject = (await scope.Service.ProposeAsync(pending, pendingSignIn, "New joiner", LinkEvidence, Ct)).Id;
            toWithdraw = (await scope.Service.ProposeAsync(withdrawn, withdrawnSignIn, "New joiner", LinkEvidence, Ct)).Id;
        }

        await AnonymiseAsync(linked);
        await AnonymiseAsync(pending);
        await AnonymiseAsync(withdrawn);

        // The link is never trusted again, and the check says why rather than calling the erasure tampering.
        (await LinkIntegrity().ProblemAsync(link, Ct)).ShouldBe("PersonAnonymised");
        PersonLinkIntegrityCheck.TamperCodes.ShouldNotContain("PersonAnonymised");

        await using (var scope = Links(LinkChecker))
        {
            (await scope.Service.FindAsync(toReject, Ct)).ShouldNotBeNull().State.ShouldBe("Proposed");
            (await Should.ThrowAsync<PersonLinkRefusedException>(() => scope.Service.EvidenceAsync(toReject, Ct))).Refusal.ShouldBe(PersonLinkRefusal.PersonAnonymised);
            (await Should.ThrowAsync<PersonLinkRefusedException>(() => scope.Service.ApproveAsync(toReject, null, Ct))).Refusal.ShouldBe(PersonLinkRefusal.PersonAnonymised);
            (await scope.Service.RejectAsync(toReject, "Person anonymised", Ct)).State.ShouldBe("Rejected");
        }

        await using (var scope = Links(LinkMaker))
        {
            (await scope.Service.WithdrawAsync(toWithdraw, "Person anonymised", Ct)).State.ShouldBe("Withdrawn");
        }

        // The link is ended with two people, and the sign-in ids are free for their real owners.
        await EndLinkAsync(link);
        var owner = await RecordJoinerAsync(source, "e-4", "00194", key, Department, Guid.NewGuid().ToString("N"));
        await LinkAsync(owner, signIn);
        var second = await RecordJoinerAsync(source, "e-5", "00195", key, Department, Guid.NewGuid().ToString("N"));
        await LinkAsync(second, pendingSignIn);
    }

    [Fact]
    public async Task NobodyLinksOrDecidesAboutTheirOwnOtherSignInId()
    {
        // DL-120 i: a maker and a checker each have a sign-in id in force and another whose link to the same HR person was ended (so it
        // is free). Neither may propose, read, approve or reject a link of that other sign-in id to anyone.
        var tag = Guid.NewGuid().ToString("N")[..8];
        var source = $"pilot_{tag}";
        var (_, key) = await PublishAttributeAsync(source);
        var makerPerson = await RecordJoinerAsync(source, "e-1", "00196", key, Department, Guid.NewGuid().ToString("N"));
        var checkerPerson = await RecordJoinerAsync(source, "e-2", "00197", key, Department, Guid.NewGuid().ToString("N"));
        var subject = await RecordJoinerAsync(source, "e-3", "00198", key, Department, Guid.NewGuid().ToString("N"));
        var (maker, makerAlt, checker, checkerAlt) = ($"mm-{tag}", $"ma-{tag}", $"cm-{tag}", $"ca-{tag}");
        await LinkAsync(makerPerson, makerAlt);
        await EndLinkAsync(await ActiveLinkAsync(makerAlt));
        await LinkAsync(makerPerson, maker);
        await LinkAsync(checkerPerson, checkerAlt);
        await EndLinkAsync(await ActiveLinkAsync(checkerAlt));
        await LinkAsync(checkerPerson, checker);

        await using (var scope = Links(maker, (maker, AccessActions.PeopleLink)))
        {
            (await Should.ThrowAsync<PersonLinkRefusedException>(() => scope.Service.ProposeAsync(subject, makerAlt, "Mine", LinkEvidence, Ct))).Refusal.ShouldBe(PersonLinkRefusal.SamePerson);
        }

        Guid proposed;
        await using (var scope = Links(LinkMaker))
        {
            proposed = (await scope.Service.ProposeAsync(subject, checkerAlt, "New joiner", LinkEvidence, Ct)).Id;
        }

        await using (var scope = Links(checker, (checker, AccessActions.PeopleApproveLink), (LinkMaker, AccessActions.PeopleLink)))
        {
            (await Should.ThrowAsync<PersonLinkRefusedException>(() => scope.Service.EvidenceAsync(proposed, Ct))).Refusal.ShouldBe(PersonLinkRefusal.SamePerson);
            (await Should.ThrowAsync<PersonLinkRefusedException>(() => scope.Service.ApproveAsync(proposed, null, Ct))).Refusal.ShouldBe(PersonLinkRefusal.SamePerson);
            (await Should.ThrowAsync<PersonLinkRefusedException>(() => scope.Service.RejectAsync(proposed, "No", Ct))).Refusal.ShouldBe(PersonLinkRefusal.SamePerson);
        }

        // Someone who is not them decides it.
        await using (var scope = Links(LinkChecker))
        {
            (await scope.Service.ApproveAsync(proposed, null, Ct)).State.ShouldBe("Approved");
        }
    }

    [Fact]
    public async Task ADatabaseWithAnItemBlockedBeforeTheProblemCodeStillUpgrades()
    {
        // DL-120 i: an item blocked as LinkUnverified before DL-120 h has no problem code. The migration's backfill gives it a fixed code
        // so its stricter shape can be added. Run in one transaction and rolled back, so the database is left as it was.
        var item = Guid.CreateVersion7();
        var shapeName = IsSqlServer ? "[CK_ProvisioningItem_Shape]" : "ck_provisioning_item_shape";
        var table = IsSqlServer ? "[provisioning].[ProvisioningItem]" : "provisioning.provisioning_item";
        var now = IsSqlServer ? "SYSDATETIMEOFFSET()" : "now()";
        string[] columns = ["Id", "Basis", "ApprovalActions", "State", "Problem", "ReceivedAtUtc", "Attempts", "UndoAttempts", "Postponements", "CreatedAtUtc", "CreatedBy", "ModifiedAtUtc", "ModifiedBy", "Version"];
        var insert = $"INSERT INTO {table} ({string.Join(", ", columns.Select(Col))}) VALUES ('{item}', 'Approval', 1, 'Blocked', 'LinkUnverified', {now}, 0, 0, 0, {now}, 't', {now}, 't', 1);";
        var (off, on, backfill, shape) = IsSqlServer
            ? ("DISABLE TRIGGER [provisioning].[TR_ProvisioningItem_Guarded] ON [provisioning].[ProvisioningItem];",
                "ENABLE TRIGGER [provisioning].[TR_ProvisioningItem_Guarded] ON [provisioning].[ProvisioningItem];",
                IAM.Persistence.SqlServer.Migrations.Provisioning.LinkProblemRecorded.Backfill, IAM.Persistence.SqlServer.Migrations.Provisioning.LinkProblemRecorded.Shape)
            : ("ALTER TABLE provisioning.provisioning_item DISABLE TRIGGER tr_provisioning_item_guarded;",
                "ALTER TABLE provisioning.provisioning_item ENABLE TRIGGER tr_provisioning_item_guarded;",
                IAM.Persistence.PostgreSql.Migrations.Provisioning.LinkProblemRecorded.Backfill, IAM.Persistence.PostgreSql.Migrations.Provisioning.LinkProblemRecorded.Shape);
        var read = $"SELECT {Col("IntegrityProblem")} FROM {table} WHERE {Col("Id")} = '{item}';";
        var begin = IsSqlServer ? "BEGIN TRANSACTION;" : "BEGIN;";

        // Without the backfill the stricter shape can't be added over the old row.
        var without = $"{begin} ALTER TABLE {table} DROP CONSTRAINT {shapeName}; {insert} {shape}; ROLLBACK;";
        (await Should.ThrowAsync<Exception>(() => db.ExecuteAsync(db.MigratorConnectionString, without, Ct))).Message.ShouldContain(IsSqlServer ? "CK_ProvisioningItem_Shape" : "ck_provisioning_item_shape");

        var with = $"{begin} ALTER TABLE {table} DROP CONSTRAINT {shapeName}; {insert} {off} {backfill} {on} {shape}; {read} ROLLBACK;";
        (await db.ScalarAsync(db.MigratorConnectionString, with, Ct))?.ToString().ShouldBe("Unrecorded");
        Convert.ToInt64(await db.ScalarAsync(db.MigratorConnectionString, $"SELECT COUNT(*) FROM {table} WHERE {Col("Id")} = '{item}'", Ct), System.Globalization.CultureInfo.InvariantCulture).ShouldBe(0, "rolled back");
    }
}
