using IAM.Modules.Provisioning.Contracts;

namespace IAM.Persistence.Tests.Parity;

/// <summary>
/// Item received times for account tests with no provisioning store (DL-120 h): every item answers the latest time, so an account is judged
/// by its own recorded making time alone, as before DL-120 h. Tests of the cross-check use the real <c>ProvisioningItemTimes</c>.
/// </summary>
internal sealed class ProvisioningTimes : IProvisioningItemTimes
{
    public static ProvisioningTimes AsRecorded { get; } = new();

    public Task<IReadOnlyDictionary<Guid, DateTimeOffset>> ReceivedAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<Guid, DateTimeOffset>>(itemIds.Distinct().ToDictionary(id => id, _ => DateTimeOffset.MaxValue));
}
