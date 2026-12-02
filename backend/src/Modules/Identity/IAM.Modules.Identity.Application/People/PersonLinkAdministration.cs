using IAM.Modules.Identity.Domain.People;

namespace IAM.Modules.Identity.Application.People;

/// <summary>A person link request (DL-116): ids and who decided, never values or employee ids.</summary>
public sealed record PersonLinkView(
    Guid Id, Guid PersonId, string SignInId, string Maker, string Reason, DateTimeOffset ProposedAtUtc, string State, string? Checker, string? DecisionReason, DateTimeOffset? DecidedAtUtc);

/// <summary>
/// Linking a person recorded from HR to a sign-in id (DL-116): one person proposes, a different person approves; neither is the person
/// being linked. An approved link never changes. Every step and refusal is audited.
/// </summary>
public interface IPersonLinkAdministration
{
    Task<PersonLinkView> ProposeAsync(Guid personId, string signInId, string reason, CancellationToken cancellationToken);

    Task<PersonLinkView?> FindAsync(Guid requestId, CancellationToken cancellationToken);

    Task<PersonLinkView> ApproveAsync(Guid requestId, string? reason, CancellationToken cancellationToken);

    Task<PersonLinkView> RejectAsync(Guid requestId, string reason, CancellationToken cancellationToken);

    Task<PersonLinkView> WithdrawAsync(Guid requestId, string? reason, CancellationToken cancellationToken);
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
                    PersonLinkRefusal.NotAllowed or PersonLinkRefusal.MakerCannotDecide or PersonLinkRefusal.NotMaker or PersonLinkRefusal.MakerNoLongerAllowed or PersonLinkRefusal.SelfLink => 403,
                    PersonLinkRefusal.NotProposed or PersonLinkRefusal.AlreadyPending or PersonLinkRefusal.PersonAnonymised
                        or PersonLinkRefusal.PersonAlreadyLinked or PersonLinkRefusal.SignInAlreadyLinked => 409,
                    PersonLinkRefusal.InvalidRecord or null => 503,
                    _ => 422,
                };
            default:
                return null;
        }
    }
}
