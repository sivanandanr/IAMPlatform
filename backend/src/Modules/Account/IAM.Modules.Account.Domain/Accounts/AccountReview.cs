using IAM.BuildingBlocks.Abstractions.SecondPerson;

namespace IAM.Modules.Account.Domain.Accounts;

/// <summary>
/// A two-person review of an account made under a person link that was later ended (DL-119, owner decisions: accounts made while the
/// link was in force; approved means cleared for the account's owner; account admins decide). One person with
/// <c>account.accounts.manage</c> proposes it with a reason; a different person with <c>account.accounts.approve</c> approves it.
/// Neither may be the account's owner. Until it is approved, nothing new is added onto the account and birthright doesn't reuse it.
/// </summary>
public sealed class AccountReview
{
    private readonly SecondPersonDecision _decision;

    private AccountReview(Guid id, Guid accountId, Guid linkId, string owner, SecondPersonDecision decision)
    {
        Id = id;
        AccountId = accountId;
        LinkId = linkId;
        Owner = owner;
        _decision = decision;
    }

    public Guid Id { get; }

    public Guid AccountId { get; }

    /// <summary>The ended person link the account was made under.</summary>
    public Guid LinkId { get; }

    /// <summary>The account's owner, kept so the owner never decides its review.</summary>
    public string Owner { get; }

    public string Maker => _decision.Maker;

    public string Reason => _decision.Reason;

    public DateTimeOffset ProposedAtUtc => _decision.ProposedAtUtc;

    public SecondPersonState State => _decision.State;

    public string? Checker => _decision.Checker;

    public string? DecisionReason => _decision.DecisionReason;

    public DateTimeOffset? DecidedAtUtc => _decision.DecidedAtUtc;

    public static AccountReview Propose(Guid id, Guid accountId, Guid linkId, string owner, string maker, string? reason, DateTimeOffset now)
    {
        if (id == Guid.Empty || accountId == Guid.Empty || linkId == Guid.Empty || !SecondPersonText.IsPerson(owner))
        {
            throw new AccountRefusedException(AccountRefusal.InvalidRecord);
        }

        if (string.Equals(owner, maker, StringComparison.Ordinal))
        {
            throw new AccountRefusedException(AccountRefusal.OwnerCannotDecide);
        }

        return new AccountReview(id, accountId, linkId, owner, AccountSecondPerson.Shared(() => SecondPersonDecision.Propose(maker, reason, now)));
    }

    public static AccountReview Restore(
        Guid id,
        Guid accountId,
        Guid linkId,
        string owner,
        string maker,
        string reason,
        DateTimeOffset proposedAtUtc,
        SecondPersonState state,
        string? checker,
        string? decisionReason,
        DateTimeOffset? decidedAtUtc)
    {
        if (id == Guid.Empty || accountId == Guid.Empty || linkId == Guid.Empty || !SecondPersonText.IsPerson(owner)
            || string.Equals(owner, maker, StringComparison.Ordinal) || (checker is not null && string.Equals(owner, checker, StringComparison.Ordinal)))
        {
            throw new AccountRefusedException(AccountRefusal.InvalidRecord);
        }

        try
        {
            return new AccountReview(id, accountId, linkId, owner, SecondPersonDecision.Restore(maker, reason, proposedAtUtc, state, checker, decisionReason, decidedAtUtc));
        }
        catch (SecondPersonRefusedException ex)
        {
            throw new AccountRefusedException(AccountRefusal.InvalidRecord, ex);
        }
    }

    /// <summary>The checker may decide: not the maker, and not the account's owner.</summary>
    public void RequireDecider(string checker)
    {
        AccountSecondPerson.Shared(() => _decision.RequireDecider(checker));
        if (string.Equals(checker, Owner, StringComparison.Ordinal))
        {
            throw new AccountRefusedException(AccountRefusal.OwnerCannotDecide);
        }
    }

    /// <summary>Clears the account for its owner (DL-119).</summary>
    public void Approve(string checker, string? reason, DateTimeOffset now)
    {
        RequireDecider(checker);
        AccountSecondPerson.Shared(() => SecondPersonDecision.RequireOptionalReason(reason));
        AccountSecondPerson.Shared(() => _decision.Approve(checker, reason, now));
    }

    public void Reject(string checker, string? reason, DateTimeOffset now)
    {
        RequireDecider(checker);
        AccountSecondPerson.Shared(() => _decision.Reject(checker, reason, now));
    }

    public void Withdraw(string actor, string? reason, DateTimeOffset now) => AccountSecondPerson.Shared(() => _decision.Withdraw(actor, reason, now));
}
