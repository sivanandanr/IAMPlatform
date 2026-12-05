namespace IAM.Modules.Account.Application.Accounts;

/// <summary>A two-person review of an account made under an ended person link (DL-119): ids and who decided.</summary>
public sealed record AccountReviewView(
    Guid Id, Guid AccountId, Guid LinkId, string Owner, string Maker, string Reason, DateTimeOffset ProposedAtUtc, string State, string? Checker, string? DecisionReason, DateTimeOffset? DecidedAtUtc);

/// <summary>
/// Reviews of accounts made under a person link that was later ended (DL-119). One account admin proposes, a different one approves;
/// neither may be the account's owner. Approved, the account is cleared for its owner. Every step and refusal is audited.
/// </summary>
public interface IAccountReviews
{
    /// <summary>The ended links the account still needs a review for (DL-119); empty when it needs none.</summary>
    Task<IReadOnlyList<Guid>> NeedsAsync(Guid accountId, CancellationToken cancellationToken);

    Task<AccountReviewView> ProposeAsync(Guid accountId, Guid linkId, string reason, CancellationToken cancellationToken);

    Task<AccountReviewView?> FindAsync(Guid reviewId, CancellationToken cancellationToken);

    Task<AccountReviewView> ApproveAsync(Guid reviewId, string? reason, CancellationToken cancellationToken);

    Task<AccountReviewView> RejectAsync(Guid reviewId, string reason, CancellationToken cancellationToken);

    Task<AccountReviewView> WithdrawAsync(Guid reviewId, string? reason, CancellationToken cancellationToken);
}
