using System.Text.RegularExpressions;
using IAM.Modules.Identity.Domain.Attributes;

namespace IAM.Modules.Identity.Domain.People;

/// <summary>
/// A person as the HR source knows them (DL-111, IAM-FR-007): keyed by the source and the person's id in it, both exact strings (so
/// leading zeros stay), never matched by name or email. The source's latest event wins: an event that is not later than the one the
/// person holds changes nothing. People aren't linked to sign-in ids yet (DL-059d).
/// </summary>
public sealed class Person
{
    private Person()
    {
        Source = EmployeeId = LastSourceEventId = string.Empty;
    }

    public Guid Id { get; private set; }

    public string Source { get; private set; }

    public string EmployeeId { get; private set; }

    public DateOnly StartDate { get; private set; }

    /// <summary>When the source says the latest event it holds took effect.</summary>
    public DateTimeOffset LastEffectiveAtUtc { get; private set; }

    public string LastSourceEventId { get; private set; }

    /// <summary>The approved request that anonymised the person (DL-113), or null. An anonymised person never changes again.</summary>
    public Guid? AnonymisedByRequestId { get; private set; }

    public bool IsAnonymised => AnonymisedByRequestId is not null;

    public static Person Join(Guid id, string source, string employeeId, DateOnly startDate, DateTimeOffset effectiveAtUtc, string sourceEventId)
    {
        PersonRules.Require(source, sourceEventId, employeeId);
        return new Person { Id = id, Source = source, EmployeeId = employeeId, StartDate = startDate, LastEffectiveAtUtc = effectiveAtUtc, LastSourceEventId = sourceEventId };
    }

    /// <summary>
    /// Whether an event is later than the one the person holds: by when it took effect, then by event id (ordinal), so two events
    /// at the same moment are ordered the same way every time.
    /// </summary>
    public bool IsLater(DateTimeOffset effectiveAtUtc, string sourceEventId) =>
        effectiveAtUtc > LastEffectiveAtUtc
        || (effectiveAtUtc == LastEffectiveAtUtc && string.CompareOrdinal(sourceEventId, LastSourceEventId) > 0);

    public void Apply(DateOnly startDate, DateTimeOffset effectiveAtUtc, string sourceEventId)
    {
        if (IsAnonymised || !IsLater(effectiveAtUtc, sourceEventId))
        {
            throw new InvalidOperationException("Only a later event changes a person.");
        }

        PersonRules.Require(Source, sourceEventId, EmployeeId);
        StartDate = startDate;
        LastEffectiveAtUtc = effectiveAtUtc;
        LastSourceEventId = sourceEventId;
    }

    /// <summary>
    /// Anonymises the person under an approved request (DL-113): the employee id becomes a random token that links to nobody, so the
    /// HR source's id is no longer kept here. The database allows exactly this change, once, and only for an approved request.
    /// </summary>
    internal void Anonymise(Guid requestId)
    {
        if (IsAnonymised || requestId == Guid.Empty)
        {
            throw new InvalidOperationException("A person is anonymised once, by an approved request.");
        }

        EmployeeId = PersonRules.AnonymisedPrefix + Guid.NewGuid().ToString("N");
        AnonymisedByRequestId = requestId;
    }
}

/// <summary>A person's current value of one attribute (DL-111), checked against the published version it names.</summary>
public sealed class PersonAttributeValue
{
    private PersonAttributeValue()
    {
        Value = SourceEventId = string.Empty;
    }

    public Guid PersonId { get; private set; }

    public Guid AttributeDefinitionId { get; private set; }

    public Guid AttributeVersionId { get; private set; }

    /// <summary>The canonical text of the value; may be personal data, never logged.</summary>
    public string Value { get; private set; }

    public string SourceEventId { get; private set; }

    /// <summary>When the source last confirmed the value: the freshness the catalog judges.</summary>
    public DateTimeOffset SynchronizedAtUtc { get; private set; }

    public static PersonAttributeValue Create(Guid personId, Guid attributeDefinitionId, Guid attributeVersionId, string value, string sourceEventId, DateTimeOffset synchronizedAtUtc) =>
        new() { PersonId = personId, AttributeDefinitionId = attributeDefinitionId, AttributeVersionId = attributeVersionId, Value = value, SourceEventId = sourceEventId, SynchronizedAtUtc = synchronizedAtUtc };

    public void Confirm(Guid attributeVersionId, string value, string sourceEventId, DateTimeOffset synchronizedAtUtc)
    {
        AttributeVersionId = attributeVersionId;
        Value = value;
        SourceEventId = sourceEventId;
        SynchronizedAtUtc = synchronizedAtUtc;
    }

    public override string ToString() => $"{nameof(PersonAttributeValue)} {PersonId} {AttributeDefinitionId}";
}

/// <summary>
/// One change to a person's attribute (DL-111; spec 1.2: job, manager and org unit history is kept): the value it took, or none when
/// the source stopped sending it. Append-only: the database refuses changing or deleting a row.
/// </summary>
public sealed class PersonAttributeHistory
{
    private PersonAttributeHistory()
    {
        SourceEventId = string.Empty;
    }

    public Guid Id { get; private set; }

    public Guid PersonId { get; private set; }

    public Guid AttributeDefinitionId { get; private set; }

    public Guid? AttributeVersionId { get; private set; }

