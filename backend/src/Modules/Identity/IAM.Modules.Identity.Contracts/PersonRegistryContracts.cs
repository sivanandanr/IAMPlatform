namespace IAM.Modules.Identity.Contracts;

/// <summary>
/// A joiner as the HR source reported it (DL-111, IAM-FR-006/007/008): the source and its event id, the person's id in that source,
/// the start date, when the source says the event took effect, and the attribute values by catalog key. The values are untrusted
/// until Identity checks them against the published catalog, and may be personal data: never logged.
/// </summary>
public sealed record HrJoiner(
    string Source,
    string SourceEventId,
    string EmployeeId,
    DateOnly StartDate,
    DateTimeOffset EffectiveAtUtc,
    IReadOnlyDictionary<string, string?> Attributes,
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

    public static IReadOnlyList<string> All { get; } =
        [InvalidSource, InvalidEventId, InvalidEmployeeId, InvalidDates, TooManyAttributes, UnknownAttribute, NotPersonAttribute, NotFromSource, SensitiveAttribute, InvalidValue];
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
    Task<JoinerOutcome> RecordJoinerAsync(HrJoiner joiner, CancellationToken cancellationToken);
}

/// <summary>
/// A person from the HR source (DL-111) and their current attribute values, each with when the source last confirmed it, so the
/// caller judges freshness against the catalog. People aren't linked to sign-in ids yet (DL-059d).
/// </summary>
public sealed record PersonRecord(Guid PersonId, string Source, string EmployeeId, DateOnly StartDate, string LastSourceEventId, IReadOnlyList<PersonAttributeValue> Values)
{
    /// <summary>The internal id only: never the employee id or a value.</summary>
    public override string ToString() => $"{nameof(PersonRecord)} {PersonId}";
}

/// <summary>Reads people recorded from the HR source (DL-111).</summary>
public interface IPersonDirectory
{
    Task<PersonRecord?> FindAsync(Guid personId, CancellationToken cancellationToken);
}
