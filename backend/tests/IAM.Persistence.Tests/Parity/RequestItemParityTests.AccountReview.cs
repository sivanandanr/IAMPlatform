using IAM.BuildingBlocks.Messaging;
using IAM.BuildingBlocks.Persistence;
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

    /// <summary>Account reviews (DL-119) with the Account login; the gate reads <see cref="_reviewLinks"/>.</summary>
    private AccountReviewService Reviews(string actor, bool ownerIsAdmin = false)
    {
        var context = TestSupport.CreateAccount(db.Provider, db.AccountAppConnectionString, new AuditingSaveChangesInterceptor(TimeProvider.System, new FixedActor(actor)));
        Track(context);
        var writer = new AuditWriter(TestSupport.ProviderFor(db.Provider), TimeProvider.System, new FixedActor(actor),
            new AuditActionCatalog(AccountReviewAuditActions.All.Select(a => new AuditActionRegistration(a))));
        return new AccountReviewService(context, new AccountReviewGate(context, _reviewLinks ?? PersonLinkReader()), writer, TimeProvider.System, TestSupport.ProviderFor(db.Provider), new FixedActor(actor),
            ownerIsAdmin
                ? new Grants((actor, AccessActions.AccountsManage), (actor, AccessActions.AccountsApprove))
                : new Grants((Admin, AccessActions.AccountsManage), (Admin, AccessActions.AccountsRead), (Checker, AccessActions.AccountsApprove), (Checker, AccessActions.AccountsRead)));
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

        public Task<IReadOnlyList<EndedPersonLink>> EndedLinksAsync(string signInId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<EndedPersonLink>>(signInId == signIn ? [new(linkId, DateTimeOffset.MinValue, DateTimeOffset.MaxValue)] : []);
    }
}
