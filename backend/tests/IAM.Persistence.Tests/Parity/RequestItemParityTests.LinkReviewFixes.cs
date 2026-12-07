using IAM.BuildingBlocks.Persistence;
using IAM.Modules.Administration.Contracts;
using IAM.Modules.Audit.Contracts;
using IAM.Modules.Audit.Infrastructure;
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
        // DL-120 j: exactly the migration's statements, so a change to them is tested too.
        var (off, on, backfill, shape) = IsSqlServer
            ? (IAM.Persistence.SqlServer.Migrations.Provisioning.LinkProblemRecorded.GuardOff, IAM.Persistence.SqlServer.Migrations.Provisioning.LinkProblemRecorded.GuardOn,
                IAM.Persistence.SqlServer.Migrations.Provisioning.LinkProblemRecorded.Backfill, IAM.Persistence.SqlServer.Migrations.Provisioning.LinkProblemRecorded.Shape)
            : (IAM.Persistence.PostgreSql.Migrations.Provisioning.LinkProblemRecorded.GuardOff, IAM.Persistence.PostgreSql.Migrations.Provisioning.LinkProblemRecorded.GuardOn,
                IAM.Persistence.PostgreSql.Migrations.Provisioning.LinkProblemRecorded.Backfill, IAM.Persistence.PostgreSql.Migrations.Provisioning.LinkProblemRecorded.Shape);
        var read = $"SELECT {Col("IntegrityProblem")} FROM {table} WHERE {Col("Id")} = '{item}';";
        var begin = IsSqlServer ? "BEGIN TRANSACTION;" : "BEGIN;";

        // Without the backfill the stricter shape can't be added over the old row.
        var without = $"{begin} ALTER TABLE {table} DROP CONSTRAINT {shapeName}; {insert} {shape}; ROLLBACK;";
        (await Should.ThrowAsync<Exception>(() => db.ExecuteAsync(db.MigratorConnectionString, without, Ct))).Message.ShouldContain(IsSqlServer ? "CK_ProvisioningItem_Shape" : "ck_provisioning_item_shape");

        var mode = IsSqlServer
            ? "SELECT CASE WHEN is_disabled = 0 THEN 'A' ELSE 'D' END FROM sys.triggers WHERE name = 'TR_ProvisioningItem_Guarded';"
            : "SELECT tgenabled::text FROM pg_trigger WHERE tgname = 'tr_provisioning_item_guarded';";
        (await db.ScalarAsync(db.MigratorConnectionString, $"{begin} {off} {on} {mode} ROLLBACK;", Ct))?.ToString().ShouldBe("A", "the guard fires always once it is back on");
        var with = $"{begin} ALTER TABLE {table} DROP CONSTRAINT {shapeName}; {insert} {off} {backfill} {on} {shape}; {read} ROLLBACK;";
        (await db.ScalarAsync(db.MigratorConnectionString, with, Ct))?.ToString().ShouldBe("Unrecorded");
        Convert.ToInt64(await db.ScalarAsync(db.MigratorConnectionString, $"SELECT COUNT(*) FROM {table} WHERE {Col("Id")} = '{item}'", Ct), System.Globalization.CultureInfo.InvariantCulture).ShouldBe(0, "rolled back");
    }

    [Fact]
    public async Task EveryGuardTriggerFiresAlways()
    {
        // DL-120 j: no guard is left switched off, or (PostgreSQL) firing only outside replica sessions.
        var (all, weak) = IsSqlServer
            ? ("SELECT COUNT(*) FROM sys.triggers WHERE parent_class = 1", "SELECT COUNT(*) FROM sys.triggers WHERE parent_class = 1 AND is_disabled = 1")
            : ("SELECT COUNT(*) FROM pg_trigger t JOIN pg_class c ON c.oid = t.tgrelid JOIN pg_namespace n ON n.oid = c.relnamespace WHERE NOT t.tgisinternal AND n.nspname NOT IN ('pg_catalog', 'information_schema')",
                "SELECT COUNT(*) FROM pg_trigger t JOIN pg_class c ON c.oid = t.tgrelid JOIN pg_namespace n ON n.oid = c.relnamespace WHERE NOT t.tgisinternal AND n.nspname NOT IN ('pg_catalog', 'information_schema') AND t.tgenabled <> 'A'");
        Convert.ToInt64(await db.ScalarAsync(db.MigratorConnectionString, all, Ct), System.Globalization.CultureInfo.InvariantCulture).ShouldBeGreaterThan(50, "the guards are there to check");
        Convert.ToInt64(await db.ScalarAsync(db.MigratorConnectionString, weak, Ct), System.Globalization.CultureInfo.InvariantCulture).ShouldBe(0);
    }

    [Fact]
    public async Task NoLoginInsertsAnAnonymisationRequestThatIsAlreadyDecided()
    {
        // DL-120 j (rule 4): an anonymisation request starts as Proposed; a decided one can't be written straight in, so one login can't
        // anonymise someone on its own.
        var tag = Guid.NewGuid().ToString("N")[..8];
        var source = $"pilot_{tag}";
        var (_, key) = await PublishAttributeAsync(source);
        var person = await RecordJoinerAsync(source, "e-1", "00199", key, Department, Guid.NewGuid().ToString("N"));
        var now = IsSqlServer ? "SYSDATETIMEOFFSET()" : "now()";
        var (yes, no) = IsSqlServer ? ("1", "0") : ("true", "false");
        string[] columns = ["Id", "PersonId", "Maker", "Reason", "ProposedAtUtc", "State", "Checker", "DecisionReason", "DecidedAtUtc", "LegalHoldCleared", "CreatedAtUtc", "CreatedBy", "ModifiedAtUtc", "ModifiedBy", "Version"];
        foreach (var (state, checker, decided, cleared) in new[] { ("Approved", "'b'", now, yes), ("Rejected", "'b'", now, no), ("Withdrawn", "'a'", now, no) })
        {
            var sql = $"INSERT INTO {IdentityTable("PersonAnonymisationRequest")} ({string.Join(", ", columns.Select(Col))}) "
                + $"VALUES ('{Guid.CreateVersion7()}', '{person}', 'a', 'r', {now}, '{state}', {checker}, 'd', {decided}, {cleared}, {now}, 'x', {now}, 'x', 1)";
            (await Should.ThrowAsync<Exception>(() => db.ExecuteAsync(db.IdentityAppConnectionString, sql, Ct), sql)).Message.ShouldContain("only a second person decides them (DL-120)", Case.Sensitive, sql);
        }

        // A proposal can still be written by SQL, but since the DL-122 review the portal never approves one its audit records don't back.
        // (The Identity login can still update its own row to Approved by SQL: the insert guard closes the one-statement path only, R-046.)
        var forged = Guid.CreateVersion7();
        await db.ExecuteAsync(db.IdentityAppConnectionString,
            $"INSERT INTO {IdentityTable("PersonAnonymisationRequest")} ({string.Join(", ", columns.Select(Col))}) "
            + $"VALUES ('{forged}', '{person}', 'pilot-anon-a', 'r', {now}, 'Proposed', NULL, NULL, NULL, {no}, {now}, 'x', {now}, 'x', 1)", Ct);
        await using var context = TestSupport.CreateIdentity(db.Provider, db.IdentityAppConnectionString, new AuditingSaveChangesInterceptor(TimeProvider.System, new FixedActor("pilot-anon-b")));
        var service = new PersonAnonymisationService(
            context,
            new AuditWriter(TestAudit.Keyring, TestSupport.ProviderFor(db.Provider), TimeProvider.System, new FixedActor("pilot-anon-b"), new AuditActionCatalog(PersonAnonymisationAuditActions.All.Select(a => new AuditActionRegistration(a)))),
            TimeProvider.System, TestSupport.ProviderFor(db.Provider), new FixedActor("pilot-anon-b"),
            new Grants(("pilot-anon-a", AccessActions.PeopleAnonymise), ("pilot-anon-b", AccessActions.PeopleApproveAnonymisation)), TestAudit.Trail(db));
        (await Should.ThrowAsync<AnonymisationRefusedException>(() => service.ApproveAsync(forged, true, null, Ct))).Refusal.ShouldBe(AnonymisationRefusal.ProposalUnproven);
        Convert.ToInt64(await db.ScalarAsync(db.IdentityAppConnectionString, $"SELECT COUNT(*) FROM {IdentityTable("Person")} WHERE {Col("Id")} = '{person}' AND {Col("AnonymisedByRequestId")} IS NULL", Ct), System.Globalization.CultureInfo.InvariantCulture)
            .ShouldBe(1, "nothing was anonymised");
    }

    [Fact]
    public async Task ANewNoteIsNeverTheErasureMarkerInAnyCase()
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        var source = $"pilot_{tag}";
        var (_, key) = await PublishAttributeAsync(source);
        var person = await RecordJoinerAsync(source, "e-1", "00200", key, Department, Guid.NewGuid().ToString("N"));
        var now = IsSqlServer ? "SYSDATETIMEOFFSET()" : "now()";
        var sql = $"INSERT INTO {IdentityTable("PersonLinkRequest")} ({Col("Id")}, {Col("PersonId")}, {Col("SignInId")}, {Col("Maker")}, {Col("Reason")}, {Col("EvidenceNote")}, {Col("ProposedAtUtc")}, {Col("State")}, "
            + $"{Col("CreatedAtUtc")}, {Col("CreatedBy")}, {Col("ModifiedAtUtc")}, {Col("ModifiedBy")}, {Col("Version")}) "
            + $"VALUES ('{Guid.CreateVersion7()}', '{person}', 'case-{tag}', 'a', 'r', '(Erased: Person Anonymised)', {now}, 'Proposed', {now}, 'x', {now}, 'x', 1)";
        (await Should.ThrowAsync<Exception>(() => db.ExecuteAsync(db.IdentityAppConnectionString, sql, Ct), sql)).Message.ShouldContain("says what the maker checked (DL-120)", Case.Sensitive, sql);
    }
}
