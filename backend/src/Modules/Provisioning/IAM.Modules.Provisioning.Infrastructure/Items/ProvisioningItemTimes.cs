using IAM.Modules.Provisioning.Contracts;
using IAM.Modules.Provisioning.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace IAM.Modules.Provisioning.Infrastructure.Items;

/// <summary>Reads items' received times with the provisioning login (DL-120 h). Read-only.</summary>
public sealed class ProvisioningItemTimes(ProvisioningDbContext db) : IProvisioningItemTimes
{
    public async Task<IReadOnlyDictionary<Guid, DateTimeOffset>> ReceivedAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(itemIds.Count, IProvisioningItemTimes.MaxItems);
        if (itemIds.Count == 0)
        {
            return new Dictionary<Guid, DateTimeOffset>();
        }

        var ids = itemIds.Distinct().ToList();
        return await db.Items.AsNoTracking()
            .Where(i => ids.Contains(i.Id))
            .Select(i => new { i.Id, i.ReceivedAtUtc })
            .ToDictionaryAsync(i => i.Id, i => i.ReceivedAtUtc, cancellationToken).ConfigureAwait(false);
    }
}
