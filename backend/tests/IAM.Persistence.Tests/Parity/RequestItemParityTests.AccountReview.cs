using System.Diagnostics;
using IAM.BuildingBlocks.Messaging;
using IAM.BuildingBlocks.Persistence;
using IAM.Modules.Account.Contracts;
using IAM.Modules.Account.Domain.Accounts;
using IAM.Modules.Account.Infrastructure.Accounts;
using IAM.Modules.Administration.Contracts;
using IAM.Modules.Audit.Contracts;
using IAM.Modules.Audit.Infrastructure;
using IAM.Modules.Identity.Contracts;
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
/// Slice 10.7c (DL-119): an account made while a person link of its owner was in force, where that link has since ended, gets nothing
/// more (no request, no provisioning) until one account admin proposes and a different one approves a review for it.
/// </summary>
public sealed partial class RequestItemParityTests
{
    // The links the review gate reads in this test; null reads the real Identity links.
    private IPersonLinks? _reviewLinks;

    [Fact]
    public async Task AnAccountMadeUnderAnEndedLinkGetsNothingMoreUntilTwoPeopleClearIt()
    {
        var world = await WorldAsync();
        var item = await ApprovedAsync(world, new SubmitItem(world.Beneficiary, world.Standard, world.Primary, null, null, null));

        // The beneficiary's sign-in id was linked to an HR person while its Primary account was made; that link has since ended.
        var linkId = Guid.CreateVersion7();
        _reviewLinks = new EndedFor(world.Beneficiary, linkId);

        // Nothing more is requested onto it: refused and audited, nothing saved.
        await using (var scope = Service(world.Beneficiary, new FixedMatrix(Route(Stage("EntitlementOwner")))))
        {
            (await Should.ThrowAsync<RequestRefusedException>(() => scope.Service.SubmitAsync(new SubmitItem(world.Beneficiary, world.Privileged, world.Primary, null, null, null), Ct)))
                .Refusal.ShouldBe(RequestRefusal.AccountNeedsReview);
        }

        await using (var audit = TestSupport.CreateAudit(db.Provider, db.AuditAppConnectionString))
        {
            (await audit.Events.AsNoTracking().CountAsync(e => e.Action == RequestAuditActions.Refused && e.ActorId == world.Beneficiary && e.PayloadCanonical.Contains("AccountNeedsReview"), Ct))
                .ShouldBe(1, "the refusal is audited");
        }

        // What was approved before the end is blocked before provisioning.
        (await HandleAsync(world, await WorkflowEnvelopeAsync(item, ApprovalAuthorized.MessageType))).ShouldBe(MessageOutcome.Processed);
        (await PlannedAsync(item)).Item.ShouldSatisfyAllConditions(
            i => i.State.ShouldBe(ProvisioningState.Blocked), i => i.Problem.ShouldBe(nameof(BlockReason.AccountNeedsReview)));

        // The owner can't clear their own account even when they are an account admin, and the maker can't approve their own proposal.
        (await Should.ThrowAsync<AccountRefusedException>(() => Reviews(world.Beneficiary, ownerIsAdmin: true).ProposeAsync(world.Primary, linkId, "Mine", Ct))).Refusal.ShouldBe(AccountRefusal.OwnerCannotDecide);
        var proposed = await Reviews(Admin).ProposeAsync(world.Primary, linkId, "Checked with the account's real owner", Ct);
        (await Should.ThrowAsync<AccountRefusedException>(() => Reviews(Admin).ApproveAsync(proposed.Id, null, Ct))).Refusal.ShouldBe(AccountRefusal.MakerCannotDecide);
        (await Should.ThrowAsync<AccountRefusedException>(() => Reviews(world.Beneficiary, ownerIsAdmin: true).ApproveAsync(proposed.Id, null, Ct))).Refusal.ShouldBe(AccountRefusal.OwnerCannotDecide);
        (await Reviews(Checker).ApproveAsync(proposed.Id, "Confirmed", Ct)).State.ShouldBe("Approved");

        // Cleared for its owner: the gate passes, so a new request gets past the account check (and stops only at the earlier one).
        await using (var scope = Service(world.Beneficiary, new FixedMatrix(Route(Stage("EntitlementOwner")))))
        {
            (await Should.ThrowAsync<RequestRefusedException>(() => scope.Service.SubmitAsync(new SubmitItem(world.Beneficiary, world.Standard, world.Primary, null, null, null), Ct)))
                .Refusal.ShouldBe(RequestRefusal.AlreadyRequested);
        }

        (await Should.ThrowAsync<AccountRefusedException>(() => Reviews(Admin).ProposeAsync(world.Primary, linkId, "Again", Ct))).Refusal.ShouldBe(AccountRefusal.ReviewNotNeeded);
    }

