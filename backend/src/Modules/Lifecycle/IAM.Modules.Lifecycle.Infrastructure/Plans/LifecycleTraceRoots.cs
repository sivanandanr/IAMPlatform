using IAM.Modules.Audit.Contracts;
using IAM.Modules.Lifecycle.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace IAM.Modules.Lifecycle.Infrastructure.Plans;

/// <summary>The correlation ids of a person's HR events and joiner plans (DL-116), for their audit trace. Read-only.</summary>
public sealed class LifecycleTraceRoots(LifecycleDbContext db) : IPersonTraceRoots
{
    public async Task<IReadOnlyList<string>> CorrelationIdsAsync(Guid personId, int max, CancellationToken cancellationToken)
    {
        var take = Math.Clamp(max, 0, 1000);
        var events = await db.HrEvents.AsNoTracking().Where(e => e.PersonId == personId)
            .OrderByDescending(e => e.Id).Select(e => e.CorrelationId).Take(take).ToListAsync(cancellationToken).ConfigureAwait(false);
        var plans = await db.JoinerPlans.AsNoTracking().Where(p => p.PersonId == personId)
            .OrderByDescending(p => p.Id).Select(p => p.CorrelationId).Take(take).ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. events.Concat(plans).Distinct(StringComparer.Ordinal).Take(take)];
    }
}
