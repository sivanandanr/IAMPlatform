using IAM.Modules.Audit.Contracts;
using IAM.Modules.Identity.Contracts;
using IAM.Modules.Provisioning.Domain.Items;
using IAM.Modules.Provisioning.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace IAM.Modules.Provisioning.Infrastructure.Items;

/// <summary>
/// The correlation ids of a person's provisioning items (DL-116), for their audit trace: items owned by their HR person
/// (<c>person:&lt;id&gt;</c>) and, once linked, by their sign-in id. Read-only.
/// </summary>
public sealed class ProvisioningTraceRoots(ProvisioningDbContext db, IPersonLinks links) : IPersonTraceRoots
{
    public async Task<IReadOnlyList<string>> CorrelationIdsAsync(Guid personId, int max, CancellationToken cancellationToken)
    {
        // The HR person's own owner id, at any time; each sign-in id they were linked to, only while that link was in force (DL-118 i), so
        // a sign-in id later linked to someone else never brings their items here. One row per correlation id (many items share one, such
        // as a birthright plan's), newest first, ties by the id (DL-117).
        var take = Math.Clamp(max, 0, 1000);
        var owner = BirthrightDecider.Owner(personId);
        List<(string CorrelationId, DateTimeOffset Latest)> found = [.. (await Newest(db.Items.AsNoTracking().Where(i => i.Beneficiary == owner), take, cancellationToken).ConfigureAwait(false))];
        foreach (var window in await links.LinkHistoryAsync(personId, cancellationToken).ConfigureAwait(false))
        {
            var (signIn, from, to) = (window.SignInId, window.FromUtc, window.ToUtc);
            found.AddRange(await Newest(
                db.Items.AsNoTracking().Where(i => i.Beneficiary == signIn && i.ReceivedAtUtc >= from && (to == null || i.ReceivedAtUtc < to)), take, cancellationToken).ConfigureAwait(false));
        }

        return [.. found
            .GroupBy(r => r.CorrelationId, StringComparer.Ordinal)
            .Select(g => (CorrelationId: g.Key, Latest: g.Max(r => r.Latest)))
            .OrderByDescending(r => r.Latest).ThenBy(r => r.CorrelationId, StringComparer.Ordinal)
            .Take(take)
            .Select(r => r.CorrelationId)];
    }

    private static async Task<IEnumerable<(string CorrelationId, DateTimeOffset Latest)>> Newest(IQueryable<ProvisioningItem> items, int take, CancellationToken cancellationToken) =>
        (await items.Where(i => i.CorrelationId != null)
            .GroupBy(i => i.CorrelationId!)
            .Select(g => new { CorrelationId = g.Key, Latest = g.Max(i => i.ReceivedAtUtc) })
            .OrderByDescending(g => g.Latest).ThenBy(g => g.CorrelationId)
            .Take(take)
            .ToListAsync(cancellationToken).ConfigureAwait(false)).Select(g => (g.CorrelationId, g.Latest));
}
