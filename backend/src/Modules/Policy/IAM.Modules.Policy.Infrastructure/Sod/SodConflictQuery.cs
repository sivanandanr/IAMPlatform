using IAM.Modules.Policy.Domain.Sod;
using IAM.Modules.Policy.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace IAM.Modules.Policy.Infrastructure.Sod;

/// <summary>
/// The active SoD rules among a set of entitlements (DL-112). It needs only the policy schema, so the SoD check other
/// modules call (<see cref="SodRuleDirectory"/>) doesn't depend on the checks a policy change needs, such as the workgroup
/// directory (DL-128).
/// </summary>
public static class SodConflictQuery
{
    /// <summary>Active SoD rules both of whose entitlements are in <paramref name="entitlementIds"/>.</summary>
    public static async Task<IReadOnlyList<SodRule>> ActiveAsync(PolicyDbContext db, IReadOnlyCollection<Guid> entitlementIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(entitlementIds);
        if (entitlementIds.Count < 2)
        {
            return [];
        }

        var ids = entitlementIds.Distinct().ToList();
        return await db.SodRules.AsNoTracking()
            .Where(r => r.State == SodRuleState.Active && ids.Contains(r.FirstEntitlementId) && ids.Contains(r.SecondEntitlementId))
            .OrderBy(r => r.Key)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }
}
