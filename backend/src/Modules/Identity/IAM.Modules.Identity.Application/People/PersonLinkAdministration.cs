using IAM.Modules.Identity.Domain.People;

namespace IAM.Modules.Identity.Application.People;

/// <summary>A person link request (DL-116): ids and who decided, never values or employee ids; ended links say by which end request (DL-118).</summary>
public sealed record PersonLinkView(
    Guid Id,
    Guid PersonId,
    string SignInId,
    string Maker,
    string Reason,
    DateTimeOffset ProposedAtUtc,
    string State,
    string? Checker,
    string? DecisionReason,
    DateTimeOffset? DecidedAtUtc,
    Guid? EndRequestId = null,
    DateTimeOffset? EndedAtUtc = null,
    bool HasEvidence = false);

/// <summary>
/// What the checker sees before deciding a link (DL-120 c): the sign-in id, the HR start date, the maker's evidence note and the current
/// values of the attributes the deployment lists (registered catalog keys only, never the employee id). Reading it is audited.
/// </summary>
public sealed record PersonLinkEvidenceView(Guid RequestId, Guid PersonId, string SignInId, DateOnly StartDate, string? EvidenceNote, IReadOnlyList<PersonLinkEvidenceValue> Values);

/// <summary>One listed attribute's value; <see cref="Current"/> false means it isn't current under today's catalog (DL-113).</summary>
public sealed record PersonLinkEvidenceValue(string Key, string? Value, bool Current, bool Withheld = false);

/// <summary>The evidence note's rules (DL-120 c), for the endpoint's shape check; the domain keeps them.</summary>
public static class PersonLinkEvidenceRules
{
    public const int MaxLength = PersonLinkEvidence.MaxLength;

    public static bool IsValid(string? note) => PersonLinkEvidence.IsValid(note);
}

/// <summary>
/// The registered attribute keys whose values the evidence shows (DL-120 c), from deployment settings. At most <see cref="MaxKeys"/>,
/// each a catalog key shape, no repeats; none by default, so a deployment opts in to showing HR values.
/// </summary>
public sealed class PersonLinkEvidenceSettings
{
    public const string Section = "Identity:LinkEvidence";
    public const int MaxKeys = 10;

    private PersonLinkEvidenceSettings(IReadOnlyList<string> keys) => AttributeKeys = keys;

    public static PersonLinkEvidenceSettings None { get; } = new([]);

    public IReadOnlyList<string> AttributeKeys { get; }

    public static PersonLinkEvidenceSettings Create(IReadOnlyList<string>? keys)
    {
        keys ??= [];
        if (keys.Count > MaxKeys || keys.Distinct(StringComparer.Ordinal).Count() != keys.Count)
        {
            throw new InvalidOperationException($"{Section}:AttributeKeys must list at most {MaxKeys} keys, each once.");
        }

        foreach (var key in keys)
        {
            IAM.Modules.Identity.Domain.Attributes.AttributeRules.ValidateKey(key);
        }

        return new([.. keys]);
    }
}

/// <summary>A request to end a person link (DL-118): ids and who decided.</summary>
public sealed record PersonLinkEndView(
    Guid Id, Guid LinkId, Guid PersonId, string SignInId, string Maker, string Reason, DateTimeOffset ProposedAtUtc, string State, string? Checker, string? DecisionReason, DateTimeOffset? DecidedAtUtc);

/// <summary>
/// Linking a person recorded from HR to a sign-in id (DL-116): one person proposes, a different person approves; neither is the person
/// being linked. An approved link never changes. Every step and refusal is audited.
/// </summary>
public interface IPersonLinkAdministration
{
    Task<PersonLinkView> ProposeAsync(Guid personId, string signInId, string reason, string evidenceNote, CancellationToken cancellationToken);

    Task<PersonLinkView?> FindAsync(Guid requestId, CancellationToken cancellationToken);

    /// <summary>
    /// The evidence for a waiting link (DL-120 c), for someone who may decide it: not the maker, not the person being linked, and not
    /// that HR person under another sign-in id. Null when there is no such request. Every read and refusal is audited.
    /// </summary>
    Task<PersonLinkEvidenceView?> EvidenceAsync(Guid requestId, CancellationToken cancellationToken);

    Task<PersonLinkView> ApproveAsync(Guid requestId, string? reason, CancellationToken cancellationToken);

    Task<PersonLinkView> RejectAsync(Guid requestId, string reason, CancellationToken cancellationToken);

    Task<PersonLinkView> WithdrawAsync(Guid requestId, string? reason, CancellationToken cancellationToken);

    /// <summary>Proposes ending an approved link still in force (DL-118): the same two-person rules as making one.</summary>
    Task<PersonLinkEndView> ProposeEndAsync(Guid linkId, string reason, CancellationToken cancellationToken);

    Task<PersonLinkEndView?> FindEndAsync(Guid endRequestId, CancellationToken cancellationToken);

    /// <summary>Approves the end: the link is marked ended in the same transaction and never changes again.</summary>
    Task<PersonLinkEndView> ApproveEndAsync(Guid endRequestId, string? reason, CancellationToken cancellationToken);

    Task<PersonLinkEndView> RejectEndAsync(Guid endRequestId, string reason, CancellationToken cancellationToken);

    Task<PersonLinkEndView> WithdrawEndAsync(Guid endRequestId, string? reason, CancellationToken cancellationToken);
}

public sealed class PersonLinkNotFoundException : Exception
{
    public PersonLinkNotFoundException()
        : base("The person or link request was not found.")
    {
    }

    public PersonLinkNotFoundException(string message)
        : base(message)
    {
    }

    public PersonLinkNotFoundException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

public sealed class PersonLinkConflictException : Exception
{
    public PersonLinkConflictException()
        : base("Changed by someone else; reload and try again.")
    {
    }

    public PersonLinkConflictException(string message)
        : base(message)
    {
    }

    public PersonLinkConflictException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>How a person link failure is answered: HTTP status and a code, never content.</summary>
public static class PersonLinkApi
{
    public static int? Status(Exception exception, out string? code)
    {
        code = null;
        switch (exception)
        {
            case PersonLinkNotFoundException:
                return 404;
            case PersonLinkConflictException:
                return 409;
            case PersonLinkRefusedException refused:
                code = refused.Refusal?.ToString();
                return refused.Refusal switch
                {
                    PersonLinkRefusal.NotAllowed or PersonLinkRefusal.MakerCannotDecide or PersonLinkRefusal.NotMaker or PersonLinkRefusal.MakerNoLongerAllowed or PersonLinkRefusal.SelfLink
                        or PersonLinkRefusal.SamePerson => 403,
                    PersonLinkRefusal.NotProposed or PersonLinkRefusal.AlreadyPending or PersonLinkRefusal.PersonAnonymised
                        or PersonLinkRefusal.PersonAlreadyLinked or PersonLinkRefusal.SignInAlreadyLinked or PersonLinkRefusal.LinkNotActive => 409,
                    PersonLinkRefusal.InvalidRecord or null => 503,
                    _ => 422,
                };
            default:
                return null;
        }
    }
}
