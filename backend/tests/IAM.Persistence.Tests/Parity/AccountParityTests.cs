using System.Globalization;
using IAM.BuildingBlocks.Persistence;
using IAM.BuildingBlocks.Security;
using IAM.Modules.Account.Application.Accounts;
using IAM.Modules.Account.Contracts;
using IAM.Modules.Account.Domain.Accounts;
using IAM.Modules.Account.Infrastructure.Accounts;
using IAM.Modules.Account.Infrastructure.Persistence;
using IAM.Modules.Audit.Contracts;
using IAM.Modules.Audit.Infrastructure;
using IAM.Modules.Catalog.Contracts;
using IAM.Modules.Identity.Contracts;
using IAM.Modules.Provisioning.Contracts;
using Microsoft.EntityFrameworkCore;
using Shouldly;

namespace IAM.Persistence.Tests.Parity;

/// <summary>
/// Stage 8 slice 2 account behaviour that must be identical on SQL Server and PostgreSQL (DL-089, spec v3.2 §3.1 to §3.3):
/// existing accounts are linked by two people, one live Primary per person, unique live names and target ids, naming rules
/// activated by a second person and evaluated fail-closed, and the database refuses the same things by SQL.
/// </summary>
[Collection(ParityDatabaseGroup.Name)]
[Trait("Category", "DatabaseParity")]
public sealed class AccountParityTests(ParityDatabase db)
{
    private const string Admin = "acct-admin";
    private const string Checker = "acct-checker";
    private static readonly Guid InactiveApp = Guid.Parse("0193b000-0000-7000-8000-000000000001");

    private static readonly FakePermissions DefaultPermissions = new(
        (Admin, AccountAuditActions.ManageAction),
        (Admin, AccountAuditActions.ReadAction),
        (Checker, AccountAuditActions.ApproveAction),
        (Checker, AccountAuditActions.ReadAction),
        ("ana", AccountAuditActions.ApproveAction));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private bool IsSqlServer => db.Provider == DatabaseProvider.SqlServer;

