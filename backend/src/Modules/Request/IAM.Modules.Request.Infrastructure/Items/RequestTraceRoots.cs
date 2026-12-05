using IAM.Modules.Audit.Contracts;
using IAM.Modules.Identity.Contracts;
using IAM.Modules.Request.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace IAM.Modules.Request.Infrastructure.Items;

/// <summary>
/// The correlation ids of the requests made for a person's linked sign-in id (DL-116), for their audit trace. A person with no link has
/// none. Read-only.
/// </summary>
public sealed class RequestTraceRoots(RequestDbContext db, IPersonLinks links) : IPersonTraceRoots
{
    public async Task<IReadOnlyList<string>> CorrelationIdsAsync(Guid personId, int max, CancellationToken cancellationToken)
    {
        // Every sign-in id the person was linked to, only for the time each link was in force (DL-118 i): a sign-in id later linked to
        // someone else never brings their requests here.
        var windows = await links.LinkHistoryAsync(personId, cancellationToken).ConfigureAwait(false);
        var take = Math.Clamp(max, 0, 1000);
        List<(string CorrelationId, DateTimeOffset Latest)> found = [];
        foreach (var window in windows)
        {
            var (signIn, from, to) = (window.SignInId, window.FromUtc, window.ToUtc);
            found.AddRange((await db.Items.AsNoTracking()
                .Where(i => i.Beneficiary == signIn && i.CorrelationId != null && i.SubmittedAtUtc >= from && (to == null || i.SubmittedAtUtc < to))
                .GroupBy(i => i.CorrelationId!)
                .Select(g => new { CorrelationId = g.Key, Latest = g.Max(i => i.SubmittedAtUtc) })
                .OrderByDescending(g => g.Latest).ThenBy(g => g.CorrelationId)
                .Take(take)
                .ToListAsync(cancellationToken).ConfigureAwait(false)).Select(g => (g.CorrelationId, g.Latest)));
        }

        return [.. found
            .GroupBy(r => r.CorrelationId, StringComparer.Ordinal)
            .Select(g => (CorrelationId: g.Key, Latest: g.Max(r => r.Latest)))
            .OrderByDescending(r => r.Latest).ThenBy(r => r.CorrelationId, StringComparer.Ordinal)
            .Take(take)
            .Select(r => r.CorrelationId)];
    }
}