    [Fact]
    public async Task WithRealLinksAnAccountRecordedAfterTheEndWaitsAndThePersonGetsNoSecondPrimary()
    {
        // DL-119 h, against the Identity module's own links (no fake): the sign-in id is linked to an HR person, an item is received
        // while the link is in force, the link is ended, and only then is the account recorded.
        var world = await WorldAsync();
        var tag = Guid.NewGuid().ToString("N")[..8];
        var source = $"pilot_{tag}";
        var (_, key) = await PublishAttributeAsync(source);
        var person = await RecordJoinerAsync(source, "e-1", "00141", key, Department, Guid.NewGuid().ToString("N"));
        await LinkAsync(person, world.Beneficiary);
        var received = DateTimeOffset.UtcNow;
        var link = await ActiveLinkAsync(world.Beneficiary);
        await EndLinkAsync(link);

        // The person is then linked to a sign-in id of their own, and a new Primary for it is approved while nothing waits yet.
        var own = $"own-{tag}";
        await LinkAsync(person, own);
        var named = new FixedMatrix(Route(Stage("EntitlementOwner"), Stage("EntitlementOwner", sequence: 2, kind: "Action", fields: ["AccountName"])));
        var primary = await ApprovedAsync(world, new SubmitItem(own, world.Standard, null, "Primary", null, null), named, requester: own);
        await NameAndCompleteAsync(world, primary, named, $"own.{tag}");

        Guid late;
        await using (var accounts = TestSupport.CreateAccount(db.Provider, db.AccountAppConnectionString, new AuditingSaveChangesInterceptor(TimeProvider.System, new FixedActor("system:provisioning"))))
        {
            late = await AccountRecorder(accounts).RecordCreatedAsync(
                new CreatedAccount(Guid.CreateVersion7(), world.Application, "Secondary", $"late.{tag}", $"CN=late-{tag},OU=Users,DC=corp,DC=test", world.Beneficiary, received),
                ActivityTraceId.CreateRandom().ToHexString(), Ct);
        }

        _reviewLinks = null;
        (await Reviews(Admin).NeedsAsync(late, Ct)).ShouldBe([link], "its making began while the link was in force");
        (await Reviews(Admin).NeedsAsync(world.Primary, Ct)).ShouldBeEmpty("made before the link");

        // While the old account waits the approved Primary is blocked before provisioning, and a new request for one is refused.
        (await HandleAsync(world, await WorkflowEnvelopeAsync(primary, ApprovalClosed.MessageType))).ShouldBe(MessageOutcome.Processed);
        (await PlannedAsync(primary)).Item.ShouldSatisfyAllConditions(
            i => i.State.ShouldBe(ProvisioningState.Blocked), i => i.Problem.ShouldBe(nameof(BlockReason.AccountNeedsReview)));
        var matrix = new FixedMatrix(Route(Stage("EntitlementOwner")));
        await using (var scope = Service(own, matrix))
        {
            (await Should.ThrowAsync<RequestRefusedException>(() => scope.Service.SubmitAsync(new SubmitItem(own, world.Standard, null, "Primary", null, null), Ct)))
                .Refusal.ShouldBe(RequestRefusal.AccountNeedsReview);
        }

        // DL-120 d: the HR person, now under their own sign-in id, neither proposes nor decides the review of what was made under the
        // ended link, even as an account admin: the old sign-in id links nobody now, so only the link's own person tells.
        (await Should.ThrowAsync<AccountRefusedException>(() => Reviews(own, ownerIsAdmin: true).ProposeAsync(late, link, "Mine", Ct))).Refusal.ShouldBe(AccountRefusal.OwnerCannotDecide);

        // DL-120 h: nor does their former sign-in id, whose link has ended, act on an account owned by their sign-in id now.
        Guid ownAccount;
        await using (var accounts = TestSupport.CreateAccount(db.Provider, db.AccountAppConnectionString, new AuditingSaveChangesInterceptor(TimeProvider.System, new FixedActor("system:provisioning"))))
        {
            ownAccount = await AccountRecorder(accounts).RecordCreatedAsync(
                new CreatedAccount(Guid.CreateVersion7(), world.Application, "Secondary", $"mine.{tag}", $"CN=mine-{tag},OU=Users,DC=corp,DC=test", own, DateTimeOffset.UtcNow),
                ActivityTraceId.CreateRandom().ToHexString(), Ct);
        }

        (await Should.ThrowAsync<AccountRefusedException>(() => Reviews(world.Beneficiary, ownerIsAdmin: true).ProposeAsync(ownAccount, link, "Former me", Ct)))
            .Refusal.ShouldBe(AccountRefusal.OwnerCannotDecide, "the ended link still says who the former sign-in id was");

        // Two account admins clear the old account for its owner; the new Primary then gets past this check.
        var proposed = await Reviews(Admin).ProposeAsync(late, link, "Made for the sign-in id's real owner", Ct);
        (await Should.ThrowAsync<AccountRefusedException>(() => Reviews(own, ownerIsAdmin: true).ApproveAsync(proposed.Id, null, Ct))).Refusal.ShouldBe(AccountRefusal.OwnerCannotDecide);
        await Reviews(Checker).ApproveAsync(proposed.Id, null, Ct);
        await using (var scope = Service(own, matrix))
        {
            try
            {
                await scope.Service.SubmitAsync(new SubmitItem(own, world.Standard, null, "Primary", null, null), Ct);
            }
            catch (RequestRefusedException refused)
            {
                refused.Refusal.ShouldNotBe(RequestRefusal.AccountNeedsReview);
            }
        }
    }

