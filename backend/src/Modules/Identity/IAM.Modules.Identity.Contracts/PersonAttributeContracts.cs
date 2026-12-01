namespace IAM.Modules.Identity.Contracts;

/// <summary>One person attribute value, with when the source last confirmed it. Values may be sensitive: never logged.</summary>
public sealed record PersonAttributeValue(Guid AttributeId, string Key, string? Value, DateTimeOffset SynchronizedAtUtc)
{
    /// <summary>
    /// True only when the value was stored under the attribute's current published version and still passes its rules (DL-113, M5).
    /// Anything else, including the default, counts as missing: a rule that needs the value holds rather than grants.
    /// </summary>
    public bool Current { get; init; }

    public override string ToString() => $"{nameof(PersonAttributeValue)} {Key}";
}

/// <summary>
/// A person's attribute values from the authoritative source (HR, DL-090g), by sign-in id. Only a sign-in id a second person linked
/// to an HR person (DL-116) has values, and only current ones; anything else returns nothing, so a rule that depends on a person's
/// attributes (a matrix condition, a naming rule) fails closed. The HR source itself is still the mock (CLAUDE.md rule 10).
/// </summary>
public interface IPersonAttributeSource
{
    /// <summary>The person's published attribute values, or an empty list when the source has nothing.</summary>
    Task<IReadOnlyList<PersonAttributeValue>> FindAsync(string person, CancellationToken cancellationToken);
}
