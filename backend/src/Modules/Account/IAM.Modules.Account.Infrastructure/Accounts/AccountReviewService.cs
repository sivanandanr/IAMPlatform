using System.Diagnostics;
using IAM.BuildingBlocks.Abstractions.SecondPerson;
using IAM.BuildingBlocks.Persistence;
using IAM.BuildingBlocks.Security;
using IAM.Modules.Account.Application.Accounts;
using IAM.Modules.Account.Contracts;
using IAM.Modules.Account.Domain.Accounts;
using IAM.Modules.Account.Infrastructure.Persistence;
using IAM.Modules.Audit.Contracts;
using IAM.Modules.Identity.Contracts;
using IAM.Modules.Provisioning.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using AccountEntity = IAM.Modules.Account.Domain.Accounts.Account;

namespace IAM.Modules.Account.Infrastructure.Accounts;

/// <summary>Audit action codes of account reviews (DL-119).</summary>
public static class AccountReviewAuditActions
{
    public const string Proposed = "account.review.proposed";
    public const string Approved = "account.review.cleared";
    public const string Rejected = "account.review.rejected";
    public const string Withdrawn = "account.review.withdrawn";
    public const string Refused = "account.review.refused";
    public const string Target = "account.account";

    public static IReadOnlyList<string> All { get; } = [Proposed, Approved, Rejected, Withdrawn, Refused];
}

/// <summary>
/// Which accounts wait for a review (DL-119): an account owned by a sign-in id, made while a link of that sign-in id was in force, where
/// that link has since ended, and no approved review has cleared it for that link. Read-only; used by Request and Provisioning.
/// Since the DL-122 review an approved review clears an account only when its audit records back it (<see cref="AccountReviewEvidence"/>):
/// a review row written or changed by SQL with the Account login alone clears nothing.
/// </summary>
public sealed class AccountReviewGate(AccountDbContext db, IPersonLinks links, IProvisioningItemTimes items, IAuditTrail trail) : IAccountReviewGate
{
    private const string ApprovedState = nameof(SecondPersonState.Approved);
    private const int AccountsLimit = 100;

    public async Task<bool> NeedsReviewAsync(Guid accountId, CancellationToken cancellationToken)
    {
        var judged = await JudgeAsync(db.Accounts.AsNoTracking().Where(a => a.Id == accountId), cancellationToken).ConfigureAwait(false);
        return judged.TooMany || judged.Waiting.Count > 0;
    }

    public async Task<bool> AnyNeedsReviewAsync(Guid applicationId, string owner, CancellationToken cancellationToken)
    {
        var judged = await JudgeAsync(
            db.Accounts.AsNoTracking().Where(a => a.ApplicationId == applicationId && a.Owner == owner && a.Status != AccountStatus.Closed),
            cancellationToken).ConfigureAwait(false);
        return judged.TooMany || judged.Waiting.Count > 0;
    }

    public async Task<bool> PersonAccountWaitsAsync(Guid applicationId, Guid personId, CancellationToken cancellationToken)
    {
        var signIns = await links.EndedSignInIdsAsync(personId, cancellationToken).ConfigureAwait(false);
        if (signIns.Count > IPersonLinks.EndedLinksLimit)
        {
            return true;
        }

        foreach (var signIn in signIns)
        {
            if (await AnyNeedsReviewAsync(applicationId, signIn, cancellationToken).ConfigureAwait(false))
            {
                return true;
            }
        }

        return false;
    }

