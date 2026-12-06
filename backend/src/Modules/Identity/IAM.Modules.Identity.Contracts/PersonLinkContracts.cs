namespace IAM.Modules.Identity.Contracts;

/// <summary>
/// Links between people recorded from HR and sign-in ids (DL-116, part of DL-059d). A link exists only once a second person approved
/// it. It can be ended by a second person too (DL-118); an ended link links nothing, and either side may then be linked anew. An
/// anonymised person's link is never answered.
/// </summary>
public interface IPersonLinks
{
    /// <summary>The person linked to the sign-in id by a link in force, or null when there is none (or the person was anonymised).</summary>
    Task<Guid?> FindPersonAsync(string signInId, CancellationToken cancellationToken);

    /// <summary>The sign-in id linked to the person by a link in force, or null when there is none (or the person was anonymised).</summary>
    Task<string?> FindSignInAsync(Guid personId, CancellationToken cancellationToken);

    /// <summary>
    /// Every link the person has had, in force or ended, with the time it was in force (DL-118): their audit trace follows a sign-in id
    /// only for that time, so a sign-in id later linked to someone else never brings that person's records into this one's trace. The
    /// newest 20, newest first; none for an anonymised person.
    /// </summary>
    Task<IReadOnlyList<PersonLinkWindow>> LinkHistoryAsync(Guid personId, CancellationToken cancellationToken);

    /// <summary>The id of the link in force for the sign-in id (DL-118 i), recorded on what it gave HR values to; null when there is none.</summary>
    Task<Guid?> FindLinkIdAsync(string signInId, CancellationToken cancellationToken);

    /// <summary>Whether the link is no longer in force (DL-118 i): ended, or not found (which counts as ended, so it fails closed).</summary>
    Task<bool> HasEndedAsync(Guid linkId, CancellationToken cancellationToken);

    /// <summary>When a link of the sign-in id was last ended (DL-118), or null when none ever was; for items that recorded no link ids.</summary>
    Task<DateTimeOffset?> LastEndedAsync(string signInId, CancellationToken cancellationToken);

    /// <summary>
    /// The ended links of a sign-in id that were in force at any time from <paramref name="fromUtc"/> to <paramref name="toUtc"/>, each
    /// with the time it was in force (DL-119): an account the sign-in id was getting while one of them was in force needs a two-person
    /// review. Includes links of people later anonymised. At most <see cref="EndedLinksLimit"/> plus one, oldest first: one more than the
    /// limit means there were too many to judge, which the caller treats as waiting (fails closed).
    /// </summary>
    Task<IReadOnlyList<EndedPersonLink>> EndedLinksAsync(string signInId, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken);

    /// <summary>
    /// The sign-in ids the person was linked to by a link that has since ended (DL-119 h), including when the person was anonymised. At
    /// most <see cref="EndedLinksLimit"/> plus one: one more than the limit means too many to judge (fails closed).
    /// </summary>
    Task<IReadOnlyList<string>> EndedSignInIdsAsync(Guid personId, CancellationToken cancellationToken);

    /// <summary>
    /// The HR person of an approved link, in force or ended (DL-120 d), or null when there is no such link: who must not decide a review
    /// of an account made under it.
    /// </summary>
    Task<Guid?> LinkPersonAsync(Guid linkId, CancellationToken cancellationToken);

    /// <summary>
    /// The person's approved link in force whatever its sign-in id, or null when there is none (DL-120 h); a damaged store with two answers
    /// <see cref="Guid.Empty"/>, which no check trusts.
    /// </summary>
    Task<Guid?> FindLinkOfPersonAsync(Guid personId, CancellationToken cancellationToken);

    /// <summary>
    /// Every HR person the sign-in id was ever linked to by an approved link, in force or ended, anonymised or not (DL-120 h): the people it
    /// must not decide for. At most <see cref="EndedLinksLimit"/> + 1; more means too many to judge, and callers refuse.
    /// </summary>
    Task<IReadOnlyList<Guid>> PeopleOfSignInAsync(string signInId, CancellationToken cancellationToken);

    /// <summary>
    /// Every sign-in id the person was ever linked to by an approved link, in force or ended, anonymised or not (DL-122): the sign-in ids
    /// that are this person and may not approve what this person asked for or gets. At most <see cref="EndedLinksLimit"/> + 1; more means
    /// too many to judge, and callers refuse.
    /// </summary>
    Task<IReadOnlyList<string>> SignInIdsOfPersonAsync(Guid personId, CancellationToken cancellationToken);

    /// <summary>How many ended links or sign-in ids are judged one by one; more is treated as waiting (DL-119 h).</summary>
    const int EndedLinksLimit = 50;
}

/// <summary>An ended link of a sign-in id: which link, and from its approval until its end.</summary>
public sealed record EndedPersonLink(Guid LinkId, DateTimeOffset FromUtc, DateTimeOffset ToUtc);

/// <summary>A sign-in id a person was linked to, from the link's approval until it ended (null while in force).</summary>
public sealed record PersonLinkWindow(string SignInId, DateTimeOffset FromUtc, DateTimeOffset? ToUtc);

/// <summary>
/// Checks a link against its audit trail before a decision relies on it (DL-120): the link row and the audit store are written through
/// two logins, so a link forged or changed in the identity tables alone is not trusted. Only links in force are trusted.
/// </summary>
public interface IPersonLinkIntegrity
{
    /// <summary>Null when the link is in force and its row agrees with its audit records; otherwise a problem code (fails closed).</summary>
    Task<string?> ProblemAsync(Guid linkId, CancellationToken cancellationToken);
}
