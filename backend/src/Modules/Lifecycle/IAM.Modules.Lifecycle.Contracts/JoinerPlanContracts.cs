namespace IAM.Modules.Lifecycle.Contracts;

/// <summary>
/// One BIRTHRIGHT_AUTO grant of a joiner plan (DL-114) as provisioning sees it (DL-115): ids, versions and hashes only, never a value or
/// an employee id. Its id is the plan item's, and becomes the provisioning item's, so taking it twice plans it once.
/// </summary>
public sealed record JoinerPlanGrant(
    Guid PlanItemId,
    Guid PlanId,
    Guid HrEventId,
    Guid PersonId,
    string Source,
    string CorrelationId,
    Guid PolicyId,
    string PolicyKey,
    Guid PolicyVersionId,
    int PolicyVersionNumber,
    string PolicyContentHash,
    string PolicyCompiledHash,
    Guid EntitlementId,
    int EntitlementVersion,
    string EntitlementContentHash,
    string Classification,
    DateOnly ProvisionFrom)
{
    public override string ToString() => $"{nameof(JoinerPlanGrant)} {PlanItemId:D}";
}

/// <summary>
/// Read-only view of joiner plans for provisioning (DL-115). Plans never change once saved, so what this returns is what was planned.
/// </summary>
public interface IJoinerPlanItems
{
    /// <summary>The most grants one page returns.</summary>
    const int MaxPage = 500;

    /// <summary>The plan item if it exists and is BIRTHRIGHT_AUTO, else null.</summary>
    Task<JoinerPlanGrant?> FindAsync(Guid planItemId, CancellationToken cancellationToken);

    /// <summary>
    /// BIRTHRIGHT_AUTO grants whose provision date is from <paramref name="firstDate"/> to <paramref name="lastDate"/>, ordered by that date then
    /// plan item id (append-only, so a page never moves), skipping <paramref name="skip"/>, at most <paramref name="limit"/> (capped at
    /// <see cref="MaxPage"/>).
    /// </summary>
    Task<IReadOnlyList<JoinerPlanGrant>> ListDueAsync(DateOnly firstDate, DateOnly lastDate, int skip, int limit, CancellationToken cancellationToken);

    /// <summary>
    /// The person's BIRTHRIGHT_AUTO grants, taken or not (DL-116: what a request's SoD check counts as planned for them), ordered by plan
    /// item id, at most <see cref="MaxPage"/> plus one so a caller can tell there are too many to judge.
    /// </summary>
    Task<IReadOnlyList<JoinerPlanGrant>> ListForPersonAsync(Guid personId, CancellationToken cancellationToken);
}
