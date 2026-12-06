namespace IAM.Modules.Provisioning.Contracts;

/// <summary>
/// When provisioning items were received, read with the provisioning login (DL-120 h). The account review gate takes the earlier of an
/// account's recorded making time and its item's received time, so an account row written with a later making time by the Account login
/// alone still waits for its review (the R-037 pattern: two stores, two logins).
/// </summary>
public interface IProvisioningItemTimes
{
    /// <summary>The most ids one call takes.</summary>
    const int MaxItems = 100;

    /// <summary>Each found item's received time; an id with no item is left out, and the caller treats it as made at any time.</summary>
    Task<IReadOnlyDictionary<Guid, DateTimeOffset>> ReceivedAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken);
}