    public async Task<bool> LinkedAccountWaitsAsync(Guid applicationId, string signInId, CancellationToken cancellationToken) =>
        await links.FindPersonAsync(signInId, cancellationToken).ConfigureAwait(false) is { } personId
        && await PersonAccountWaitsAsync(applicationId, personId, cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// The ended links the account still needs a review for, oldest first; empty for an unknown account. When there were too many
    /// links to judge the account still waits (<see cref="NeedsReviewAsync"/>), though no review can clear it.
    /// </summary>
    public async Task<IReadOnlyList<Guid>> NeedsAsync(Guid accountId, CancellationToken cancellationToken) =>
        (await JudgeAsync(db.Accounts.AsNoTracking().Where(a => a.Id == accountId), cancellationToken).ConfigureAwait(false))
            .Waiting.GetValueOrDefault(accountId) ?? [];

    /// <summary>
    /// Judges up to 100 accounts of one owner with three queries (DL-119 h): the accounts, the owner's ended links in force at any time
    /// while one of them was being made, and the approved reviews. An account was being made from when its provisioning item was received
    /// (or, for a linked account, when it was recorded) until it was recorded. More than 100 accounts, or too many links, fails closed.
    /// </summary>
    private async Task<Judged> JudgeAsync(IQueryable<AccountEntity> query, CancellationToken cancellationToken)
    {
        var accounts = await query
            .Select(a => new { a.Id, a.Owner, a.MadeFromUtc, a.ProvisioningItemId, Created = EF.Property<DateTimeOffset>(a, AuditColumns.CreatedAtUtc) })
            .OrderBy(a => a.Id).Take(AccountsLimit + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (accounts.Count > AccountsLimit)
        {
            return new Judged(true, []);
        }

        // DL-120 h: an account made by provisioning was being made from no later than its item was received, read with the provisioning
        // login; an item that can't be found means the account could have been made at any time, so every ended link it could fall under
        // counts (fails closed).
        var received = await items.ReceivedAsync([.. accounts.Where(a => a.ProvisioningItemId is not null).Select(a => a.ProvisioningItemId!.Value)], cancellationToken)
            .ConfigureAwait(false);
        DateTimeOffset MadeFrom(Guid? itemId, DateTimeOffset? madeFrom, DateTimeOffset created)
        {
            var made = madeFrom is { } start && start < created ? start : created;
            return itemId is not { } item ? made : received.TryGetValue(item, out var at) ? (at < made ? at : made) : DateTimeOffset.MinValue;
        }

        var waiting = new Dictionary<Guid, IReadOnlyList<Guid>>();
        foreach (var owner in accounts.GroupBy(a => a.Owner, StringComparer.Ordinal))
        {
            // An HR person's own accounts (person:<id>) belong to them whatever their links: the query answers none for them.
            var from = owner.Min(a => MadeFrom(a.ProvisioningItemId, a.MadeFromUtc, a.Created));
            var to = owner.Max(a => a.Created);
            var ended = await links.EndedLinksAsync(owner.Key, from, to, cancellationToken).ConfigureAwait(false);
            if (ended.Count > IPersonLinks.EndedLinksLimit)
            {
                return new Judged(true, []);
            }

            if (ended.Count == 0)
            {
                continue;
            }

            var ids = owner.Select(a => a.Id).ToList();
            var approved = await db.Reviews.AsNoTracking()
                .Where(r => ids.Contains(r.AccountId) && r.State == ApprovedState)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            HashSet<(Guid AccountId, Guid LinkId)> cleared = [];
            foreach (var review in approved)
            {
                if (await AccountReviewEvidence.BackedAsync(trail, review, cancellationToken).ConfigureAwait(false))
                {
                    cleared.Add((review.AccountId, review.LinkId));
                }
            }
            foreach (var account in owner)
            {
                var made = MadeFrom(account.ProvisioningItemId, account.MadeFromUtc, account.Created);
                var needed = ended
                    .Where(l => made < l.ToUtc && account.Created >= l.FromUtc && !cleared.Contains((account.Id, l.LinkId)))
                    .OrderBy(l => l.FromUtc).Select(l => l.LinkId).ToList();
                if (needed.Count > 0)
                {
                    waiting[account.Id] = needed;
                }
            }
        }

        return new Judged(false, waiting);
    }

    private sealed record Judged(bool TooMany, Dictionary<Guid, IReadOnlyList<Guid>> Waiting);
}

/// <summary>
/// Account reviews (DL-119). Each step and its audit event are saved in one transaction; every refusal, including a missing permission,
/// is audited as denied with its code. Permissions are checked here as well as at the endpoint (ADR-0008).
/// </summary>
public sealed class AccountReviewService(
    AccountDbContext db,
    AccountReviewGate gate,
    IAuditWriter audit,
    TimeProvider clock,
    IIamDatabaseProvider databaseProvider,
    IAuditActorAccessor actorAccessor,
    IPermissionEvaluator permissions,
    IPersonLinks links) : IAccountReviews
{
    private const string PersonOwnerPrefix = "person:";

    private const string ProposedState = nameof(SecondPersonState.Proposed);

    public async Task<IReadOnlyList<Guid>> NeedsAsync(Guid accountId, CancellationToken cancellationToken)
    {
        await RequireAsync(Actor(), AccountAuditActions.ReadAction, AccountRefusal.NotAllowed, cancellationToken).ConfigureAwait(false);
        return await gate.NeedsAsync(accountId, cancellationToken).ConfigureAwait(false);
    }

    public async Task<AccountReviewView> ProposeAsync(Guid accountId, Guid linkId, string reason, CancellationToken cancellationToken)
    {
        var actor = Actor();
        var owner = await db.Accounts.AsNoTracking().Where(a => a.Id == accountId).Select(a => a.Owner).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false)
            ?? throw new AccountNotFoundException();
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        AccountReview review;
        try
        {
            await RequireAsync(actor, AccountAuditActions.ManageAction, AccountRefusal.NotAllowed, cancellationToken).ConfigureAwait(false);
            review = AccountReview.Propose(Guid.CreateVersion7(), accountId, linkId, owner, actor, reason, Now());
            await RequireNotSamePersonAsync(actor, review, cancellationToken).ConfigureAwait(false);
            if (!(await gate.NeedsAsync(accountId, cancellationToken).ConfigureAwait(false)).Contains(linkId))
            {
                throw new AccountRefusedException(AccountRefusal.ReviewNotNeeded);
            }

            if (await db.Reviews.AnyAsync(r => r.AccountId == accountId && r.LinkId == linkId && r.State == ProposedState, cancellationToken).ConfigureAwait(false))
            {
                throw new AccountRefusedException(AccountRefusal.AlreadyPending);
            }
        }
        catch (AccountRefusedException refusal)
        {
            await RefuseAsync(tx, accountId, "propose", refusal, null, cancellationToken).ConfigureAwait(false);
            throw;
        }

        db.Reviews.Add(new AccountReviewRow
        {
            Id = review.Id,
            AccountId = review.AccountId,
            LinkId = review.LinkId,
            Owner = review.Owner,
            Maker = review.Maker,
            Reason = review.Reason,
            ProposedAtUtc = review.ProposedAtUtc,
            State = review.State.ToString(),
        });
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        await audit.AppendAsync(tx.GetDbTransaction(), Event(AccountReviewAuditActions.Proposed, review, review.Reason), cancellationToken).ConfigureAwait(false);
        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        return View(review);
    }

    public async Task<AccountReviewView?> FindAsync(Guid reviewId, CancellationToken cancellationToken)
    {
        await RequireAsync(Actor(), AccountAuditActions.ReadAction, AccountRefusal.NotAllowed, cancellationToken).ConfigureAwait(false);
        var row = await db.Reviews.AsNoTracking().SingleOrDefaultAsync(r => r.Id == reviewId, cancellationToken).ConfigureAwait(false);
        return row is null ? null : View(Restore(row));
    }

    public Task<AccountReviewView> ApproveAsync(Guid reviewId, string? reason, CancellationToken cancellationToken) =>
        DecideAsync(reviewId, "approve", AccountReviewAuditActions.Approved, async (review, actor) =>
        {
            review.RequireDecider(actor);
            await RequireAsync(actor, AccountAuditActions.ApproveAction, AccountRefusal.NotAllowed, cancellationToken).ConfigureAwait(false);
            await RequireNotSamePersonAsync(actor, review, cancellationToken, decider: true).ConfigureAwait(false);
            await RequireAsync(review.Maker, AccountAuditActions.ManageAction, AccountRefusal.MakerNoLongerAllowed, cancellationToken).ConfigureAwait(false);
            review.Approve(actor, reason, Now());
        }, cancellationToken);

    public Task<AccountReviewView> RejectAsync(Guid reviewId, string reason, CancellationToken cancellationToken) =>
        DecideAsync(reviewId, "reject", AccountReviewAuditActions.Rejected, async (review, actor) =>
        {
            review.RequireDecider(actor);
            await RequireAsync(actor, AccountAuditActions.ApproveAction, AccountRefusal.NotAllowed, cancellationToken).ConfigureAwait(false);
            await RequireNotSamePersonAsync(actor, review, cancellationToken, decider: true).ConfigureAwait(false);
            review.Reject(actor, reason, Now());
        }, cancellationToken);

    public Task<AccountReviewView> WithdrawAsync(Guid reviewId, string? reason, CancellationToken cancellationToken) =>
        DecideAsync(reviewId, "withdraw", AccountReviewAuditActions.Withdrawn, async (review, actor) =>
        {
            await RequireAsync(actor, AccountAuditActions.ManageAction, AccountRefusal.NotAllowed, cancellationToken).ConfigureAwait(false);
            review.Withdraw(actor, reason, Now());
        }, cancellationToken);

    private async Task<AccountReviewView> DecideAsync(Guid reviewId, string step, string action, Func<AccountReview, string, Task> decide, CancellationToken cancellationToken)
    {
        var actor = Actor();
        var row = await db.Reviews.SingleOrDefaultAsync(r => r.Id == reviewId, cancellationToken).ConfigureAwait(false) ?? throw new AccountNotFoundException();
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        AccountReview review;
        try
        {
            review = Restore(row);
            await decide(review, actor).ConfigureAwait(false);
        }
        catch (AccountRefusedException refusal)
        {
            await RefuseAsync(tx, row.AccountId, step, refusal, reviewId, cancellationToken).ConfigureAwait(false);
            throw;
        }

        row.State = review.State.ToString();
        row.Checker = review.Checker;
        row.DecisionReason = review.DecisionReason;
        row.DecidedAtUtc = review.DecidedAtUtc;
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        await audit.AppendAsync(tx.GetDbTransaction(), Event(action, review, review.DecisionReason), cancellationToken).ConfigureAwait(false);
        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        return View(review);
    }

    private static AccountReview Restore(AccountReviewRow row) => AccountReview.Restore(
        row.Id, row.AccountId, row.LinkId, row.Owner, row.Maker, row.Reason, row.ProposedAtUtc,
        row.State switch
        {
            nameof(SecondPersonState.Proposed) => SecondPersonState.Proposed,
            nameof(SecondPersonState.Approved) => SecondPersonState.Approved,
            nameof(SecondPersonState.Rejected) => SecondPersonState.Rejected,
            nameof(SecondPersonState.Withdrawn) => SecondPersonState.Withdrawn,
            _ => 0,
        },
        row.Checker, row.DecisionReason, row.DecidedAtUtc);

    /// <summary>
    /// DL-120 d: someone whose own sign-in id is linked to the HR person who owns the account, or to the person of the link the review is
    /// about, is that person under another sign-in id and may not propose or decide it.
    /// </summary>
    private async Task RequireNotSamePersonAsync(string actor, AccountReview review, CancellationToken cancellationToken, bool decider = false)
    {
        // DL-120 h: every HR person the actor's sign-in id was ever linked to, in force or ended; too many to judge is refused.
        var actorPeople = await links.PeopleOfSignInAsync(actor, cancellationToken).ConfigureAwait(false);
        if (actorPeople.Count > IPersonLinks.EndedLinksLimit || await AboutThemAsync(actorPeople, review, cancellationToken).ConfigureAwait(false))
        {
            throw new AccountRefusedException(AccountRefusal.OwnerCannotDecide);
        }

        if (!decider)
        {
            return;
        }

        // DL-120 i: whoever decides was never linked to one same HR person as the maker, so one person can't propose and decide a review.
        // DL-120 j: and the maker is checked again against the account's owner, as linked now, so a proposal made before its maker was
        // linked to the owner's person isn't decided.
        var makerPeople = await links.PeopleOfSignInAsync(review.Maker, cancellationToken).ConfigureAwait(false);
        if (makerPeople.Count > IPersonLinks.EndedLinksLimit || makerPeople.Any(actorPeople.Contains))
        {
            throw new AccountRefusedException(AccountRefusal.MakerCannotDecide);
        }

        if (await AboutThemAsync(makerPeople, review, cancellationToken).ConfigureAwait(false))
        {
            throw new AccountRefusedException(AccountRefusal.OwnerCannotDecide);
        }
    }

    /// <summary>Whether a review is about one of these people: the account's owner, or the ended link's person (DL-120 d). Fails closed.</summary>
    private async Task<bool> AboutThemAsync(IReadOnlyList<Guid> people, AccountReview review, CancellationToken cancellationToken)
    {
        if (people.Count == 0)
        {
            return false;
        }

        IReadOnlyList<Guid> ownerPeople = review.Owner.StartsWith(PersonOwnerPrefix, StringComparison.Ordinal)
            ? Guid.TryParse(review.Owner.AsSpan(PersonOwnerPrefix.Length), out var person) ? [person] : []
            : await links.PeopleOfSignInAsync(review.Owner, cancellationToken).ConfigureAwait(false);
        return ownerPeople.Count > IPersonLinks.EndedLinksLimit || ownerPeople.Any(people.Contains)
            || (await links.LinkPersonAsync(review.LinkId, cancellationToken).ConfigureAwait(false) is { } linkPerson && people.Contains(linkPerson));
    }

    private async Task RequireAsync(string person, string action, AccountRefusal refusal, CancellationToken cancellationToken)
    {
        if (!await permissions.CanAsync(person, action, cancellationToken).ConfigureAwait(false))
        {
            throw new AccountRefusedException(refusal);
        }
    }

    private string Actor() =>
        actorAccessor.CurrentActor is { Length: > 0 } actor ? actor : throw new AccountRefusedException(AccountRefusal.NotAllowed);

    private DateTimeOffset Now() => UtcMicrosecondConverter.TruncateToMicroseconds(clock.GetUtcNow());

    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException || databaseProvider.IsUniqueViolation(ex) || databaseProvider.IsConcurrencyFailure(ex))
        {
            throw new AccountConflictException("The account review was changed by someone else; reload it and try again.", ex);
        }
    }

    private async Task RefuseAsync(IDbContextTransaction tx, Guid accountId, string step, AccountRefusedException refusal, Guid? reviewId, CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        List<AuditPayloadField> payload = [Field("step", step), Field("refusal", (refusal.Refusal ?? AccountRefusal.InvalidRecord).ToString())];
        if (reviewId is { } id)
        {
            payload.Add(Field("reviewId", id.ToString()));
        }

        await audit.AppendAsync(tx.GetDbTransaction(), new AuditEventRecord
        {
            Action = AccountReviewAuditActions.Refused,
            TargetType = AccountReviewAuditActions.Target,
            TargetId = accountId.ToString(),
            Outcome = AuditOutcome.Denied,
            OccurredAtUtc = Now(),
            CorrelationId = Activity.Current?.TraceId.ToHexString() ?? Guid.NewGuid().ToString("N"),
            Payload = [.. payload],
        }, cancellationToken).ConfigureAwait(false);
        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private AuditEventRecord Event(string action, AccountReview review, string? reason) => new()
    {
        Action = action,
        TargetType = AccountReviewAuditActions.Target,
        TargetId = review.AccountId.ToString(),
        Outcome = AuditOutcome.Succeeded,
        OccurredAtUtc = Now(),
        CorrelationId = Activity.Current?.TraceId.ToHexString() ?? Guid.NewGuid().ToString("N"),
        Reason = reason,
        Payload =
        [
            Field("reviewId", review.Id.ToString()),
            Field("linkId", review.LinkId.ToString()),
            Field("owner", review.Owner),
            Field("maker", review.Maker),
            Field("state", review.State.ToString()),
        ],
    };

    private static AuditPayloadField Field(string name, string value) => new(name, value, AuditFieldClass.Plain);

    private static AccountReviewView View(AccountReview r) => new(
        r.Id, r.AccountId, r.LinkId, r.Owner, r.Maker, r.Reason, r.ProposedAtUtc, r.State.ToString(), r.Checker, r.DecisionReason, r.DecidedAtUtc);
}
