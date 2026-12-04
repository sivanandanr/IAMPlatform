using IAM.Modules.Audit.Contracts;
using IAM.Modules.Lifecycle.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace IAM.Modules.Lifecycle.Infrastructure.Plans;

/// <summary>
/// The correlation ids of a person's HR events and joiner plans (DL-116), for their audit trace, newest first by when they were received
/// or planned, one entry per correlation id and ties broken by the id (DL-117). Read-only.
/// </summary>
public sealed class LifecycleTraceRoots(LifecycleDbContext db) : IPersonTraceRoots
{
    public async Task<IReadOnlyList<string>> CorrelationIdsAsync(Guid personId, int max, CancellationToken cancellationToken)
    {
        // One row per correlation id from each table, then merged by time: the newest take overall, ties by the id (a binary-collated
        // code, so both engines agree), so a person with many HR events still has their newest joiner plans followed (DL-117).
        var take = Math.Clamp(max, 0, 1000);
        var events = await db.HrEvents.AsNoTracking().Where(e => e.PersonId == personId)
            .GroupBy(e => e.CorrelationId)
            .Select(g => new { CorrelationId = g.Key, Latest = g.Max(e => e.ReceivedAtUtc) })
            .OrderByDescending(g => g.Latest).ThenBy(g => g.CorrelationId)
            .Take(take).ToListAsync(cancellationToken).ConfigureAwait(false);
        var plans = await db.JoinerPlans.AsNoTracking().Where(p => p.PersonId == personId)
            .GroupBy(p => p.CorrelationId)
            .Select(g => new { CorrelationId = g.Key, Latest = g.Max(p => p.PlannedAtUtc) })
            .OrderByDescending(g => g.Latest).ThenBy(g => g.CorrelationId)
            .Take(take).ToListAsync(cancellationToken).ConfigureAwait(false);
        return Merge(events.Select(e => (e.CorrelationId, e.Latest)), plans.Select(p => (p.CorrelationId, p.Latest)), take);
    }

    /// <summary>
    /// Merges the newest HR-event and joiner-plan roots (each at most <paramref name="take"/>, one per correlation id) into the newest
    /// <paramref name="take"/> overall: an id in both takes its later time; ties by the id. An id cut from one table's list is outranked
    /// there by <paramref name="take"/> others, so it could never belong in the merged top <paramref name="take"/> either.
    /// </summary>
    public static IReadOnlyList<string> Merge(IEnumerable<(string CorrelationId, DateTimeOffset Latest)> events, IEnumerable<(string CorrelationId, DateTimeOffset Latest)> plans, int take) =>
        [.. events.Concat(plans)
            .GroupBy(r => r.CorrelationId, StringComparer.Ordinal)
            .Select(g => (CorrelationId: g.Key, Latest: g.Max(r => r.Latest)))
            .OrderByDescending(r => r.Latest).ThenBy(r => r.CorrelationId, StringComparer.Ordinal)
            .Take(take)
            .Select(r => r.CorrelationId)];
}
