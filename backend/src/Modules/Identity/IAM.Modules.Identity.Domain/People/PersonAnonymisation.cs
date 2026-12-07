using IAM.BuildingBlocks.Abstractions.SecondPerson;

namespace IAM.Modules.Identity.Domain.People;

/// <summary>Why an anonymisation step was refused (DL-113). Codes only, never people or text.</summary>
public enum AnonymisationRefusal
{
    NotAllowed = 1,
    MakerCannotDecide = 2,
    NotProposed = 3,
    NotMaker = 4,
    InvalidReason = 5,
    InvalidRecord = 6,
    AlreadyPending = 7,
    AlreadyAnonymised = 8,

    /// <summary>The approver didn't confirm that no legal hold applies (spec v3.2: personal data is anonymised unless a legal hold applies).</summary>
    LegalHoldNotCleared = 9,

    MakerNoLongerAllowed = 10,

    /// <summary>
    /// The request's proposal isn't backed by its audit records (DL-122 review): a request row written by SQL alone is never approved
    /// through the portal. Fails closed.
    /// </summary>
    ProposalUnproven = 11,
}

public sealed class AnonymisationRefusedException : Exception
{
    public AnonymisationRefusedException()
    {
    }

    public AnonymisationRefusedException(string message)
        : base(message)
    {
    }

    public AnonymisationRefusedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public AnonymisationRefusedException(AnonymisationRefusal refusal, Exception? innerException = null)
        : base($"Anonymisation refused: {refusal}.", innerException)
    {
        Refusal = refusal;
    }

    public AnonymisationRefusal? Refusal { get; }
}

/// <summary>
/// A request to anonymise one person (DL-113, M5; spec v3.2: personal data can be anonymised when required, unless a legal hold
/// applies). One person proposes it with a reason; a different person approves it and confirms that no legal hold applies, since there
/// is no legal-hold record yet (DL-023). It can't be undone.
/// </summary>
public sealed class PersonAnonymisationRequest
{
    private readonly SecondPersonDecision _decision;

    private PersonAnonymisationRequest(Guid id, Guid personId, bool legalHoldCleared, SecondPersonDecision decision)
    {
        Id = id;
        PersonId = personId;
        LegalHoldCleared = legalHoldCleared;
        _decision = decision;
    }

    public Guid Id { get; }

    public Guid PersonId { get; }

    /// <summary>The approver confirmed that no legal hold applies; true only on an approved request.</summary>
    public bool LegalHoldCleared { get; private set; }

    public string Maker => _decision.Maker;

    public string Reason => _decision.Reason;

    public DateTimeOffset ProposedAtUtc => _decision.ProposedAtUtc;

    public SecondPersonState State => _decision.State;

    public string? Checker => _decision.Checker;

    public string? DecisionReason => _decision.DecisionReason;

    public DateTimeOffset? DecidedAtUtc => _decision.DecidedAtUtc;

    public static PersonAnonymisationRequest Propose(Guid id, Person person, string maker, string? reason, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(person);
        if (id == Guid.Empty)
        {
            throw new AnonymisationRefusedException(AnonymisationRefusal.InvalidRecord);
        }

        if (person.IsAnonymised)
        {
            throw new AnonymisationRefusedException(AnonymisationRefusal.AlreadyAnonymised);
        }

        return new PersonAnonymisationRequest(id, person.Id, false, Shared(() => SecondPersonDecision.Propose(maker, reason, now)));
    }

    public static PersonAnonymisationRequest Restore(
        Guid id, Guid personId, bool legalHoldCleared, string maker, string reason, DateTimeOffset proposedAtUtc, SecondPersonState state, string? checker, string? decisionReason, DateTimeOffset? decidedAtUtc)
    {
        if (id == Guid.Empty || personId == Guid.Empty || legalHoldCleared != (state == SecondPersonState.Approved))
        {
            throw new AnonymisationRefusedException(AnonymisationRefusal.InvalidRecord);
        }

        try
        {
            return new PersonAnonymisationRequest(id, personId, legalHoldCleared, SecondPersonDecision.Restore(maker, reason, proposedAtUtc, state, checker, decisionReason, decidedAtUtc));
        }
        catch (SecondPersonRefusedException ex)
        {
            throw new AnonymisationRefusedException(AnonymisationRefusal.InvalidRecord, ex);
        }
    }

    public void RequireDecider(string checker) => Shared(() => _decision.RequireDecider(checker));

    /// <summary>Approves and anonymises the person. The approver must confirm no legal hold applies.</summary>
    public void Approve(string checker, bool legalHoldCleared, string? reason, Person person, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(person);
        RequireDecider(checker);
        if (person.Id != PersonId)
        {
            throw new AnonymisationRefusedException(AnonymisationRefusal.InvalidRecord);
        }

        if (!legalHoldCleared)
        {
            throw new AnonymisationRefusedException(AnonymisationRefusal.LegalHoldNotCleared);
        }

        if (person.IsAnonymised)
        {
            throw new AnonymisationRefusedException(AnonymisationRefusal.AlreadyAnonymised);
        }

        Shared(() => SecondPersonDecision.RequireOptionalReason(reason));
        Shared(() => _decision.Approve(checker, reason, now));
        LegalHoldCleared = true;
        person.Anonymise(Id);
    }

    public void Reject(string checker, string? reason, DateTimeOffset now)
    {
        RequireDecider(checker);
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
            throw new AnonymisationRefusedException(ex.Refusal switch
            {
                SecondPersonRefusal.NotProposed => AnonymisationRefusal.NotProposed,
                SecondPersonRefusal.MakerCannotDecide => AnonymisationRefusal.MakerCannotDecide,
                SecondPersonRefusal.NotMaker => AnonymisationRefusal.NotMaker,
                SecondPersonRefusal.InvalidReason => AnonymisationRefusal.InvalidReason,
                SecondPersonRefusal.InvalidPerson => AnonymisationRefusal.NotAllowed,
                _ => AnonymisationRefusal.InvalidRecord,
            }, ex);
        }
    }

    private static void Shared(Action rule) => Shared(() =>
    {
        rule();
        return true;
    });
}
