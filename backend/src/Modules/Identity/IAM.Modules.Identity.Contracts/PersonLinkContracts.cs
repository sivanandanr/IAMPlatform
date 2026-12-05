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
    /// Every sign-in id the person has been linked to, in force or ended (DL-118), for their audit trace: requests made while a link
    /// was in force stay in the person's history. At most a handful; none for an anonymised person.
    /// </summary>
    Task<IReadOnlyList<string>> SignInHistoryAsync(Guid personId, CancellationToken cancellationToken);

    /// <summary>When a link of the sign-in id was last ended (DL-118), or null when none ever was.</summary>
    Task<DateTimeOffset?> LastEndedAsync(string signInId, CancellationToken cancellationToken);
}
