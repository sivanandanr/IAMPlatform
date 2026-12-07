using IAM.Modules.Account.Infrastructure.Persistence;
using IAM.Modules.Audit.Contracts;

namespace IAM.Modules.Account.Infrastructure.Accounts;

/// <summary>
/// Whether an approved account review is backed by its audit records (DL-122 review, after the DL-120 pattern): the review row is written
/// with the Account login and its records with the audit key (DL-121), so a row inserted as Proposed and then updated to Approved by SQL
/// alone clears nothing. The trail must hold exactly one proven <c>Succeeded</c> proposal by the row's maker and exactly one proven
/// approval by its checker, each naming the same review, account link, owner and maker, the proposal first, and nothing withdrawing or
/// rejecting it. Fails closed: too many records, or none, is not backed.
/// </summary>
public static class AccountReviewEvidence
{
    /// <summary>The most decision records one review may have; a real one has two.</summary>
    public const int MaxAuditEvents = 20;

    private const string Succeeded = "Succeeded";

    private static readonly string[] Actions =
        [AccountReviewAuditActions.Proposed, AccountReviewAuditActions.Approved, AccountReviewAuditActions.Rejected, AccountReviewAuditActions.Withdrawn];

    public static async Task<bool> BackedAsync(IAuditTrail trail, AccountReviewRow review, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(trail);
        ArgumentNullException.ThrowIfNull(review);
        IReadOnlyList<AuditTrailEntry> entries;
        try
        {
            entries = await trail.ForTargetMentioningAsync(
                AccountReviewAuditActions.Target, review.AccountId.ToString(), Actions, review.Id.ToString(), MaxAuditEvents, cancellationToken).ConfigureAwait(false);
        }
        catch (AuditTrailTooLongException)
        {
            return false;
        }

        return Backs(review, entries);
    }

    /// <summary>Whether these records back the approved review row.</summary>
    public static bool Backs(AccountReviewRow review, IReadOnlyList<AuditTrailEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(review);
        ArgumentNullException.ThrowIfNull(entries);
        if (review.Checker is null || string.Equals(review.Checker, review.Maker, StringComparison.Ordinal) || entries.Any(e => !e.Intact))
        {
            return false;
        }

        var mine = entries.Where(e => e.Outcome == Succeeded && Field(e, "reviewId") == review.Id.ToString()).ToList();
        var proposed = mine.FindAll(e => e.Action == AccountReviewAuditActions.Proposed);
        var approved = mine.FindAll(e => e.Action == AccountReviewAuditActions.Approved);
        return proposed.Count == 1 && approved.Count == 1
            && Agrees(proposed[0], review, "Proposed", review.Maker) && Agrees(approved[0], review, "Approved", review.Checker)
            && proposed[0].Seq < approved[0].Seq
            && !mine.Exists(e => e.Action is AccountReviewAuditActions.Rejected or AccountReviewAuditActions.Withdrawn);
    }

    private static bool Agrees(AuditTrailEntry record, AccountReviewRow review, string state, string actor) =>
        string.Equals(record.ActorId, actor, StringComparison.Ordinal)
        && Field(record, "linkId") == review.LinkId.ToString()
        && string.Equals(Field(record, "owner"), review.Owner, StringComparison.Ordinal)
        && string.Equals(Field(record, "maker"), review.Maker, StringComparison.Ordinal)
        && string.Equals(Field(record, "state"), state, StringComparison.Ordinal);

    private static string? Field(AuditTrailEntry record, string name) => record.Payload.TryGetValue(name, out var value) ? value : null;
}
