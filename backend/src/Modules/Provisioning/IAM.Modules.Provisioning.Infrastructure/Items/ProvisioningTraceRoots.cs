using IAM.Modules.Audit.Contracts;
using IAM.Modules.Identity.Contracts;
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
        // The HR person's own owner id and every sign-in id they were ever linked to (DL-118: an ended link's items stay in the history).
        List<string> owners = [BirthrightDecider.Owner(personId), .. await links.SignInHistoryAsync(personId, cancellationToken).ConfigureAwait(false)];

        // One row per correlation id (many items share one, such as a birthright plan's), newest first, ties by the id (DL-117): taking
        // rows first and removing duplicates after could hide older ids behind one busy one.
        return await db.Items.AsNoTracking()
            .Where(i => i.Beneficiary != null && owners.Contains(i.Beneficiary) && i.CorrelationId != null)
            .GroupBy(i => i.CorrelationId!)
            .Select(g => new { CorrelationId = g.Key, Latest = g.Max(i => i.ReceivedAtUtc) })
            .OrderByDescending(g => g.Latest).ThenBy(g => g.CorrelationId)
            .Select(g => g.CorrelationId)
            .Take(Math.Clamp(max, 0, 1000))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
    }
}
