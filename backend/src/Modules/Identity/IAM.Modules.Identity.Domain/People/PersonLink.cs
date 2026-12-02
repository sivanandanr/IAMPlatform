using IAM.BuildingBlocks.Abstractions.People;
using IAM.BuildingBlocks.Abstractions.SecondPerson;

namespace IAM.Modules.Identity.Domain.People;

/// <summary>Why a person link step was refused (DL-116). Codes only, never people or text.</summary>
public enum PersonLinkRefusal
{
    NotAllowed = 1,
    MakerCannotDecide = 2,
    NotProposed = 3,
    NotMaker = 4,
    InvalidReason = 5,
    InvalidRecord = 6,

    /// <summary>A link for this person or this sign-in id is already waiting.</summary>
    AlreadyPending = 7,

    /// <summary>The person was anonymised (DL-113): nobody is linked to them again.</summary>
    PersonAnonymised = 8,

    /// <summary>The sign-in id isn't one person's id.</summary>
    InvalidSignInId = 9,

    /// <summary>Nobody proposes or approves a link to their own sign-in id (CLAUDE.md rule 3: no self-approval).</summary>
    SelfLink = 10,

    /// <summary>The person is already linked; a link never changes.</summary>
    PersonAlreadyLinked = 11,

    /// <summary>The sign-in id is already linked to someone; a link never changes.</summary>
    SignInAlreadyLinked = 12,

    MakerNoLongerAllowed = 13,
}

public sealed class PersonLinkRefusedException : Exception
{
    public PersonLinkRefusedException()
    {
    }

    public PersonLinkRefusedException(string message)
        : base(message)
    {
    }

    public PersonLinkRefusedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public PersonLinkRefusedException(PersonLinkRefusal refusal, Exception? innerException = null)
        : base($"Person link refused: {refusal}.", innerException)
    {
        Refusal = refusal;
    }

    public PersonLinkRefusal? Refusal { get; }
}

/// <summary>
/// A request to link a person recorded from HR to one sign-in id (DL-116, part of DL-059d). One person proposes it with a reason; a
/// different person approves it. Neither may be the person whose sign-in id it is. An approved request is the link: it never changes,
/// and each person and each sign-in id has at most one. Once linked, requests for that sign-in id read the person's current HR values,
/// and the person's new birthright accounts are owned by the sign-in id.
/// </summary>
public sealed class PersonLinkRequest
{
    private readonly SecondPersonDecision _decision;

    private PersonLinkRequest(Guid id, Guid personId, string signInId, SecondPersonDecision decision)
    {
        Id = id;
        PersonId = personId;
        SignInId = signInId;
        _decision = decision;
    }

    public Guid Id { get; }

    public Guid PersonId { get; }

    /// <summary>The sign-in id (the identity provider's subject) the person is linked to.</summary>
    public string SignInId { get; }

    public string Maker => _decision.Maker;

    public string Reason => _decision.Reason;

    public DateTimeOffset ProposedAtUtc => _decision.ProposedAtUtc;

    public SecondPersonState State => _decision.State;

    public string? Checker => _decision.Checker;

    public string? DecisionReason => _decision.DecisionReason;

    public DateTimeOffset? DecidedAtUtc => _decision.DecidedAtUtc;

    public static PersonLinkRequest Propose(Guid id, Person person, string signInId, string maker, string? reason, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(person);
        if (id == Guid.Empty)
        {
            throw new PersonLinkRefusedException(PersonLinkRefusal.InvalidRecord);
        }

        if (!SignInIds.IsSignInId(signInId))
        {
            throw new PersonLinkRefusedException(PersonLinkRefusal.InvalidSignInId);
        }

        if (string.Equals(signInId, maker, StringComparison.Ordinal))
        {
            throw new PersonLinkRefusedException(PersonLinkRefusal.SelfLink);
        }

        if (person.IsAnonymised)
        {
            throw new PersonLinkRefusedException(PersonLinkRefusal.PersonAnonymised);
        }

        return new PersonLinkRequest(id, person.Id, signInId, Shared(() => SecondPersonDecision.Propose(maker, reason, now)));
    }

    public static PersonLinkRequest Restore(
        Guid id, Guid personId, string signInId, string maker, string reason, DateTimeOffset proposedAtUtc, SecondPersonState state, string? checker, string? decisionReason, DateTimeOffset? decidedAtUtc)
    {
        if (id == Guid.Empty || personId == Guid.Empty || !SignInIds.IsSignInId(signInId) || string.Equals(signInId, maker, StringComparison.Ordinal)
            || (checker is not null && string.Equals(signInId, checker, StringComparison.Ordinal)))
        {
            throw new PersonLinkRefusedException(PersonLinkRefusal.InvalidRecord);
        }

        try
        {
            return new PersonLinkRequest(id, personId, signInId, SecondPersonDecision.Restore(maker, reason, proposedAtUtc, state, checker, decisionReason, decidedAtUtc));
        }
        catch (SecondPersonRefusedException ex)
        {
            throw new PersonLinkRefusedException(PersonLinkRefusal.InvalidRecord, ex);
        }
    }

    /// <summary>The checker may decide: not the maker, and not the person whose sign-in id it is.</summary>
    public void RequireDecider(string checker)
    {
        Shared(() => _decision.RequireDecider(checker));
        if (string.Equals(checker, SignInId, StringComparison.Ordinal))
        {
            throw new PersonLinkRefusedException(PersonLinkRefusal.SelfLink);
        }
    }

    /// <summary>Approves the link. The person must still be the one named and not anonymised.</summary>
    public void Approve(string checker, string? reason, Person person, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(person);
        RequireDecider(checker);
        if (person.Id != PersonId)
        {
            throw new PersonLinkRefusedException(PersonLinkRefusal.InvalidRecord);
        }

        if (person.IsAnonymised)
        {
            throw new PersonLinkRefusedException(PersonLinkRefusal.PersonAnonymised);
        }

        Shared(() => SecondPersonDecision.RequireOptionalReason(reason));
        Shared(() => _decision.Approve(checker, reason, now));
    }

    public void Reject(string checker, string? reason, DateTimeOffset now)
    {
        Shared(() => _decision.RequireDecider(checker));
        Shared(() => _decision.Reject(checker, reason, now));
    }

    public void Withdraw(string actor, string? reason, DateTimeOffset now) => Shared(() => _decision.Withdraw(actor, reason, now));

    private static T Shared<T>(Func<T> rule)
    {
        try
        {
            return rule();
        }
        catch (SecondPersonRefusedException ex)
        {
            throw new PersonLinkRefusedException(ex.Refusal switch
            {
                SecondPersonRefusal.NotProposed => PersonLinkRefusal.NotProposed,
                SecondPersonRefusal.MakerCannotDecide => PersonLinkRefusal.MakerCannotDecide,
                SecondPersonRefusal.NotMaker => PersonLinkRefusal.NotMaker,
                SecondPersonRefusal.InvalidReason => PersonLinkRefusal.InvalidReason,
                SecondPersonRefusal.InvalidPerson => PersonLinkRefusal.NotAllowed,
                _ => PersonLinkRefusal.InvalidRecord,
            }, ex);
        }
    }

    private static void Shared(Action rule) => Shared(() =>
    {
        rule();
        return true;
    });
}