    [Fact]
    public async Task TheMigrationAppliesOnce()
    {
        db.AccountFirstRunApplied[0].ShouldEndWith("_Accounts");
        db.AccountFirstRunApplied.Count.ShouldBe(IsSqlServer ? 9 : 8, "SQL Server has the hyphen fix (DL-091)");
        db.AccountFirstRunApplied[^1].ShouldEndWith("_AccountCreatedNowWindow");
        db.AccountSecondRunPending.ShouldBeEmpty();
        var tables = IsSqlServer
            ? "SELECT STRING_AGG(TABLE_NAME, ',') FROM INFORMATION_SCHEMA.TABLES WHERE TABLE_SCHEMA = 'account'"
            : "SELECT string_agg(table_name, ',') FROM information_schema.tables WHERE table_schema = 'account'";
        string[] expected = IsSqlServer
            ? ["Account", "AccountLinkRequest", "AccountReview", "NamingRule", "NamingRuleChangeRequest", "NamingRuleVersion", "__EFMigrationsHistory"]
            : ["__ef_migrations_history", "account", "account_link_request", "account_review", "naming_rule", "naming_rule_change_request", "naming_rule_version"];
        ((string)(await db.ScalarAsync(db.MigratorConnectionString, tables, Ct))!).Split(',').Order(StringComparer.Ordinal).ShouldBe(expected.Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public async Task AnExistingAccountIsLinkedByASecondPersonAndStaysUnverified()
    {
        var app = Guid.CreateVersion7();
        var name = NewName("ana");
        var proposed = await ProposeAsync(app, "Primary", name, "ana");
        proposed.State.ShouldBe("Proposed");

        await using (var scope = Service(Admin))
        {
            (await Should.ThrowAsync<AccountRefusedException>(() => scope.Service.ApproveLinkAsync(proposed.Id, null, Ct))).Refusal.ShouldBe(AccountRefusal.MakerCannotDecide);
        }

        await using (var scope = Service("ana"))
        {
            (await Should.ThrowAsync<AccountRefusedException>(() => scope.Service.ApproveLinkAsync(proposed.Id, null, Ct))).Refusal.ShouldBe(AccountRefusal.OwnerCannotDecide);
        }

        var approved = await ApproveAsync(proposed.Id);
        approved.State.ShouldBe("Approved");
        var accountId = approved.AccountId.ShouldNotBeNull();

        await using (var scope = Service(Admin))
        {
            var account = (await scope.Service.FindAccountAsync(accountId, Ct)).ShouldNotBeNull();
            account.ShouldBe(new AccountView(accountId, app, "Primary", name, "CN=" + name, "ana", "Active", "Linked", proposed.Id, false));
            (await scope.Service.ListAccountsAsync(app, "ana", Ct)).ShouldHaveSingleItem().Id.ShouldBe(accountId);
        }

        await using (var context = Context(Admin))
        {
            var record = (await new AccountDirectory(context).FindAsync(accountId, Ct)).ShouldNotBeNull();
            record.Verified.ShouldBeFalse();
            (await new AccountDirectory(context).ForOwnerAsync(app, "ana", Ct)).ShouldHaveSingleItem();
        }

        (await AuditCountAsync(proposed.Id, AccountAuditActions.LinkProposed, "Succeeded")).ShouldBe(1);
        (await AuditCountAsync(proposed.Id, AccountAuditActions.LinkApproved, "Succeeded")).ShouldBe(1);
        (await AuditCountAsync(proposed.Id, AccountAuditActions.LinkRefused, "Denied")).ShouldBe(2);
    }

    [Fact]
    public async Task NamesWithHyphensDotsAndUnderscoresAreAccepted()
    {
        var app = Guid.CreateVersion7();
        var name = $"ana-lim_x.{Guid.NewGuid().ToString("N")[..6]}";
        var linked = await ApproveAsync((await ProposeAsync(app, "Primary", name, "hy-" + name)).Id);
        await using var scope = Service(Admin);
        (await scope.Service.FindAccountAsync(linked.AccountId!.Value, Ct)).ShouldNotBeNull().Name.ShouldBe(name);
    }

    [Fact]
    public async Task OnePrimaryPerPersonAndUniqueNamesAndTargets()
    {
        var app = Guid.CreateVersion7();
        var name = NewName("bo");
        await ApproveAsync((await ProposeAsync(app, "Primary", name, "bo")).Id);

        await using var scope = Service(Admin);
        (await Should.ThrowAsync<AccountRefusedException>(() => scope.Service.ProposeLinkAsync(app, "Primary", NewName("bo2"), "CN=other", "bo", "Second", Ct)))
            .Refusal.ShouldBe(AccountRefusal.PrimaryExists);
        (await Should.ThrowAsync<AccountRefusedException>(() => scope.Service.ProposeLinkAsync(app, "Secondary", name.ToUpperInvariant(), "CN=other2", "bo", "Admin", Ct)))
            .Refusal.ShouldBe(AccountRefusal.NameInUse, "another spelling of the same name");
        (await Should.ThrowAsync<AccountRefusedException>(() => scope.Service.ProposeLinkAsync(app, "Secondary", NewName("bo-adm"), "CN=" + name, "bo", "Admin", Ct)))
            .Refusal.ShouldBe(AccountRefusal.TargetInUse);

        // Several other accounts are fine; the same name pending twice is not.
        var secondary = await scope.Service.ProposeLinkAsync(app, "Secondary", NewName("bo-adm"), "CN=bo-adm", "bo", "Admin account", Ct);
        (await Should.ThrowAsync<AccountRefusedException>(() => scope.Service.ProposeLinkAsync(app, "Service", secondary.Name, "CN=svc", "bo", "Same name", Ct)))
            .Refusal.ShouldBe(AccountRefusal.AlreadyPending);
        (await Should.ThrowAsync<AccountRefusedException>(() => scope.Service.ProposeLinkAsync(InactiveApp, "Primary", NewName("x"), "CN=x", "x", "Inactive", Ct)))
            .Refusal.ShouldBe(AccountRefusal.ApplicationNotActive);
    }

    [Fact]
    public async Task TwoPendingLinksForOnePrimaryCanNotBothBeApproved()
    {
        // Two link requests for the same person proposed before either is approved: the second approval finds the first account.
        var app = Guid.CreateVersion7();
        var first = await ProposeAsync(app, "Primary", NewName("cy"), "cy");
        var second = await ProposeAsync(app, "Primary", NewName("cy-b"), "cy");
        await ApproveAsync(first.Id);
        await using var scope = Service(Checker);
        (await Should.ThrowAsync<AccountRefusedException>(() => scope.Service.ApproveLinkAsync(second.Id, null, Ct))).Refusal.ShouldBe(AccountRefusal.PrimaryExists);
    }

    [Fact]
    public async Task TheDatabaseRefusesAccountsNoApprovedLinkNamesAndAnyChangeToWhoOwnsThem()
    {
        var app = Guid.CreateVersion7();
        var linked = await ApproveAsync((await ProposeAsync(app, "Secondary", NewName("dee"), "dee")).Id);
        var accountId = linked.AccountId!.Value;
        var pending = await ProposeAsync(app, "Primary", NewName("eve"), "eve");

        foreach (var login in Logins)
        {
            foreach (var sql in new[]
            {
                AccountInsert(app, pending.Id, pending.Name, "eve", "Primary"),
                AccountInsert(app, linked.Id, "other.name", "dee", "Secondary"),
                $"UPDATE {Table("Account")} SET {Col("Owner")} = 'mallory' WHERE {Col("Id")} = '{accountId}'",
                $"UPDATE {Table("Account")} SET {Col("Type")} = 'Primary' WHERE {Col("Id")} = '{accountId}'",
                $"UPDATE {Table("Account")} SET {Col("NameKey")} = 'x' WHERE {Col("Id")} = '{accountId}'",
                $"DELETE FROM {Table("Account")} WHERE {Col("Id")} = '{accountId}'",
                $"UPDATE {Table("AccountLinkRequest")} SET {Col("Checker")} = 'someone' WHERE {Col("Id")} = '{linked.Id}'",
                $"UPDATE {Table("AccountLinkRequest")} SET {Col("Owner")} = 'mallory' WHERE {Col("Id")} = '{pending.Id}'",
                $"DELETE FROM {Table("AccountLinkRequest")} WHERE {Col("Id")} = '{pending.Id}'",
            })
            {
                (await Should.ThrowAsync<Exception>(() => db.ExecuteAsync(login, sql, Ct), sql)).Message.ShouldNotBeNullOrEmpty();
            }
        }

        // The owner approving their own link is refused by the request's own CHECK.
        (await Should.ThrowAsync<Exception>(() => db.ExecuteAsync(
            db.AccountAppConnectionString,
            $"UPDATE {Table("AccountLinkRequest")} SET {Col("State")} = 'Approved', {Col("Checker")} = 'eve', {Col("DecidedAtUtc")} = '2026-11-16T00:00:00+00:00' WHERE {Col("Id")} = '{pending.Id}'",
            Ct))).Message.ShouldMatch("(?i)(check|constraint)");

        if (!IsSqlServer)
        {
            foreach (var table in new[] { "account", "account_link_request", "naming_rule", "naming_rule_version", "naming_rule_change_request" })
            {
                (await Should.ThrowAsync<Exception>(() => db.ExecuteAsync(db.MigratorConnectionString, $"TRUNCATE account.{table} CASCADE", Ct), table)).Message.ShouldMatch("(?i)DL-089");
            }
        }
    }

    [Fact]
    public async Task ANamingRuleIsActivatedByASecondPersonAndNamesAccountsFailClosed()
    {
        var app = Guid.CreateVersion7();
        await using (var scope = Service(Admin))
        {
            (await Should.ThrowAsync<AccountRefusedException>(() => scope.Service.SetNamingDraftAsync(app, "Primary", null, [Part("unpublished_attr")], 30, Ct)))
                .Refusal.ShouldBe(AccountRefusal.UnknownAttribute);
            (await Should.ThrowAsync<AccountRefusedException>(() => scope.Service.SetNamingDraftAsync(app, "Service", null, FirstDotLast, 30, Ct)))
                .Refusal.ShouldBe(AccountRefusal.NoNamingRuleForType);
            var rule = await scope.Service.SetNamingDraftAsync(app, "Primary", null, FirstDotLast, 30, Ct);
            rule.Draft.ShouldNotBeNull().EditedBy.ShouldBe(Admin);
        }

        NamingRuleChangeRequestView proposed;
        await using (var scope = Service(Admin))
        {
            proposed = await scope.Service.ProposeNamingRuleAsync(app, "Primary", "Standard names", Ct);
        }

        // A checker who wrote the draft can't approve it.
        var both = new FakePermissions((Admin, AccountAuditActions.ApproveAction), (Admin, AccountAuditActions.ManageAction), (Checker, AccountAuditActions.ApproveAction), (Checker, AccountAuditActions.ManageAction));
        await using (var scope = Service(Checker, both))
        {
            (await Should.ThrowAsync<AccountRefusedException>(() => scope.Service.ApproveNamingRuleAsync(proposed.Id, new string('0', 64), null, Ct)))
                .Refusal.ShouldBe(AccountRefusal.DraftChanged);
            (await scope.Service.ApproveNamingRuleAsync(proposed.Id, proposed.ContentHash, null, Ct)).State.ShouldBe("Approved");
        }

        await using (var context = Context(Admin))
        {
            var naming = new AccountNaming(context);
            (await naming.ProposeAsync(app, "Primary", Person("Ána", "Lim"), Ct)).ShouldBe(new IAM.Modules.Account.Contracts.ProposedAccountName("ana.lim", null, 1, proposed.ContentHash));
            (await naming.ProposeAsync(app, "Primary", new Dictionary<string, string?> { ["given_name"] = "Ana" }, Ct)).Failure.ShouldBe("MissingAttribute");
            (await naming.ProposeAsync(app, "Secondary", Person("Ana", "Lim"), Ct)).Failure.ShouldBe(AccountNaming.NoRule);
            (await naming.ProposeAsync(app, "Service", Person("Ana", "Lim"), Ct)).Failure.ShouldBe(AccountNaming.NoRule);
        }

        // Once a live account holds the name, the rule's name is refused (DL-086: fail closed, a person gives another name).
        await ApproveAsync((await ProposeAsync(app, "Primary", "Ana.Lim", "ana-lim-1")).Id);
        await using (var context = Context(Admin))
        {
            (await new AccountNaming(context).ProposeAsync(app, "Primary", Person("Ana", "Lim"), Ct)).Failure.ShouldBe(AccountNaming.NameInUse);
        }

        (await AuditCountAsync(proposed.NamingRuleId, AccountAuditActions.NamingApproved, "Succeeded")).ShouldBe(1);
    }

    [Fact]
    public async Task TheAuthorOfADraftCanNotApproveItAndTheDatabaseAgrees()
    {
        var app = Guid.CreateVersion7();
        var both = new FakePermissions((Admin, AccountAuditActions.ApproveAction), (Admin, AccountAuditActions.ManageAction), (Checker, AccountAuditActions.ManageAction), (Checker, AccountAuditActions.ApproveAction));
        NamingRuleView rule;
        await using (var scope = Service(Admin, both))
        {
            rule = await scope.Service.SetNamingDraftAsync(app, "Secondary", null, FirstDotLast, 30, Ct);
        }

        NamingRuleChangeRequestView proposed;
        await using (var scope = Service(Checker, both))
        {
            proposed = await scope.Service.ProposeNamingRuleAsync(app, "Secondary", "Admin accounts", Ct);
        }

        await using (var scope = Service(Admin, both))
        {
            (await Should.ThrowAsync<AccountRefusedException>(() => scope.Service.ApproveNamingRuleAsync(proposed.Id, proposed.ContentHash, null, Ct)))
                .Refusal.ShouldBe(AccountRefusal.MakerCannotDecide, "the draft's author");
        }

        // Forged by SQL: an approved request decided by the author still can't activate the draft.
        var draft = rule.Draft!;
        var forged = Guid.CreateVersion7();
        string[] columns = ["Id", "NamingRuleId", "VersionId", "VersionNumber", "ContentHash", "Maker", "Reason", "ProposedAtUtc", "State", "Checker", "DecidedAtUtc", "CreatedAtUtc", "CreatedBy", "ModifiedAtUtc", "ModifiedBy", "Version"];
        await db.ExecuteAsync(
            db.AccountAppConnectionString,
            $"INSERT INTO {Table("NamingRuleChangeRequest")} ({string.Join(", ", columns.Select(Col))}) VALUES ('{forged}', '{rule.Id}', '{draft.VersionId}', {draft.VersionNumber}, '{draft.ContentHash}', 'maker', 'r', '2026-11-16T00:00:00+00:00', 'Approved', '{Admin}', '2026-11-16T00:00:00+00:00', '2026-11-16T00:00:00+00:00', 't', '2026-11-16T00:00:00+00:00', 't', 1)",
            Ct);
        foreach (var login in Logins)
        {
            (await Should.ThrowAsync<Exception>(() => db.ExecuteAsync(
                login,
                $"UPDATE {Table("NamingRuleVersion")} SET {Col("State")} = 'Active', {Col("ActivatedByRequestId")} = '{forged}' WHERE {Col("Id")} = '{draft.VersionId}'",
                Ct))).Message.ShouldMatch("(?i)(DL-089|51211)");
        }

        // Approved properly, the version can no longer change.
        await using (var scope = Service("third", new FakePermissions(("third", AccountAuditActions.ApproveAction), (Checker, AccountAuditActions.ManageAction))))
        {
            await scope.Service.ApproveNamingRuleAsync(proposed.Id, proposed.ContentHash, null, Ct);
        }

        foreach (var login in Logins)
        {
            foreach (var sql in new[]
            {
                $"UPDATE {Table("NamingRuleVersion")} SET {Col("Template")} = '{{}}' WHERE {Col("Id")} = '{draft.VersionId}'",
                $"DELETE FROM {Table("NamingRuleVersion")} WHERE {Col("Id")} = '{draft.VersionId}'",
                $"UPDATE {Table("NamingRule")} SET {Col("AccountType")} = 'Primary' WHERE {Col("Id")} = '{rule.Id}'",
                $"DELETE FROM {Table("NamingRule")} WHERE {Col("Id")} = '{rule.Id}'",
                $"UPDATE {Table("NamingRuleChangeRequest")} SET {Col("Checker")} = 'x' WHERE {Col("Id")} = '{proposed.Id}'",
            })
            {
                (await Should.ThrowAsync<Exception>(() => db.ExecuteAsync(login, sql, Ct), sql)).Message.ShouldNotBeNullOrEmpty();
            }
        }
    }

    [Fact]
    public async Task AnAccountNeedsAReviewOnlyForAnEndedLinkThatWasInForceWhenItWasMade()
    {
        var app = Guid.CreateVersion7();
        var owner = NewName("fay");
        var account = (await ApproveAsync((await ProposeAsync(app, "Primary", NewName("fay"), owner)).Id)).AccountId!.Value;
        var now = DateTimeOffset.UtcNow;
        var during = Guid.CreateVersion7();
        var before = Guid.CreateVersion7();
        var links = new EndedLinks(owner, (during, now.AddDays(-1), now.AddDays(1)), (before, now.AddDays(-3), now.AddDays(-2)));

        await using (var scope = Reviews(Admin, links))
        {
            (await scope.Gate.NeedsAsync(account, Ct)).ShouldBe([during], "only the link in force when the account was made");
            (await scope.Gate.AnyNeedsReviewAsync(app, owner, Ct)).ShouldBeTrue();
            (await scope.Gate.AnyNeedsReviewAsync(app, "someone-else", Ct)).ShouldBeFalse();
            (await scope.Gate.NeedsAsync(Guid.CreateVersion7(), Ct)).ShouldBeEmpty();
            (await Should.ThrowAsync<AccountRefusedException>(() => scope.Service.ProposeAsync(account, before, "Not this one", Ct))).Refusal.ShouldBe(AccountRefusal.ReviewNotNeeded);
        }

        // A link that ended before the account was made, or a person's own HR owner id, never needs one.
        await using (var scope = Reviews(Admin, new EndedLinks(owner, (before, now.AddDays(-3), now.AddDays(-2)))))
        {
            (await scope.Gate.NeedsReviewAsync(account, Ct)).ShouldBeFalse();
        }

        Guid reviewId;
        await using (var scope = Reviews(Admin, links))
        {
            reviewId = (await scope.Service.ProposeAsync(account, during, "Checked with the real owner", Ct)).Id;
            (await Should.ThrowAsync<AccountRefusedException>(() => scope.Service.ProposeAsync(account, during, "Twice", Ct))).Refusal.ShouldBe(AccountRefusal.AlreadyPending);
            (await Should.ThrowAsync<AccountRefusedException>(() => scope.Service.ApproveAsync(reviewId, null, Ct))).Refusal.ShouldBe(AccountRefusal.MakerCannotDecide);
        }

        await using (var scope = Reviews("nobody", links))
        {
            (await Should.ThrowAsync<AccountRefusedException>(() => scope.Service.ApproveAsync(reviewId, null, Ct))).Refusal.ShouldBe(AccountRefusal.NotAllowed);
        }

        await using (var scope = Reviews(Checker, links))
        {
            var cleared = await scope.Service.ApproveAsync(reviewId, "Confirmed", Ct);
            cleared.ShouldSatisfyAllConditions(r => r.State.ShouldBe("Approved"), r => r.Checker.ShouldBe(Checker), r => r.Owner.ShouldBe(owner));
            (await scope.Gate.NeedsAsync(account, Ct)).ShouldBeEmpty("cleared for its owner");
        }

        (await AuditCountAsync(account, AccountReviewAuditActions.Proposed, "Succeeded")).ShouldBe(1);
        (await AuditCountAsync(account, AccountReviewAuditActions.Approved, "Succeeded")).ShouldBe(1);
        (await AuditCountAsync(account, AccountReviewAuditActions.Refused, "Denied")).ShouldBe(4);
    }

    [Fact]
    public async Task AReviewApprovedBySqlAloneClearsNothing()
    {
        // DL-122 review: the database lets the Account login insert a Proposed review and update it to Approved with any checker who isn't
        // the maker or owner; the gate clears an account only for a review its keyed audit records back (DL-121).
        var app = Guid.CreateVersion7();
        var owner = NewName("hal");
        var account = (await ApproveAsync((await ProposeAsync(app, "Primary", NewName("hal"), owner)).Id)).AccountId!.Value;
        var now = DateTimeOffset.UtcNow;
        var forgedLink = Guid.CreateVersion7();
        var halfLink = Guid.CreateVersion7();
        var links = new EndedLinks(owner, (forgedLink, now.AddDays(-1), now.AddDays(1)), (halfLink, now.AddDays(-1), now.AddDays(1)));

        // Written and approved in the tables alone.
        await db.ExecuteAsync(db.AccountAppConnectionString, ReviewInsert(account, forgedLink, owner, Admin, "Proposed", null), Ct);

        // Proposed through the portal, then approved by SQL with a made-up checker.
        await using (var scope = Reviews(Admin, links))
        {
            await scope.Service.ProposeAsync(account, halfLink, "Genuine proposal", Ct);
        }

        await db.ExecuteAsync(db.AccountAppConnectionString,
            $"UPDATE {Table("AccountReview")} SET {Col("State")} = 'Approved', {Col("Checker")} = 'mallory', {Col("DecidedAtUtc")} = '{DatabaseNow}' WHERE {Col("AccountId")} = '{account}'", Ct);

        await using (var scope = Reviews(Admin, links))
        {
            (await scope.Gate.NeedsAsync(account, Ct)).ShouldBe([forgedLink, halfLink], ignoreOrder: true, "neither approval has an audit record");
            (await scope.Gate.NeedsReviewAsync(account, Ct)).ShouldBeTrue();
        }
    }

    [Fact]
    public async Task TheDatabaseRefusesForgedOrChangedAccountReviews()
    {
        var app = Guid.CreateVersion7();
        var owner = NewName("gil");
        var account = (await ApproveAsync((await ProposeAsync(app, "Primary", NewName("gil"), owner)).Id)).AccountId!.Value;
        var link = Guid.CreateVersion7();
        var other = Guid.CreateVersion7();
        var now = DateTimeOffset.UtcNow;
        var links = new EndedLinks(owner, (link, now.AddDays(-1), now.AddDays(1)), (other, now.AddDays(-1), now.AddDays(1)));
        Guid pending;
        Guid decided;
        await using (var scope = Reviews(Admin, links))
        {
            pending = (await scope.Service.ProposeAsync(account, link, "Pending", Ct)).Id;
            decided = (await scope.Service.ProposeAsync(account, other, "To decide", Ct)).Id;
        }

        await using (var scope = Reviews(Checker, links))
        {
            await scope.Service.ApproveAsync(decided, null, Ct);
        }

        foreach (var login in Logins)
        {
            foreach (var (sql, expected) in new[]
            {
                (ReviewInsert(account, Guid.CreateVersion7(), owner, Admin, "Approved", Checker), "DL-119"),
                (ReviewInsert(account, Guid.CreateVersion7(), "mallory", Admin, "Proposed", null), "DL-119"),
                (ReviewInsert(account, Guid.CreateVersion7(), owner, owner, "Proposed", null), "(?i)(check|constraint)"),
                (ReviewInsert(account, link, owner, Admin, "Proposed", null), "(?i)(unique|duplicate)"),
                ($"UPDATE {Table("AccountReview")} SET {Col("LinkId")} = '{Guid.CreateVersion7()}' WHERE {Col("Id")} = '{pending}'", "DL-119"),
                ($"UPDATE {Table("AccountReview")} SET {Col("DecisionReason")} = 'changed' WHERE {Col("Id")} = '{decided}'", "DL-119"),
                ($"UPDATE {Table("AccountReview")} SET {Col("State")} = 'Approved', {Col("Checker")} = '{owner}', {Col("DecidedAtUtc")} = '2026-12-05T00:00:00+00:00' WHERE {Col("Id")} = '{pending}'", "(?i)(check|constraint)"),
                ($"DELETE FROM {Table("AccountReview")} WHERE {Col("Id")} = '{pending}'", "DL-119"),
            })
            {
                (await Should.ThrowAsync<Exception>(() => db.ExecuteAsync(login, sql, Ct), sql)).Message.ShouldMatch(expected, sql);
            }
        }

        if (!IsSqlServer)
        {
            (await Should.ThrowAsync<Exception>(() => db.ExecuteAsync(db.MigratorConnectionString, "TRUNCATE account.account_review", Ct))).Message.ShouldMatch("DL-119");
        }
    }

    [Fact]
    public async Task AnAccountClaimingALaterMakingTimeThanItsItemStillWaits()
    {
        // DL-120 h: the Account login records an account made under a link as made only now, after the link ended. Its item, read with the
        // provisioning login, was received while the link was in force, so it still waits; an item that can't be found waits too.
        var app = Guid.CreateVersion7();
        var owner = NewName("ivy");
        var link = Guid.CreateVersion7();
        var now = DateTimeOffset.UtcNow;
        var account = await RecordCreatedAsync(app, owner, now);
        var links = new EndedLinks(owner, (link, now.AddMinutes(-20), now.AddMinutes(-5)));
        await using (var scope = Reviews(Admin, links))
        {
            (await scope.Gate.NeedsAsync(account, Ct)).ShouldBeEmpty("judged by its own record alone, it was made after the end");
        }

        foreach (var (received, waits) in new (DateTimeOffset?, bool)[] { (now.AddMinutes(-10), true), (null, true), (now.AddMinutes(-1), false) })
        {
            await using var scope = Reviews(Admin, links, new ItemsReceived(received));
            (await scope.Gate.NeedsAsync(account, Ct)).ShouldBe(waits ? [link] : [], $"item received {received?.ToString("O") ?? "never"}");
        }
    }

    [Fact]
    public async Task AnAccountRecordedAfterTheLinkEndedStillWaitsWhenItsMakingBeganBefore()
    {
        // DL-119 h: an item received while the link was in force, whose account is recorded only after the link ended.
        var app = Guid.CreateVersion7();
        var owner = NewName("hal");
        var link = Guid.CreateVersion7();
        var now = DateTimeOffset.UtcNow;
        var account = await RecordCreatedAsync(app, owner, now.AddMinutes(-10));
        var links = new EndedLinks(owner, (link, now.AddMinutes(-20), now.AddMinutes(-5)));
        await using (var scope = Reviews(Admin, links))
        {
            (await scope.Gate.NeedsAsync(account, Ct)).ShouldBe([link], "its making began while the link was in force");
        }

        // Made only after the link ended: it is the sign-in id's own.
        var later = await RecordCreatedAsync(app, owner, now.AddMinutes(-1));
        await using (var scope = Reviews(Admin, links))
        {
            (await scope.Gate.NeedsReviewAsync(later, Ct)).ShouldBeFalse();
        }
    }

    [Fact]
    public async Task TooManyAccountsOrLinksToJudgeCountsAsWaiting()
    {
        var app = Guid.CreateVersion7();
        var owner = NewName("ivy");
        var first = (await ApproveAsync((await ProposeAsync(app, "Primary", NewName("ivy"), owner)).Id)).AccountId!.Value;
        var now = DateTimeOffset.UtcNow;

        // More ended links answered than are judged one by one: waiting, even though none of these was in force when it was made.
        var many = Enumerable.Range(0, IPersonLinks.EndedLinksLimit + 1).Select(_ => (Guid.CreateVersion7(), now.AddDays(-3), now.AddDays(-2))).ToArray();
        await using (var scope = Reviews(Admin, new EndedLinks(owner, many) { Unfiltered = true }))
        {
            (await scope.Gate.NeedsReviewAsync(first, Ct)).ShouldBeTrue();
            (await scope.Gate.AnyNeedsReviewAsync(app, owner, Ct)).ShouldBeTrue();
        }

        // 100 live accounts are judged; the 101st makes the owner count as waiting.
        for (var i = 1; i < 100; i++)
        {
            await ApproveAsync((await ProposeAsync(app, "Secondary", NewName("ivy"), owner)).Id);
        }

        await using (var scope = Reviews(Admin, new EndedLinks(owner)))
        {
            (await scope.Gate.AnyNeedsReviewAsync(app, owner, Ct)).ShouldBeFalse();
        }

        await ApproveAsync((await ProposeAsync(app, "Secondary", NewName("ivy"), owner)).Id);
        await using (var scope = Reviews(Admin, new EndedLinks(owner)))
        {
            (await scope.Gate.AnyNeedsReviewAsync(app, owner, Ct)).ShouldBeTrue("more than 100 accounts are not judged one by one");
        }
    }

    [Fact]
    public async Task TheDatabaseKeepsWhenACreatedAccountsMakingBegan()
    {
        var app = Guid.CreateVersion7();
        var owner = NewName("jo");
        var account = await RecordCreatedAsync(app, owner, DateTimeOffset.UtcNow.AddMinutes(-1));
        foreach (var login in Logins)
        {
            foreach (var sql in new[]
            {
                CreatedInsert(app, owner, "NULL"),
                CreatedInsert(app, owner, "'2999-01-01T00:00:00+00:00'"),
                $"UPDATE {Table("Account")} SET {Col("MadeFromUtc")} = '2026-12-05T00:00:00+00:00' WHERE {Col("Id")} = '{account}'",
                $"UPDATE {Table("Account")} SET {Col("MadeFromUtc")} = NULL WHERE {Col("Id")} = '{account}'",
                $"UPDATE {Table("Account")} SET {Col("CreatedAtUtc")} = '2000-01-01T00:00:00+00:00' WHERE {Col("Id")} = '{account}'",
            })
            {
                (await Should.ThrowAsync<Exception>(() => db.ExecuteAsync(login, sql, Ct), sql)).Message.ShouldMatch("DL-119 h", sql);
            }

            if (IsSqlServer)
            {
                // One MERGE that updates a row and inserts another: SQL Server fires the insert checks for the inserted row too.
                (await Should.ThrowAsync<Exception>(() => db.ExecuteAsync(login, Merge(account, app, owner, "NULL", delete: false), Ct))).Message.ShouldMatch("DL-119 h");
            }
        }

        if (IsSqlServer)
        {
            // A MERGE that deletes a row while inserting another is still a delete (the owner login, which may delete, is refused too).
            (await Should.ThrowAsync<Exception>(() => db.ExecuteAsync(db.MigratorConnectionString, Merge(account, app, owner, "'2026-12-04T00:00:00+00:00'", delete: true), Ct))).Message.ShouldMatch("DL-089");
        }

        // The same forged shape with a start time no later than its record time is accepted: the refusals above are the start time's.
        await db.ExecuteAsync(db.AccountAppConnectionString, CreatedInsert(app, owner, "'2026-12-04T00:00:00+00:00'"), Ct);
    }

    [Fact]
    public async Task TheDatabaseRecordsANewAccountAtItsOwnPresentTime()
    {
        // DL-120 e: the account login can't backdate (or postdate) a new account past the time a link ended; the review gate compares them.
        var app = Guid.CreateVersion7();
        var owner = NewName("lee");
        foreach (var login in Logins)
        {
            // DL-120 h: up to five minutes behind the database clock, at most one minute ahead of it.
            foreach (var at in new[] { DateTimeOffset.UtcNow.AddMinutes(-6), DateTimeOffset.UtcNow.AddMinutes(2), DateTimeOffset.UtcNow.AddMinutes(6), new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero) })
            {
                var sql = CreatedInsert(app, owner, "'1999-12-31T00:00:00+00:00'", at);
                (await Should.ThrowAsync<Exception>(() => db.ExecuteAsync(login, sql, Ct), sql)).Message.ShouldContain("one minute ahead of the database clock (DL-120)", Case.Sensitive, sql);
            }
        }

        if (IsSqlServer)
        {
            // A MERGE inserting a backdated row is an insert too.
            var existing = await RecordCreatedAsync(app, owner, DateTimeOffset.UtcNow.AddMinutes(-1));
            (await Should.ThrowAsync<Exception>(() => db.ExecuteAsync(db.AccountAppConnectionString,
                Merge(existing, app, owner, "'1999-12-31T00:00:00+00:00'", delete: false, createdAt: "2000-01-01T00:00:00+00:00"), Ct)))
                .Message.ShouldContain("(DL-120)");
        }

        // Up to five minutes behind and a little ahead of the database clock is accepted.
        await db.ExecuteAsync(db.AccountAppConnectionString, CreatedInsert(app, owner, "'1999-12-31T00:00:00+00:00'", DateTimeOffset.UtcNow.AddMinutes(-4)), Ct);
        await db.ExecuteAsync(db.AccountAppConnectionString, CreatedInsert(app, owner, "'1999-12-31T00:00:00+00:00'", DateTimeOffset.UtcNow.AddSeconds(30)), Ct);
    }

    [Fact]
    public async Task APersonGetsNoPrimaryByLinkOrRecordWhileAnAccountOfTheirOldSignInIdWaits()
    {
        // DL-119 h: the person's old sign-in id has an account made under its since-ended link; the person is now linked to their own.
        var app = Guid.CreateVersion7();
        var old = NewName("kim");
        var own = NewName("kim");
        await ApproveAsync((await ProposeAsync(app, "Primary", NewName("kim"), old)).Id);
        var now = DateTimeOffset.UtcNow;
        var links = new EndedLinks(old, (Guid.CreateVersion7(), now.AddDays(-1), now.AddDays(1))) { Person = Guid.CreateVersion7(), LinkedNow = own };

        // No Primary for them by a link request, at proposal or at approval.
        var name = NewName("kim");
        await using (var scope = Service(Admin, links: links))
        {
            (await Should.ThrowAsync<AccountRefusedException>(() => scope.Service.ProposeLinkAsync(app, "Primary", name, "CN=" + name, own, "Matches HR", Ct)))
                .Refusal.ShouldBe(AccountRefusal.PersonAccountNeedsReview);
        }

        var proposed = await ProposeAsync(app, "Primary", name, own);
        await using (var scope = Service(Checker, links: links))
        {
            (await Should.ThrowAsync<AccountRefusedException>(() => scope.Service.ApproveLinkAsync(proposed.Id, "Checked", Ct)))
                .Refusal.ShouldBe(AccountRefusal.PersonAccountNeedsReview);
        }

        // Nor by provisioning: checked again just before the account is recorded.
        (await Should.ThrowAsync<AccountNotRecordedException>(() => RecordCreatedAsync(app, own, now.AddMinutes(-1), "Primary", links))).Code.ShouldBe("AccountNeedsReview");

        // A Secondary is not a second Primary; and nothing waits for someone with no ended link.
        await RecordCreatedAsync(app, own, now.AddMinutes(-1), "Secondary", links);
        await RecordCreatedAsync(app, NewName("lee"), now.AddMinutes(-1), "Primary", links);
    }

    [Fact]
    public async Task ACreatedAccountNeedsAStartTimeAndOneAheadOfTheClockIsTakenAsNow()
    {
        var app = Guid.CreateVersion7();
        (await Should.ThrowAsync<AccountNotRecordedException>(() => RecordCreatedAsync(app, NewName("max"), null))).Code.ShouldBe("InvalidAccount");

        // A node whose clock runs ahead received the item: the account is still recorded, its start no later than its record.
        var account = await RecordCreatedAsync(app, NewName("max"), DateTimeOffset.UtcNow.AddHours(1));
        await using var context = Context(Admin);
        var times = await context.Accounts.AsNoTracking().Where(a => a.Id == account)
            .Select(a => new { a.MadeFromUtc, Created = EF.Property<DateTimeOffset>(a, AuditColumns.CreatedAtUtc) }).SingleAsync(Ct);
        times.MadeFromUtc.ShouldNotBeNull();
        times.MadeFromUtc!.Value.ShouldBeLessThanOrEqualTo(times.Created);
    }

    private string Merge(Guid existing, Guid app, string owner, string madeFrom, bool delete, string? createdAt = null)
    {
        string[] columns = ["Id", "ApplicationId", "Type", "Name", "NameKey", "TargetId", "TargetIdKey", "Owner", "Status", "Origin", "ProvisioningItemId", "Verified", "MadeFromUtc", "CreatedAtUtc", "CreatedBy", "ModifiedAtUtc", "ModifiedBy", "Version"];
        var name = NewName("merged");
        var values = $"s.[Id], '{app}', 'Secondary', '{name}', '{name}', 'CN={name}', 'cn={name}', '{owner}', 'Active', 'Created', '{Guid.CreateVersion7()}', 1, {madeFrom}, '{createdAt ?? DatabaseNow}', 't', '{DatabaseNow}', 't', 1";
        var matched = delete ? "DELETE" : "UPDATE SET t.[ModifiedBy] = 'merge'";
        return $"MERGE [account].[Account] AS t USING (VALUES ('{existing}'), ('{Guid.CreateVersion7()}')) AS s([Id]) ON t.[Id] = s.[Id] "
            + $"WHEN MATCHED THEN {matched} WHEN NOT MATCHED THEN INSERT ({string.Join(", ", columns.Select(Col))}) VALUES ({values});";
    }

    /// <summary>Records an account provisioning created (DL-094), its making begun at <paramref name="madeFrom"/>.</summary>
    private async Task<Guid> RecordCreatedAsync(Guid app, string owner, DateTimeOffset? madeFrom, string type = "Secondary", IPersonLinks? links = null)
    {
        await using var context = Context("system:provisioning");
        var recorder = new AccountProvisioningService(context,
            new AuditWriter(TestAudit.Keyring, TestSupport.ProviderFor(db.Provider), TimeProvider.System, new FixedActor("system:provisioning"), new AuditActionCatalog([new AuditActionRegistration(AccountProvisioningService.Created)])),
            TimeProvider.System, TestSupport.ProviderFor(db.Provider), new AccountReviewGate(context, links ?? new EndedLinks("nobody"), ProvisioningTimes.AsRecorded, TestAudit.Trail(db)));
        var name = NewName("made");
        return await recorder.RecordCreatedAsync(
            new CreatedAccount(Guid.CreateVersion7(), app, type, name, $"CN={name},OU=Users,DC=corp,DC=test", owner, madeFrom),
            System.Diagnostics.ActivityTraceId.CreateRandom().ToHexString(), Ct);
    }

    private string CreatedInsert(Guid app, string owner, string madeFrom, DateTimeOffset? createdAt = null)
    {
        string[] columns = ["Id", "ApplicationId", "Type", "Name", "NameKey", "TargetId", "TargetIdKey", "Owner", "Status", "Origin", "ProvisioningItemId", "Verified", "MadeFromUtc", "CreatedAtUtc", "CreatedBy", "ModifiedAtUtc", "ModifiedBy", "Version"];
        var name = NewName("forged");
        var verified = IsSqlServer ? "1" : "TRUE";
        return $"INSERT INTO {Table("Account")} ({string.Join(", ", columns.Select(Col))}) VALUES ('{Guid.CreateVersion7()}', '{app}', 'Secondary', '{name}', '{name}', 'CN={name}', 'cn={name}', '{owner}', 'Active', 'Created', '{Guid.CreateVersion7()}', {verified}, {madeFrom}, '{(createdAt is { } at ? Literal(at) : DatabaseNow)}', 't', '{DatabaseNow}', 't', 1)";
    }

    private string ReviewInsert(Guid account, Guid link, string owner, string maker, string state, string? checker)
    {
        string[] columns = ["Id", "AccountId", "LinkId", "Owner", "Maker", "Reason", "ProposedAtUtc", "State", "Checker", "DecidedAtUtc", "CreatedAtUtc", "CreatedBy", "ModifiedAtUtc", "ModifiedBy", "Version"];
        var decided = checker is null ? "NULL" : "'2026-12-05T00:00:00+00:00'";
        var checkerValue = checker is null ? "NULL" : $"'{checker}'";
        return $"INSERT INTO {Table("AccountReview")} ({string.Join(", ", columns.Select(Col))}) VALUES ('{Guid.CreateVersion7()}', '{account}', '{link}', '{owner}', '{maker}', 'r', '2026-12-05T00:00:00+00:00', '{state}', {checkerValue}, {decided}, '2026-12-05T00:00:00+00:00', 't', '2026-12-05T00:00:00+00:00', 't', 1)";
    }

    private ReviewScope Reviews(string actor, IPersonLinks links, IProvisioningItemTimes? items = null)
    {
        var context = Context(actor);
        var gate = new AccountReviewGate(context, links, items ?? ProvisioningTimes.AsRecorded, TestAudit.Trail(db));
        var writer = new AuditWriter(TestAudit.Keyring,
            TestSupport.ProviderFor(db.Provider), TimeProvider.System, new FixedActor(actor), new AuditActionCatalog(AccountReviewAuditActions.All.Select(a => new AuditActionRegistration(a))));
        return new ReviewScope(context, gate, new AccountReviewService(context, gate, writer, TimeProvider.System, TestSupport.ProviderFor(db.Provider), new FixedActor(actor), DefaultPermissions, links));
    }

    private sealed class ReviewScope(AccountDbContext context, AccountReviewGate gate, AccountReviewService service) : IAsyncDisposable
    {
        public AccountReviewGate Gate { get; } = gate;

        public AccountReviewService Service { get; } = service;

        public ValueTask DisposeAsync() => context.DisposeAsync();
    }

    [Fact]
    public async Task AMakerAndCheckerWhoAreOnePersonCanNotBothDecideAReview()
    {
        // DL-120 i: the admin and the checker were linked to one same HR person (one sign-in id ended, the other in force), so one
        // proposes and the other may neither approve nor reject; someone who is not them may.
        var app = Guid.CreateVersion7();
        var owner = NewName("gus");
        var account = (await ApproveAsync((await ProposeAsync(app, "Primary", NewName("gus"), owner)).Id)).AccountId!.Value;
        var now = DateTimeOffset.UtcNow;
        var during = Guid.CreateVersion7();
        var ended = new EndedLinks(owner, (during, now.AddDays(-1), now.AddDays(1)));
        var onePerson = new SamePersonLinks(ended, Admin, Checker);
        Guid reviewId;
        await using (var scope = Reviews(Admin, onePerson))
        {
            reviewId = (await scope.Service.ProposeAsync(account, during, "Checked with the real owner", Ct)).Id;
        }

        await using (var scope = Reviews(Checker, onePerson))
        {
            (await Should.ThrowAsync<AccountRefusedException>(() => scope.Service.ApproveAsync(reviewId, null, Ct))).Refusal.ShouldBe(AccountRefusal.MakerCannotDecide);
            (await Should.ThrowAsync<AccountRefusedException>(() => scope.Service.RejectAsync(reviewId, "No", Ct))).Refusal.ShouldBe(AccountRefusal.MakerCannotDecide);
        }

        await using (var scope = Reviews(Checker, ended))
        {
            (await scope.Service.ApproveAsync(reviewId, "Confirmed", Ct)).State.ShouldBe("Approved");
        }

        (await AuditCountAsync(account, AccountReviewAuditActions.Refused, "Denied")).ShouldBe(2);
    }

    [Fact]
    public async Task AReviewProposedBeforeItsMakerWasLinkedToTheOwnersPersonIsNotDecided()
    {
        // DL-120 j: the maker wasn't linked to anyone when they proposed; they are then linked to the HR person whose ended link the review
        // is about. An independent checker may not approve it: the maker proposed about themselves.
        var app = Guid.CreateVersion7();
        var owner = NewName("hal");
        var account = (await ApproveAsync((await ProposeAsync(app, "Primary", NewName("hal"), owner)).Id)).AccountId!.Value;
        var now = DateTimeOffset.UtcNow;
        var during = Guid.CreateVersion7();
        var ended = new EndedLinks(owner, (during, now.AddDays(-1), now.AddDays(1))) { Person = Guid.CreateVersion7() };
        var later = new LaterLinks(ended, Admin);
        Guid reviewId;
        await using (var scope = Reviews(Admin, later))
        {
            reviewId = (await scope.Service.ProposeAsync(account, during, "Checked with the real owner", Ct)).Id;
        }

        later.Linked = true;
        await using (var scope = Reviews(Checker, later))
        {
            (await Should.ThrowAsync<AccountRefusedException>(() => scope.Service.ApproveAsync(reviewId, null, Ct))).Refusal.ShouldBe(AccountRefusal.OwnerCannotDecide);
            (await Should.ThrowAsync<AccountRefusedException>(() => scope.Service.RejectAsync(reviewId, "No", Ct))).Refusal.ShouldBe(AccountRefusal.OwnerCannotDecide);
        }
    }

    /// <summary>Another fake's answers, except that a sign-in id is linked to that fake's person once <see cref="Linked"/> is set (DL-120 j).</summary>
    private sealed class LaterLinks(EndedLinks inner, string signIn) : IPersonLinks
    {
        public bool Linked { get; set; }

        public Task<Guid?> FindPersonAsync(string signInId, CancellationToken cancellationToken) => inner.FindPersonAsync(signInId, cancellationToken);

        public Task<string?> FindSignInAsync(Guid personId, CancellationToken cancellationToken) => inner.FindSignInAsync(personId, cancellationToken);

        public Task<IReadOnlyList<PersonLinkWindow>> LinkHistoryAsync(Guid personId, CancellationToken cancellationToken) => inner.LinkHistoryAsync(personId, cancellationToken);

        public Task<Guid?> FindLinkIdAsync(string signInId, CancellationToken cancellationToken) => inner.FindLinkIdAsync(signInId, cancellationToken);

        public Task<bool> HasEndedAsync(Guid linkId, CancellationToken cancellationToken) => inner.HasEndedAsync(linkId, cancellationToken);

        public Task<DateTimeOffset?> LastEndedAsync(string signInId, CancellationToken cancellationToken) => inner.LastEndedAsync(signInId, cancellationToken);

        public Task<IReadOnlyList<EndedPersonLink>> EndedLinksAsync(string signInId, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken) =>
            inner.EndedLinksAsync(signInId, fromUtc, toUtc, cancellationToken);

        public Task<IReadOnlyList<string>> SignInIdsOfPersonAsync(Guid personId, CancellationToken cancellationToken) => inner.SignInIdsOfPersonAsync(personId, cancellationToken);

        public Task<IReadOnlyList<string>> EndedSignInIdsAsync(Guid personId, CancellationToken cancellationToken) => inner.EndedSignInIdsAsync(personId, cancellationToken);

        public Task<Guid?> LinkPersonAsync(Guid linkId, CancellationToken cancellationToken) => inner.LinkPersonAsync(linkId, cancellationToken);

        public Task<Guid?> FindLinkOfPersonAsync(Guid personId, CancellationToken cancellationToken) => inner.FindLinkOfPersonAsync(personId, cancellationToken);

        public Task<IReadOnlyList<Guid>> PeopleOfSignInAsync(string signInId, CancellationToken cancellationToken) =>
            signInId == signIn ? Task.FromResult<IReadOnlyList<Guid>>(Linked && inner.Person is { } person ? [person] : []) : inner.PeopleOfSignInAsync(signInId, cancellationToken);
    }

    /// <summary>Another fake's answers, except that two sign-in ids were linked to one same HR person (DL-120 i).</summary>
    private sealed class SamePersonLinks(IPersonLinks inner, string first, string second) : IPersonLinks
    {
        private readonly Guid _person = Guid.CreateVersion7();

        public Task<Guid?> FindPersonAsync(string signInId, CancellationToken cancellationToken) => inner.FindPersonAsync(signInId, cancellationToken);

        public Task<string?> FindSignInAsync(Guid personId, CancellationToken cancellationToken) => inner.FindSignInAsync(personId, cancellationToken);

        public Task<IReadOnlyList<PersonLinkWindow>> LinkHistoryAsync(Guid personId, CancellationToken cancellationToken) => inner.LinkHistoryAsync(personId, cancellationToken);

        public Task<Guid?> FindLinkIdAsync(string signInId, CancellationToken cancellationToken) => inner.FindLinkIdAsync(signInId, cancellationToken);

        public Task<bool> HasEndedAsync(Guid linkId, CancellationToken cancellationToken) => inner.HasEndedAsync(linkId, cancellationToken);

        public Task<DateTimeOffset?> LastEndedAsync(string signInId, CancellationToken cancellationToken) => inner.LastEndedAsync(signInId, cancellationToken);

        public Task<IReadOnlyList<EndedPersonLink>> EndedLinksAsync(string signInId, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken) =>
            inner.EndedLinksAsync(signInId, fromUtc, toUtc, cancellationToken);

        public Task<IReadOnlyList<string>> SignInIdsOfPersonAsync(Guid personId, CancellationToken cancellationToken) => inner.SignInIdsOfPersonAsync(personId, cancellationToken);

        public Task<IReadOnlyList<string>> EndedSignInIdsAsync(Guid personId, CancellationToken cancellationToken) => inner.EndedSignInIdsAsync(personId, cancellationToken);

        public Task<Guid?> LinkPersonAsync(Guid linkId, CancellationToken cancellationToken) => inner.LinkPersonAsync(linkId, cancellationToken);

        public Task<Guid?> FindLinkOfPersonAsync(Guid personId, CancellationToken cancellationToken) => inner.FindLinkOfPersonAsync(personId, cancellationToken);

        public Task<IReadOnlyList<Guid>> PeopleOfSignInAsync(string signInId, CancellationToken cancellationToken) =>
            signInId == first || signInId == second ? Task.FromResult<IReadOnlyList<Guid>>([_person]) : inner.PeopleOfSignInAsync(signInId, cancellationToken);
    }

    /// <summary>Every item received at one time, or none found (DL-120 h).</summary>
    private sealed class ItemsReceived(DateTimeOffset? at) : IProvisioningItemTimes
    {
        public Task<IReadOnlyDictionary<Guid, DateTimeOffset>> ReceivedAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<Guid, DateTimeOffset>>(at is { } time ? itemIds.ToDictionary(id => id, _ => time) : new Dictionary<Guid, DateTimeOffset>());
    }

    /// <summary>One sign-in id's ended links, each with the time it was in force (DL-119).</summary>
    private sealed class EndedLinks(string signIn, params (Guid Id, DateTimeOffset From, DateTimeOffset To)[] ended) : IPersonLinks
    {
        /// <summary>The HR person the ended links belonged to, now linked to <see cref="LinkedNow"/> (DL-119 h).</summary>
        public Guid? Person { get; init; }

        public string? LinkedNow { get; init; }

        public Task<Guid?> FindPersonAsync(string signInId, CancellationToken cancellationToken) => Task.FromResult(signInId == LinkedNow ? Person : null);

        public Task<string?> FindSignInAsync(Guid personId, CancellationToken cancellationToken) => Task.FromResult<string?>(null);

        public Task<IReadOnlyList<PersonLinkWindow>> LinkHistoryAsync(Guid personId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<PersonLinkWindow>>([]);

        public Task<Guid?> FindLinkIdAsync(string signInId, CancellationToken cancellationToken) => Task.FromResult<Guid?>(null);

        public Task<bool> HasEndedAsync(Guid linkId, CancellationToken cancellationToken) => Task.FromResult(ended.Any(e => e.Id == linkId));

        public Task<DateTimeOffset?> LastEndedAsync(string signInId, CancellationToken cancellationToken) => Task.FromResult<DateTimeOffset?>(null);

        public Task<Guid?> LinkPersonAsync(Guid linkId, CancellationToken cancellationToken) => Task.FromResult(ended.Any(e => e.Id == linkId) ? Person : null);

        public Task<Guid?> FindLinkOfPersonAsync(Guid personId, CancellationToken cancellationToken) => Task.FromResult<Guid?>(null);

        public Task<IReadOnlyList<Guid>> PeopleOfSignInAsync(string signInId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Guid>>(Person is { } person && (signInId == LinkedNow || signInId == signIn) ? [person] : []);

        public Task<IReadOnlyList<string>> SignInIdsOfPersonAsync(Guid personId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<string>>([]);

        public Task<IReadOnlyList<string>> EndedSignInIdsAsync(Guid personId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<string>>(personId == Person ? [signIn] : []);

        /// <summary>Answers every link whatever the time asked about, as a query that hit its limit would.</summary>
        public bool Unfiltered { get; init; }

        public Task<IReadOnlyList<EndedPersonLink>> EndedLinksAsync(string signInId, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<EndedPersonLink>>(signInId == signIn ? [.. ended.Where(e => Unfiltered || (e.From <= toUtc && e.To > fromUtc)).Select(e => new EndedPersonLink(e.Id, e.From, e.To))] : []);
    }

    private static readonly IReadOnlyList<NamePartText?> FirstDotLast =
    [
        new NamePartText(null, "given_name", ["RemoveAccents", "LettersDigitsOnly", "Lower"], null),
        new NamePartText(".", null, [], null),
        new NamePartText(null, "family_name", ["RemoveAccents", "LettersDigitsOnly", "Lower"], null),
    ];

    private string[] Logins => [db.AccountAppConnectionString, db.MigratorConnectionString];

    private static NamePartText Part(string attribute) => new(null, attribute, ["Lower"], null);

    private static Dictionary<string, string?> Person(string given, string family) => new() { ["given_name"] = given, ["family_name"] = family };

    private static string NewName(string prefix) => $"{prefix}.{Guid.NewGuid().ToString("N")[..8]}";

    /// <summary>Now, for rows written by hand: the database keeps a new account's record time within five minutes of its clock (DL-120 e).</summary>
    private static string DatabaseNow => Literal(DateTimeOffset.UtcNow);

    private static string Literal(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'+00:00'", System.Globalization.CultureInfo.InvariantCulture);

    private string Table(string name) => IsSqlServer ? $"[account].[{name}]" : $"account.{IamModelConventions.ToSnakeCase(name)}";

    private string Col(string name) => IsSqlServer ? $"[{name}]" : IamModelConventions.ToSnakeCase(name);

    private string AccountInsert(Guid app, Guid linkRequestId, string name, string owner, string type)
    {
        string[] columns = ["Id", "ApplicationId", "Type", "Name", "NameKey", "TargetId", "Owner", "Status", "Origin", "LinkRequestId", "Verified", "CreatedAtUtc", "CreatedBy", "ModifiedAtUtc", "ModifiedBy", "Version"];
        var verified = IsSqlServer ? "0" : "FALSE";
        return $"INSERT INTO {Table("Account")} ({string.Join(", ", columns.Select(Col))}) VALUES ('{Guid.CreateVersion7()}', '{app}', '{type}', '{name}', '{name.ToLowerInvariant()}', 'CN={name}', '{owner}', 'Active', 'Linked', '{linkRequestId}', {verified}, '{DatabaseNow}', 't', '{DatabaseNow}', 't', 1)";
    }

    private async Task<AccountLinkRequestView> ProposeAsync(Guid app, string type, string name, string owner)
    {
        await using var scope = Service(Admin);
        return await scope.Service.ProposeLinkAsync(app, type, name, "CN=" + name, owner, "Matches the HR record", Ct);
    }

    private async Task<AccountLinkRequestView> ApproveAsync(Guid requestId)
    {
        await using var scope = Service(Checker);
        return await scope.Service.ApproveLinkAsync(requestId, "Checked", Ct);
    }

    private async Task<long> AuditCountAsync(Guid targetId, string action, string outcome)
    {
        var sql = IsSqlServer
            ? $"SELECT COUNT(*) FROM [audit].[AuditEvent] WHERE [TargetId] = '{targetId}' AND [Action] = '{action}' AND [Outcome] = '{outcome}'"
            : $"SELECT COUNT(*) FROM audit.audit_event WHERE target_id = '{targetId}' AND action = '{action}' AND outcome = '{outcome}'";
        return Convert.ToInt64(await db.ScalarAsync(db.AuditAppConnectionString, sql, Ct), CultureInfo.InvariantCulture);
    }

    private AccountDbContext Context(string actor) =>
        TestSupport.CreateAccount(db.Provider, db.AccountAppConnectionString, new AuditingSaveChangesInterceptor(TimeProvider.System, new FixedActor(actor)));

    private Scope Service(string actor, FakePermissions? permissions = null, IPersonLinks? links = null)
    {
        var context = Context(actor);
        var writer = new AuditWriter(TestAudit.Keyring,
            TestSupport.ProviderFor(db.Provider), TimeProvider.System, new FixedActor(actor), new AuditActionCatalog(AccountAuditActions.All.Select(a => new AuditActionRegistration(a))));
        return new Scope(context, new AccountAdministrationService(
            context, writer, TimeProvider.System, TestSupport.ProviderFor(db.Provider), new FixedActor(actor), permissions ?? DefaultPermissions, new FakeApplications(), new FakeAttributes(),
            new AccountReviewGate(context, links ?? new EndedLinks("nobody"), ProvisioningTimes.AsRecorded, TestAudit.Trail(db))));
    }

    /// <summary>Every application is active except <see cref="InactiveApp"/>.</summary>
    private sealed class FakeApplications : IApplicationApproverDirectory
    {
        public Task<ApplicationApprovers?> FindActiveAsync(Guid applicationId, CancellationToken cancellationToken) =>
            Task.FromResult(applicationId == InactiveApp ? null : new ApplicationApprovers(applicationId, 1, new string('a', 64), "app-owner", []));
    }

    /// <summary>Only <c>given_name</c> and <c>family_name</c> are published.</summary>
    private sealed class FakeAttributes : IAttributeCatalog
    {
        public Task<PublishedAttributeDefinition?> FindPublishedByKeyAsync(string key, CancellationToken cancellationToken) =>
            Task.FromResult(key is "given_name" or "family_name"
                ? new PublishedAttributeDefinition(Guid.CreateVersion7(), Guid.CreateVersion7(), 1, key, key, "String", "Person", "hr", "Internal", "None", 1440, 100, ["Eq"], new string('b', 64))
                : null);

        public Task<PublishedAttributeDefinition?> FindPublishedByIdAsync(Guid attributeDefinitionId, CancellationToken cancellationToken) =>
            Task.FromResult<PublishedAttributeDefinition?>(null);
    }

    private sealed class FakePermissions(params (string Person, string Action)[] grants) : IPermissionEvaluator
    {
        public Task<bool> CanAsync(string subject, string action, CancellationToken cancellationToken) =>
            Task.FromResult(grants.Contains((subject, action)));
    }

    private sealed class Scope(AccountDbContext context, AccountAdministrationService service) : IAsyncDisposable
    {
        public AccountAdministrationService Service { get; } = service;

        public ValueTask DisposeAsync() => context.DisposeAsync();
    }
}
