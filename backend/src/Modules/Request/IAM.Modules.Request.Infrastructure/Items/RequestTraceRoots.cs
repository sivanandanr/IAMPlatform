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
        // Every sign-in id the person was ever linked to (DL-118): requests made while a link was in force stay in their history.
        var signIns = await links.SignInHistoryAsync(personId, cancellationToken).ConfigureAwait(false);
        if (signIns.Count == 0)
        {
            return [];
        }

        // One row per correlation id, newest first, ties by the id (a binary-collated code, so both engines agree) (DL-117).
        return await db.Items.AsNoTracking()
            .Where(i => signIns.Contains(i.Beneficiary) && i.CorrelationId != null)
            .GroupBy(i => i.CorrelationId!)
            .Select(g => new { CorrelationId = g.Key, Latest = g.Max(i => i.SubmittedAtUtc) })
            .OrderByDescending(g => g.Latest).ThenBy(g => g.CorrelationId)
            .Select(g => g.CorrelationId)
            .Take(Math.Clamp(max, 0, 1000))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
    }
}
