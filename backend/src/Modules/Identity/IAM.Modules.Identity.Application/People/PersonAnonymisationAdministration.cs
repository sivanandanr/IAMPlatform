using IAM.Modules.Identity.Domain.People;

namespace IAM.Modules.Identity.Application.People;

/// <summary>An anonymisation request (DL-113). People, never values or employee ids.</summary>
public sealed record PersonAnonymisationView(
    Guid Id, Guid PersonId, string Maker, string Reason, DateTimeOffset ProposedAtUtc, string State, bool LegalHoldCleared, string? Checker, string? DecisionReason, DateTimeOffset? DecidedAtUtc);

/// <summary>
/// Anonymising a person (DL-113, M5): one person proposes, a different person approves and confirms that no legal hold applies. On
/// approval the person's values are removed, their history values blanked and their employee id replaced by a random token, in one
/// transaction; the HR worker then erases the employee id from the HR event log. Every step and refusal is audited.
/// </summary>
public interface IPersonAnonymisationAdministration
{
    Task<PersonAnonymisationView> ProposeAsync(Guid personId, string reason, CancellationToken cancellationToken);

    Task<PersonAnonymisationView?> FindAsync(Guid requestId, CancellationToken cancellationToken);

    Task<PersonAnonymisationView> ApproveAsync(Guid requestId, bool legalHoldCleared, string? reason, CancellationToken cancellationToken);

    Task<PersonAnonymisationView> RejectAsync(Guid requestId, string reason, CancellationToken cancellationToken);

    Task<PersonAnonymisationView> WithdrawAsync(Guid requestId, string? reason, CancellationToken cancellationToken);
}

public sealed class PersonAnonymisationNotFoundException : Exception
{
    public PersonAnonymisationNotFoundException()
        : base("The person or anonymisation request was not found.")
    {
    }

    public PersonAnonymisationNotFoundException(string message)
        : base(message)
    {
    }

    public PersonAnonymisationNotFoundException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

public sealed class PersonAnonymisationConflictException : Exception
{
    public PersonAnonymisationConflictException()
        : base("Changed by someone else; reload and try again.")
    {
    }

    public PersonAnonymisationConflictException(string message)
        : base(message)
    {
    }

    public PersonAnonymisationConflictException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>How an anonymisation failure is answered: HTTP status and a code, never content.</summary>
public static class PersonAnonymisationApi
{
    public static int? Status(Exception exception, out string? code)
    {
        code = null;
        switch (exception)
        {
            case PersonAnonymisationNotFoundException:
                return 404;
            case PersonAnonymisationConflictException:
                return 409;
            case AnonymisationRefusedException refused:
                code = refused.Refusal?.ToString();
                return refused.Refusal switch
                {
                    AnonymisationRefusal.NotAllowed or AnonymisationRefusal.MakerCannotDecide or AnonymisationRefusal.NotMaker or AnonymisationRefusal.MakerNoLongerAllowed => 403,
                    AnonymisationRefusal.NotProposed or AnonymisationRefusal.AlreadyPending or AnonymisationRefusal.AlreadyAnonymised => 409,
                    AnonymisationRefusal.InvalidRecord or AnonymisationRefusal.ProposalUnproven or null => 503,
                    _ => 422,
                };
            default:
                return null;
        }
    }
}
