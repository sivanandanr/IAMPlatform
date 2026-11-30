namespace IAM.Modules.Identity.Contracts;

/// <summary>
/// A joiner as the HR source reported it (DL-111, IAM-FR-006/007/008): the source and its event id, the person's id in that source,
/// the start date, when the source says the event took effect, and the attribute values by catalog key (a null value: the source
/// cleared the field). The values are untrusted until Identity checks them against the published catalog, and may be personal data:
/// never logged. <see cref="ContentHash"/> is Lifecycle's hash of what the source sent: Identity keeps it with the event it applied,
/// so the same event id with other content is never applied as if it were the same.
/// </summary>
public sealed record HrJoiner(
    string Source,
    string SourceEventId,
    string EmployeeId,
    DateOnly StartDate,
    DateTimeOffset EffectiveAtUtc,
    IReadOnlyDictionary<string, string?> Attributes,
    string ContentHash,
    string CorrelationId)
{
    /// <summary>The source and event id only: never the person's id or a value.</summary>
    public override string ToString() => $"{nameof(HrJoiner)} {Source} {SourceEventId}";
}

/// <summary>What happened to a joiner (DL-111).</summary>
public static class JoinerOutcomes
{
    /// <summary>The person was created or brought up to date, or this very event had already been recorded.</summary>
    public const string Recorded = "Recorded";

    /// <summary>The person already holds a later event from the source: nothing changed.</summary>
    public const string Superseded = "Superseded";

    /// <summary>The event broke a rule: nothing about the person changed. <see cref="JoinerOutcome.Code"/> says which.</summary>
    public const string Rejected = "Rejected";
}

/// <summary>Why a joiner was refused (DL-111). Codes only: they never carry a value.</summary>
public static class JoinerCodes
{
    public const string InvalidSource = "InvalidSource";
    public const string InvalidEventId = "InvalidEventId";
    public const string InvalidEmployeeId = "InvalidEmployeeId";
    public const string InvalidDates = "InvalidDates";
    public const string TooManyAttributes = "TooManyAttributes";
    public const string UnknownAttribute = "UnknownAttribute";
    public const string NotPersonAttribute = "NotPersonAttribute";
    public const string NotFromSource = "NotFromSource";
    public const string SensitiveAttribute = "SensitiveAttribute";
    public const string InvalidValue = "InvalidValue";
    public const string InvalidAttributes = "InvalidAttributes";

    /// <summary>Identity already applied this event id with other content (DL-111 re-review): the new content is never taken.</summary>
    public const string ContentChanged = "ContentChanged";

    public static IReadOnlyList<string> All { get; } =
        [InvalidSource, InvalidEventId, InvalidEmployeeId, InvalidDates, TooManyAttributes, UnknownAttribute, NotPersonAttribute, NotFromSource, SensitiveAttribute, InvalidValue, InvalidAttributes, ContentChanged];
}

/// <summary>The outcome of one joiner: <see cref="JoinerOutcomes"/>, the person when there is one, and a code when refused.</summary>
public sealed record JoinerOutcome(string Status, Guid? PersonId, string? Code)
{
    public static JoinerOutcome Rejected(string code) => new(JoinerOutcomes.Rejected, null, code);
}

/// <summary>
/// Records people from the HR source (DL-111). Only Identity writes them: another module calls this contract and never touches
/// Identity's tables. A refusal changes nothing. Only Public and Internal attributes are stored until encryption is decided (DL-030).
/// </summary>
public interface IPersonRegistry
{
    /// <summary>
    /// Records a joiner. An event id Identity already answered is answered the same way again (Recorded or Superseded, with the same
    /// person) when its content hash matches, and refused as <see cref="JoinerCodes.ContentChanged"/> when it doesn't.
    /// </summary>
    Task<JoinerOutcome> RecordJoinerAsync(HrJoiner joiner, CancellationToken cancellationToken);

    /// <summary>How Identity answered an event, or null when it never applied it (DL-111 re-review): what Lifecycle asks after a crash.</summary>
    Task<AppliedHrEvent?> FindAppliedAsync(string source, string sourceEventId, CancellationToken cancellationToken);
}

/// <summary>An event Identity answered (DL-111 re-review): Recorded or Superseded, for which person, and the hash of what it was given.</summary>
public sealed record AppliedHrEvent(string Status, Guid PersonId, string ContentHash);

/// <summary>
/// A person from the HR source (DL-111) and their current attribute values, each with when the source last confirmed it, so the
/// caller judges freshness against the catalog. People aren't linked to sign-in ids yet (DL-059d).
/// </summary>
public sealed record PersonRecord(Guid PersonId, string Source, string EmployeeId, DateOnly StartDate, string LastSourceEventId, IReadOnlyList<PersonAttributeValue> Values)
{
    /// <summary>The person was anonymised (DL-113): no values, and the employee id is a random token that links to nobody.</summary>
    public bool Anonymised { get; init; }

    /// <summary>The internal id only: never the employee id or a value.</summary>
    public override string ToString() => $"{nameof(PersonRecord)} {PersonId}";
}

/// <summary>Reads people recorded from the HR source (DL-111).</summary>
public interface IPersonDirectory
{
    /// <summary>The most anonymised people one list returns.</summary>
    const int MaxAnonymisedListed = 10_000;

    /// <summary>The person with each value marked current or not against today's catalog (DL-113), or null.</summary>
    Task<PersonRecord?> FindAsync(Guid personId, CancellationToken cancellationToken);

    /// <summary>
    /// The people from <paramref name="source"/> that were anonymised (DL-113), oldest first, at most <see cref="MaxAnonymisedListed"/>:
    /// Lifecycle erases their employee ids from its event log.
    /// </summary>
    Task<IReadOnlyList<Guid>> ListAnonymisedAsync(string source, CancellationToken cancellationToken);

    /// <summary>The most people one list returns (a draft policy's preview, DL-114).</summary>
    const int MaxListed = 5_000;

    /// <summary>
    /// People who aren't anonymised, oldest first, at most <paramref name="limit"/> (capped at <see cref="MaxListed"/>), each value marked
    /// current or not as <see cref="FindAsync"/> does: what a draft policy's preview evaluates (DL-114).
    /// </summary>
    Task<IReadOnlyList<PersonRecord>> ListAsync(int limit, CancellationToken cancellationToken);
}
