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
        List<string> owners = [BirthrightDecider.Owner(personId)];
        if (await links.FindSignInAsync(personId, cancellationToken).ConfigureAwait(false) is { } signIn)
        {
            owners.Add(signIn);
        }

        var found = await db.Items.AsNoTracking()
            .Where(i => i.Beneficiary != null && owners.Contains(i.Beneficiary) && i.CorrelationId != null)
            .OrderByDescending(i => i.ReceivedAtUtc)
            .Select(i => i.CorrelationId!)
            .Take(Math.Clamp(max, 0, 1000))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. found.Distinct(StringComparer.Ordinal)];
    }
}