    [Fact]
    public async Task TheRealEndedLinksQueryAnswersOnlyLinksInForceInTheTimeAskedAbout()
    {
        // DL-119 h, the Identity query itself: in force at some time in [from, to] means approved by `to` and ended after `from`.
        var world = await WorldAsync();
        var tag = Guid.NewGuid().ToString("N")[..8];
        var source = $"pilot_{tag}";
        var (_, key) = await PublishAttributeAsync(source);
        var person = await RecordJoinerAsync(source, "e-1", "00151", key, Department, Guid.NewGuid().ToString("N"));
        var signIn = $"edge-{tag}";
        await LinkAsync(person, signIn);
        var link = await ActiveLinkAsync(signIn);
        await EndLinkAsync(link);

        DateTimeOffset decided, ended;
        await using (var identity = TestSupport.CreateIdentity(db.Provider, db.IdentityAppConnectionString))
        {
            var row = await identity.PersonLinkRequests.AsNoTracking().Where(r => r.Id == link).Select(r => new { r.DecidedAtUtc, r.EndedAtUtc }).SingleAsync(Ct);
            (decided, ended) = (row.DecidedAtUtc!.Value, row.EndedAtUtc!.Value);
        }

        var tick = TimeSpan.FromTicks(10);
        var links = PersonLinkReader();
        (await links.EndedLinksAsync(signIn, decided, decided, Ct)).Select(l => l.LinkId).ShouldBe([link], "approved exactly at the end of the time asked about");
        (await links.EndedLinksAsync(signIn, ended - tick, ended - tick, Ct)).Select(l => l.LinkId).ShouldBe([link], "still in force just before its end");
        (await links.EndedLinksAsync(signIn, ended, ended.AddDays(1), Ct)).ShouldBeEmpty("ended by the start of the time asked about");
        (await links.EndedLinksAsync(signIn, decided.AddDays(-1), decided - tick, Ct)).ShouldBeEmpty("approved only after it");
        (await links.EndedLinksAsync(world.Beneficiary, decided, ended, Ct)).ShouldBeEmpty("another sign-in id's links");
        (await links.EndedSignInIdsAsync(person, Ct)).ShouldBe([signIn]);
    }

