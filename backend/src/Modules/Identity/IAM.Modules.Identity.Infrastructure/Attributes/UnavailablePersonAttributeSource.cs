using IAM.Modules.Identity.Contracts;

namespace IAM.Modules.Identity.Infrastructure.Attributes;

/// <summary>
/// A source that knows nobody's attributes: every rule that needs them holds or fails closed. Kept for hosts and tests with no HR
/// people; the module registers <see cref="LinkedPersonAttributeSource"/> (DL-116).
/// </summary>
public sealed class UnavailablePersonAttributeSource : IPersonAttributeSource
{
    public Task<IReadOnlyList<PersonAttributeValue>> FindAsync(string person, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<PersonAttributeValue>>([]);
}

/// <summary>
/// A sign-in id's attributes from the HR person a second person linked it to (DL-116, part of DL-059d): only values that are current
/// (stored under the attribute's published version and still valid, DL-113), so a stale or unchecked value counts as missing and a rule
/// that needs it holds rather than grants (CLAUDE.md rule 3). A sign-in id with no link, or linked to an anonymised person, has none.
/// </summary>
public sealed class LinkedPersonAttributeSource(IPersonLinks links, IPersonDirectory people) : IPersonAttributeSource
{
    public async Task<IReadOnlyList<PersonAttributeValue>> FindAsync(string person, CancellationToken cancellationToken)
    {
        if (await links.FindPersonAsync(person, cancellationToken).ConfigureAwait(false) is not { } personId
            || await people.FindAsync(personId, cancellationToken).ConfigureAwait(false) is not { Anonymised: false } record)
        {
            return [];
        }

        return [.. record.Values.Where(v => v.Current)];
    }
}
