using System.Text.RegularExpressions;

namespace IAM.Modules.Lifecycle.Domain.HrEvents;

/// <summary>Where an HR event stands (DL-111). It leaves <see cref="Received"/> once, and never changes again.</summary>
public enum HrEventState
{
    Received = 1,
    Recorded = 2,
    Rejected = 3,
    Superseded = 4,
}

/// <summary>
/// One event from the HR source (DL-111, IAM-FR-008): which source and its event id (unique together, so a repeat is recognised), the
/// kind, whose it is, when it took effect, a hash of exactly what the source sent, and how it ended. The attribute values are not kept
/// here: Identity holds them. The database refuses any change but the one decision, and refuses deleting a row.
/// </summary>
public sealed class HrEvent
{
    private HrEvent()
    {
        Source = SourceEventId = Kind = ContentHash = CorrelationId = string.Empty;
    }

    public Guid Id { get; private set; }

    public string Source { get; private set; }

    public string SourceEventId { get; private set; }

    public string Kind { get; private set; }

    /// <summary>The person's id in the source, or null when what the source sent isn't a valid one (the event is then refused).</summary>
    public string? EmployeeId { get; private set; }

    public DateTimeOffset? EffectiveAtUtc { get; private set; }

    /// <summary>SHA-256 of what the source sent, in a fixed form: the same event id with other content is never taken.</summary>
    public string ContentHash { get; private set; }

    public HrEventState State { get; private set; }

    /// <summary>Why the event was refused: a code, never a value.</summary>
    public string? Code { get; private set; }

    public Guid? PersonId { get; private set; }

    public string CorrelationId { get; private set; }

    public DateTimeOffset ReceivedAtUtc { get; private set; }

    public DateTimeOffset? DecidedAtUtc { get; private set; }

    public static HrEvent Receive(Guid id, string source, string sourceEventId, string kind, string? employeeId, DateTimeOffset? effectiveAtUtc, string contentHash, string correlationId, DateTimeOffset now)
    {
        if (!HrEventRules.IsSource(source) || !HrEventRules.IsEventId(sourceEventId) || !HrEventRules.IsKindCode(kind)
            || (employeeId is not null && !HrEventRules.IsEmployeeId(employeeId))
            || contentHash is not { Length: 64 } || !contentHash.All(char.IsAsciiHexDigitLower)
            || correlationId is not { Length: 32 } || !correlationId.All(char.IsAsciiHexDigitLower))
        {
            throw new ArgumentException("An HR event needs a source, an event id, a kind, a valid or no employee id, a content hash and a correlation id.");
        }

        return new HrEvent
        {
            Id = id,
            Source = source,
            SourceEventId = sourceEventId,
            Kind = kind,
            EmployeeId = employeeId,
            EffectiveAtUtc = effectiveAtUtc?.ToUniversalTime(),
            ContentHash = contentHash,
            State = HrEventState.Received,
            CorrelationId = correlationId,
            ReceivedAtUtc = now,
        };
    }

    /// <summary>Records how the event ended: once, from <see cref="HrEventState.Received"/> only.</summary>
    public void Decide(HrEventState state, Guid? personId, string? code, DateTimeOffset now)
    {
        if (State != HrEventState.Received || state == HrEventState.Received || !Enum.IsDefined(state))
        {
            throw new InvalidOperationException("An HR event is decided once, from Received.");
        }

        if ((state == HrEventState.Rejected) != (code is not null) || (code is not null && !HrEventRules.IsCode(code))
            || (state is HrEventState.Recorded or HrEventState.Superseded && personId is null))
        {
            throw new ArgumentException("A refused event needs a code and nothing else does; a recorded or superseded one needs its person.");
        }

        State = state;
        PersonId = personId;
        Code = code;
        DecidedAtUtc = now;
    }

    public override string ToString() => $"{nameof(HrEvent)} {Source} {SourceEventId} {State}";
}

/// <summary>The kinds of HR event and the shape rules (DL-111). Slice 10.1 takes joiners only.</summary>
public static partial class HrEventRules
{
    public const string Joiner = "Joiner";
    public const int SourceMaxLength = 64;
    public const int EventIdMaxLength = 64;
    public const int EmployeeIdMaxLength = 64;
    public const int KindMaxLength = 16;
    public const int CodeMaxLength = 32;

    /// <summary>Lifecycle's own refusal codes, beside Identity's (<c>JoinerCodes</c>).</summary>
    public const string MalformedEvent = "MalformedEvent";

    public const string UnsupportedKind = "UnsupportedKind";

    public const string ContentChanged = "ContentChanged";

    /// <summary>The same event id more than once in one read of the source: none of them is taken (file order never decides).</summary>
    public const string DuplicateEventId = "DuplicateEventId";

    /// <summary>A received event the source no longer sends, which Identity never applied: nothing is left to record.</summary>
    public const string Withdrawn = "Withdrawn";

    /// <summary>Unknown: what is stored for a kind that isn't even a short word.</summary>
    public const string UnknownKind = "Unknown";

    /// <summary>Whether this slice handles the kind: joiners only.</summary>
    public static bool IsKind(string? kind) => kind == Joiner;

    /// <summary>A kind as stored: a short word, so an unsupported one is kept as sent and refused.</summary>
    public static bool IsKindCode(string? kind) => kind is { Length: > 0 and <= KindMaxLength } && kind.All(char.IsAsciiLetter);

    public static string StoredKind(string? kind) => IsKindCode(kind) ? kind! : UnknownKind;

    public static bool IsSource(string? source) => source is not null && source.Length <= SourceMaxLength && SourcePattern().IsMatch(source);

    public static bool IsEventId(string? id) => id is not null && id.Length <= EventIdMaxLength && EventIdPattern().IsMatch(id);

    public static bool IsEmployeeId(string? id) => id is not null && id.Length <= EmployeeIdMaxLength && EmployeeIdPattern().IsMatch(id);

    public static bool IsCode(string? code) => code is { Length: > 0 and <= CodeMaxLength } && code.All(char.IsAsciiLetter);

    [GeneratedRegex(@"^[a-z][a-z0-9_]{0,63}\z", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex SourcePattern();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._:-]{0,63}\z", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex EventIdPattern();

    [GeneratedRegex(@"^[A-Za-z0-9_-]{1,64}\z", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex EmployeeIdPattern();
}