    /// <summary>Account reviews (DL-119) with the Account login; the gate reads <see cref="_reviewLinks"/>.</summary>
    private AccountReviewService Reviews(string actor, bool ownerIsAdmin = false)
    {
        var context = TestSupport.CreateAccount(db.Provider, db.AccountAppConnectionString, new AuditingSaveChangesInterceptor(TimeProvider.System, new FixedActor(actor)));
        Track(context);
        var writer = new AuditWriter(TestAudit.Keyring, TestSupport.ProviderFor(db.Provider), TimeProvider.System, new FixedActor(actor),
            new AuditActionCatalog(AccountReviewAuditActions.All.Select(a => new AuditActionRegistration(a))));
        var links = _reviewLinks ?? PersonLinkReader();
        return new AccountReviewService(context, new AccountReviewGate(context, links, ProvisioningTimes.AsRecorded, TestAudit.Trail(db)), writer, TimeProvider.System, TestSupport.ProviderFor(db.Provider), new FixedActor(actor),
            ownerIsAdmin
                ? new Grants((actor, AccessActions.AccountsManage), (actor, AccessActions.AccountsApprove))
                : new Grants((Admin, AccessActions.AccountsManage), (Admin, AccessActions.AccountsRead), (Checker, AccessActions.AccountsApprove), (Checker, AccessActions.AccountsRead)),
            links);
    }

    /// <summary>One sign-in id whose link was in force at any time and has ended (DL-119); nothing else is linked.</summary>
    private sealed class EndedFor(string signIn, Guid linkId) : IPersonLinks
    {
        public Task<Guid?> FindPersonAsync(string signInId, CancellationToken cancellationToken) => Task.FromResult<Guid?>(null);

        public Task<string?> FindSignInAsync(Guid personId, CancellationToken cancellationToken) => Task.FromResult<string?>(null);

        public Task<IReadOnlyList<PersonLinkWindow>> LinkHistoryAsync(Guid personId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<PersonLinkWindow>>([]);

        public Task<Guid?> FindLinkIdAsync(string signInId, CancellationToken cancellationToken) => Task.FromResult<Guid?>(null);

        public Task<bool> HasEndedAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult(id == linkId);

        public Task<DateTimeOffset?> LastEndedAsync(string signInId, CancellationToken cancellationToken) => Task.FromResult<DateTimeOffset?>(null);


        public Task<Guid?> LinkPersonAsync(Guid linkId, CancellationToken cancellationToken) => Task.FromResult<Guid?>(null);

        public Task<Guid?> FindLinkOfPersonAsync(Guid personId, CancellationToken cancellationToken) => Task.FromResult<Guid?>(null);

        public Task<IReadOnlyList<Guid>> PeopleOfSignInAsync(string signInId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<Guid>>([]);

        public Task<IReadOnlyList<string>> SignInIdsOfPersonAsync(Guid personId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<string>>([]);

        public Task<IReadOnlyList<string>> EndedSignInIdsAsync(Guid personId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<string>>([]);

        public Task<IReadOnlyList<EndedPersonLink>> EndedLinksAsync(string signInId, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<EndedPersonLink>>(signInId == signIn ? [new(linkId, DateTimeOffset.MinValue, DateTimeOffset.MaxValue)] : []);
    }
}
