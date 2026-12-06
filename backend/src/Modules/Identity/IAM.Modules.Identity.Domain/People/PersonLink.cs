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

    /// <summary>The link to end isn't an approved link that is still in force (DL-118).</summary>
    LinkNotActive = 14,

    /// <summary>
    /// The person acting is the HR person the link, the end or the review is about (DL-120 d): found through their own link, so a
    /// person can't approve their own record under a second sign-in id.
    /// </summary>
    SamePerson = 15,

    /// <summary>The evidence note is missing, too long or not plain text (DL-120 c).</summary>
    InvalidEvidence = 16,
}

/// <summary>
/// The maker's note of what they checked before proposing a link (DL-120 c): required for new proposals, at most
/// <see cref="MaxLength"/> characters of plain text, and never changed. The audit records its hash, not its text.
/// </summary>
public static class PersonLinkEvidence
{
    public const int MaxLength = 500;

    /// <summary>What anonymising the person leaves in place of the note (DL-120 h); the database allows that one change and no other.</summary>
    public const string Erased = "(erased: person anonymised)";

    private static readonly System.Text.UTF8Encoding Strict = new(false, true);

    /// <summary>A note as stored: a valid note, or exactly the marker anonymisation leaves (DL-120 i), so the person's links can still be ended.</summary>
    public static bool IsStored(string? note) => string.Equals(note, Erased, StringComparison.Ordinal) || IsValid(note);

    /// <summary>
    /// Not blank, not padded, at most <see cref="MaxLength"/>, no control characters but line breaks, no format characters (bidi overrides,
    /// zero-width characters: what the checker reads is what the maker wrote, DL-120 h), not the erased marker, and well-formed UTF-16.
    /// </summary>
    public static bool IsValid(string? note)
    {
        if (string.IsNullOrWhiteSpace(note) || note.Length > MaxLength || note.Trim().Length != note.Length || string.Equals(note, Erased, StringComparison.OrdinalIgnoreCase)
            || note.Any(c => (char.IsControl(c) && c != '\n' && c != '\r') || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format))
        {
            return false;
        }

        try
        {
            _ = Strict.GetByteCount(note);
            return true;
        }
        catch (System.Text.EncoderFallbackException)
        {
            return false;
        }
    }

