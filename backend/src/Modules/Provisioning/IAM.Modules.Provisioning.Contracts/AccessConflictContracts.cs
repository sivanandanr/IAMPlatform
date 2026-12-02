namespace IAM.Modules.Provisioning.Contracts;

/// <summary>
/// The answer of an SoD check (DL-116): the active rules the entitlement would break with what the person holds or has planned, and
/// whether there was too much to judge (then the check fails closed, CLAUDE.md rule 3). Rule ids only, never people or values.
/// </summary>
public sealed record AccessConflictCheck(IReadOnlyList<Guid> RuleIds, bool TooMuchToJudge)
{
    public bool Conflicts => TooMuchToJudge || RuleIds.Count > 0;
}

/// <summary>
/// Checks requested access against SoD rules (DL-116, part of R-043): the entitlement together with everything the person holds or is
/// about to get through provisioning (planned, running or succeeded items under their sign-in id and, once linked, their HR person), the
/// BIRTHRIGHT_AUTO grants planned for their linked HR person, and any other pending entitlements the caller names (their own waiting
/// requests). Read-only.
/// </summary>
public interface IAccessConflicts
{
    /// <summary>The most other pending entitlements a caller may name.</summary>
    const int MaxAlsoPending = 200;

    /// <param name="beneficiary">The sign-in id the access is for, or an HR person's own owner id (<c>person:&lt;id&gt;</c>) for a birthright item.</param>
    /// <param name="entitlementId">The entitlement being requested or provisioned.</param>
    /// <param name="alsoPending">Other entitlements waiting for the same person (at most <see cref="MaxAlsoPending"/>).</param>
    /// <param name="excludingItemId">A provisioning item not to count (the one being re-checked), or null.</param>
    Task<AccessConflictCheck> CheckAsync(string beneficiary, Guid entitlementId, IReadOnlyCollection<Guid> alsoPending, Guid? excludingItemId, CancellationToken cancellationToken);
}
