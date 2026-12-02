namespace IAM.Modules.Identity.Contracts;

/// <summary>
/// Links between people recorded from HR and sign-in ids (DL-116, part of DL-059d). A link exists only once a second person approved
/// it, and never changes. An anonymised person's link is never answered.
/// </summary>
public interface IPersonLinks
{
    /// <summary>The person linked to the sign-in id, or null when there is none (or the person was anonymised).</summary>
    Task<Guid?> FindPersonAsync(string signInId, CancellationToken cancellationToken);

    /// <summary>The sign-in id linked to the person, or null when there is none (or the person was anonymised).</summary>
    Task<string?> FindSignInAsync(Guid personId, CancellationToken cancellationToken);
}