    /// <summary>SHA-256 of the note's UTF-8 bytes, lower-case hex.</summary>
    public static string Hash(string note)
    {
        ArgumentNullException.ThrowIfNull(note);
        return Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(note)));
    }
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

    private PersonLinkRequest(Guid id, Guid personId, string signInId, SecondPersonDecision decision, string? evidenceNote, Guid? endRequestId = null, DateTimeOffset? endedAtUtc = null)
    {
        Id = id;
        EvidenceNote = evidenceNote;
        PersonId = personId;
        SignInId = signInId;
        _decision = decision;
        EndRequestId = endRequestId;
        EndedAtUtc = endedAtUtc;
    }

    public Guid Id { get; }

    public Guid PersonId { get; }

    /// <summary>The sign-in id (the identity provider's subject) the person is linked to.</summary>
    public string SignInId { get; }

    public string Maker => _decision.Maker;

    /// <summary>What the maker checked (DL-120 c); null only for links proposed before DL-120.</summary>
    public string? EvidenceNote { get; }

    public string Reason => _decision.Reason;

    public DateTimeOffset ProposedAtUtc => _decision.ProposedAtUtc;

    public SecondPersonState State => _decision.State;

    public string? Checker => _decision.Checker;

    public string? DecisionReason => _decision.DecisionReason;

    public DateTimeOffset? DecidedAtUtc => _decision.DecidedAtUtc;

    /// <summary>The approved end request that ended this link (DL-118), or null while it is in force.</summary>
    public Guid? EndRequestId { get; private set; }

    /// <summary>When the link was ended (DL-118), or null while it is in force.</summary>
    public DateTimeOffset? EndedAtUtc { get; private set; }

    /// <summary>An approved link that has not been ended: the only kind that links anything (DL-118).</summary>
    public bool IsActive => State == SecondPersonState.Approved && EndedAtUtc is null;

    public static PersonLinkRequest Propose(Guid id, Person person, string signInId, string maker, string? reason, string? evidenceNote, DateTimeOffset now)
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

        if (!PersonLinkEvidence.IsValid(evidenceNote))
        {
            throw new PersonLinkRefusedException(PersonLinkRefusal.InvalidEvidence);
        }

        return new PersonLinkRequest(id, person.Id, signInId, Shared(() => SecondPersonDecision.Propose(maker, reason, now)), evidenceNote);
    }

    public static PersonLinkRequest Restore(
        Guid id,
        Guid personId,
        string signInId,
        string maker,
        string reason,
        DateTimeOffset proposedAtUtc,
        SecondPersonState state,
        string? checker,
        string? decisionReason,
        DateTimeOffset? decidedAtUtc,
        Guid? endRequestId = null,
        DateTimeOffset? endedAtUtc = null,
        string? evidenceNote = null)
    {
        if (id == Guid.Empty || personId == Guid.Empty || (evidenceNote is not null && !PersonLinkEvidence.IsStored(evidenceNote)) || !SignInIds.IsSignInId(signInId) || string.Equals(signInId, maker, StringComparison.Ordinal)
            || (checker is not null && string.Equals(signInId, checker, StringComparison.Ordinal))
            || (endRequestId is null) != (endedAtUtc is null) || endRequestId == Guid.Empty
            || (endRequestId is not null && state != SecondPersonState.Approved))
        {
            throw new PersonLinkRefusedException(PersonLinkRefusal.InvalidRecord);
        }

        try
        {
            return new PersonLinkRequest(id, personId, signInId, SecondPersonDecision.Restore(maker, reason, proposedAtUtc, state, checker, decisionReason, decidedAtUtc), evidenceNote, endRequestId, endedAtUtc);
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

    /// <summary>Ends the link (DL-118), once: only an approved link still in force, by its approved end request.</summary>
    public void End(PersonLinkEndRequest endRequest, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(endRequest);
        if (!IsActive)
        {
            throw new PersonLinkRefusedException(PersonLinkRefusal.LinkNotActive);
        }

        if (endRequest.LinkId != Id || endRequest.State != SecondPersonState.Approved)
        {
            throw new PersonLinkRefusedException(PersonLinkRefusal.InvalidRecord);
        }

        EndRequestId = endRequest.Id;
        EndedAtUtc = now;
    }

    internal static T Shared<T>(Func<T> rule)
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

    internal static void Shared(Action rule) => Shared(() =>
    {
        rule();
        return true;
    });
}

/// <summary>
/// A request to end a person link made in error (DL-118, owner decisions: the same two-person rule as making a link; the link row is
/// marked ended once and never changes again; either side may then be linked anew). One person proposes it with a reason, a different
/// person approves it, and neither may be the person whose sign-in id it is. Approved, it ends the link: from then on the sign-in id gets
/// no HR values, SoD stops counting the other side, and waiting birthright and approved items that relied on it are blocked.
/// </summary>
public sealed class PersonLinkEndRequest
{
    private readonly SecondPersonDecision _decision;

    private PersonLinkEndRequest(Guid id, Guid linkId, Guid personId, string signInId, SecondPersonDecision decision)
    {
        Id = id;
        LinkId = linkId;
        PersonId = personId;
        SignInId = signInId;
        _decision = decision;
    }

    public Guid Id { get; }

    /// <summary>The link this request would end.</summary>
    public Guid LinkId { get; }

    public Guid PersonId { get; }

    /// <summary>The linked sign-in id, kept so nobody decides the end of their own link.</summary>
    public string SignInId { get; }

    public string Maker => _decision.Maker;

    public string Reason => _decision.Reason;

    public DateTimeOffset ProposedAtUtc => _decision.ProposedAtUtc;

    public SecondPersonState State => _decision.State;

    public string? Checker => _decision.Checker;

    public string? DecisionReason => _decision.DecisionReason;

    public DateTimeOffset? DecidedAtUtc => _decision.DecidedAtUtc;

    public static PersonLinkEndRequest Propose(Guid id, PersonLinkRequest link, string maker, string? reason, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(link);
        if (id == Guid.Empty)
        {
            throw new PersonLinkRefusedException(PersonLinkRefusal.InvalidRecord);
        }

        if (!link.IsActive)
        {
            throw new PersonLinkRefusedException(PersonLinkRefusal.LinkNotActive);
        }

        if (string.Equals(link.SignInId, maker, StringComparison.Ordinal))
        {
            throw new PersonLinkRefusedException(PersonLinkRefusal.SelfLink);
        }

        return new PersonLinkEndRequest(id, link.Id, link.PersonId, link.SignInId, PersonLinkRequest.Shared(() => SecondPersonDecision.Propose(maker, reason, now)));
    }

    public static PersonLinkEndRequest Restore(
        Guid id,
        Guid linkId,
        Guid personId,
        string signInId,
        string maker,
        string reason,
        DateTimeOffset proposedAtUtc,
        SecondPersonState state,
        string? checker,
        string? decisionReason,
        DateTimeOffset? decidedAtUtc)
    {
        if (id == Guid.Empty || linkId == Guid.Empty || personId == Guid.Empty || !SignInIds.IsSignInId(signInId) || string.Equals(signInId, maker, StringComparison.Ordinal)
            || (checker is not null && string.Equals(signInId, checker, StringComparison.Ordinal)))
        {
            throw new PersonLinkRefusedException(PersonLinkRefusal.InvalidRecord);
        }

        try
        {
            return new PersonLinkEndRequest(id, linkId, personId, signInId, SecondPersonDecision.Restore(maker, reason, proposedAtUtc, state, checker, decisionReason, decidedAtUtc));
        }
        catch (SecondPersonRefusedException ex)
        {
            throw new PersonLinkRefusedException(PersonLinkRefusal.InvalidRecord, ex);
        }
    }

    /// <summary>The checker may decide: not the maker, and not the person whose sign-in id it is.</summary>
    public void RequireDecider(string checker)
    {
        PersonLinkRequest.Shared(() => _decision.RequireDecider(checker));
        if (string.Equals(checker, SignInId, StringComparison.Ordinal))
        {
            throw new PersonLinkRefusedException(PersonLinkRefusal.SelfLink);
        }
    }

    /// <summary>Approves the end and ends the link, which must be the one named and still in force.</summary>
    public void Approve(string checker, string? reason, PersonLinkRequest link, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(link);
        RequireDecider(checker);
        if (link.Id != LinkId || link.PersonId != PersonId || !string.Equals(link.SignInId, SignInId, StringComparison.Ordinal))
        {
            throw new PersonLinkRefusedException(PersonLinkRefusal.InvalidRecord);
        }

        if (!link.IsActive)
        {
            throw new PersonLinkRefusedException(PersonLinkRefusal.LinkNotActive);
        }

        PersonLinkRequest.Shared(() => SecondPersonDecision.RequireOptionalReason(reason));
        PersonLinkRequest.Shared(() => _decision.Approve(checker, reason, now));
        link.End(this, now);
    }

    public void Reject(string checker, string? reason, DateTimeOffset now)
    {
        RequireDecider(checker);
        PersonLinkRequest.Shared(() => _decision.Reject(checker, reason, now));
    }

    public void Withdraw(string actor, string? reason, DateTimeOffset now) => PersonLinkRequest.Shared(() => _decision.Withdraw(actor, reason, now));
}
