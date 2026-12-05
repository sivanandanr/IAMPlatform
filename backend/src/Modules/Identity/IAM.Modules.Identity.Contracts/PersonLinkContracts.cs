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
    /// The ended links of a sign-in id, each with the time it was in force (DL-119): an account the sign-in id got while one of them was
    /// in force needs a two-person review. Includes links of people later anonymised; at most 20, newest first.
    /// </summary>
    Task<IReadOnlyList<EndedPersonLink>> EndedLinksAsync(string signInId, CancellationToken cancellationToken);
}

/// <summary>An ended link of a sign-in id: which link, and from its approval until its end.</summary>
public sealed record EndedPersonLink(Guid LinkId, DateTimeOffset FromUtc, DateTimeOffset ToUtc);

/// <summary>A sign-in id a person was linked to, from the link's approval until it ended (null while in force).</summary>
public sealed record PersonLinkWindow(string SignInId, DateTimeOffset FromUtc, DateTimeOffset? ToUtc);