    /// <summary>The value from this event on, or null when the source stopped sending it; may be personal data, never logged.</summary>
    public string? Value { get; private set; }

    public string SourceEventId { get; private set; }

    public DateTimeOffset EffectiveAtUtc { get; private set; }

    public DateTimeOffset RecordedAtUtc { get; private set; }

    /// <summary>The approved request that blanked this row's value (DL-113), or null. Ids, versions and dates stay.</summary>
    public Guid? AnonymisedByRequestId { get; private set; }

    public static PersonAttributeHistory Create(Guid id, Guid personId, Guid attributeDefinitionId, Guid? attributeVersionId, string? value, string sourceEventId, DateTimeOffset effectiveAtUtc, DateTimeOffset recordedAtUtc) =>
        new()
        {
            Id = id,
            PersonId = personId,
            AttributeDefinitionId = attributeDefinitionId,
            AttributeVersionId = attributeVersionId,
            Value = value,
            SourceEventId = sourceEventId,
            EffectiveAtUtc = effectiveAtUtc,
            RecordedAtUtc = recordedAtUtc,
        };

    public override string ToString() => $"{nameof(PersonAttributeHistory)} {PersonId} {AttributeDefinitionId}";
}

/// <summary>
/// Each HR event Identity answered (DL-111 re-review), keyed by source and event id: whether it was applied or superseded, for which
/// person, and the hash of the content it was given. The same event asked again gets the same answer, so a crash between Identity's
/// save and Lifecycle's decision never splits the two; the same id with other content is refused. Append-only.
/// </summary>
public sealed class PersonEvent
{
    public const string Recorded = "Recorded";
    public const string Superseded = "Superseded";

    private PersonEvent()
    {
        Source = SourceEventId = ContentHash = Outcome = string.Empty;
    }

    public Guid Id { get; private set; }

    public string Source { get; private set; }

    public string SourceEventId { get; private set; }

    public Guid PersonId { get; private set; }

    public string ContentHash { get; private set; }

    public string Outcome { get; private set; }

    public DateTimeOffset AnsweredAtUtc { get; private set; }

    public static PersonEvent Answer(Guid id, string source, string sourceEventId, Guid personId, string contentHash, string outcome, DateTimeOffset now)
    {
        if (!PersonRules.IsSource(source) || !PersonRules.IsEventId(sourceEventId) || !PersonRules.IsContentHash(contentHash) || outcome is not (Recorded or Superseded))
        {
            throw new ArgumentException("An answered event needs a source, an event id, a content hash and Recorded or Superseded.");
        }

        return new PersonEvent { Id = id, Source = source, SourceEventId = sourceEventId, PersonId = personId, ContentHash = contentHash, Outcome = outcome, AnsweredAtUtc = now };
    }

    public override string ToString() => $"{nameof(PersonEvent)} {Source} {SourceEventId} {Outcome}";
}

/// <summary>The shape rules of what the HR source sends (DL-111). Checked before anything is read or stored.</summary>
public static partial class PersonRules
{
    public const int SourceMaxLength = AttributeRules.SourceSystemMaxLength;
    public const int EventIdMaxLength = 64;
    public const int EmployeeIdMaxLength = 64;
    /// <summary>The most attributes one event may carry: their keys and versions must fit one audit field each (2,000 characters).</summary>
    public const int MaxAttributes = 25;
    public const int ValueMaxLength = AttributeRules.MaxValueLength;

    /// <summary>The start of an anonymised person's employee id (DL-113): a random token; HR ids never contain ":", so it is never mistaken for one.</summary>
    public const string AnonymisedPrefix = "anon:";

    /// <summary>The earliest and latest start dates taken: anything else is a source error, never guessed.</summary>
    public static readonly DateOnly EarliestStart = new(1950, 1, 1);
    public static readonly DateOnly LatestStart = new(2100, 12, 31);

    /// <summary>The same lower-case code the catalog uses for an attribute's source system.</summary>
    public static bool IsSource(string? source) => source is not null && source.Length <= SourceMaxLength && SourcePattern().IsMatch(source);

    public static bool IsEventId(string? id) => id is not null && id.Length <= EventIdMaxLength && EventIdPattern().IsMatch(id);

    /// <summary>Letters, digits, '-' and '_' exactly as sent: no trimming, case folding or number parsing, so "00123" stays.</summary>
    public static bool IsEmployeeId(string? id) => id is not null && id.Length <= EmployeeIdMaxLength && EmployeeIdPattern().IsMatch(id);

    /// <summary>A lower-case SHA-256, as Lifecycle hashes what the source sent.</summary>
    public static bool IsContentHash(string? hash) => hash is { Length: 64 } && hash.All(char.IsAsciiHexDigitLower);

    public static void Require(string source, string sourceEventId, string employeeId)
    {
        if (!IsSource(source) || !IsEventId(sourceEventId) || !IsEmployeeId(employeeId))
        {
            throw new ArgumentException("A person needs a source code, an event id and an employee id of letters, digits, '-' or '_'.");
        }
    }

    [GeneratedRegex(@"^[a-z][a-z0-9_]{0,63}\z", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex SourcePattern();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._:-]{0,63}\z", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex EventIdPattern();

    [GeneratedRegex(@"^[A-Za-z0-9_-]{1,64}\z", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex EmployeeIdPattern();
}
