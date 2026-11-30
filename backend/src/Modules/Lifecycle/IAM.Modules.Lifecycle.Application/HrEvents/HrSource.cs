namespace IAM.Modules.Lifecycle.Application.HrEvents;

/// <summary>
/// One event as an HR source read it (DL-111). <see cref="ShapeError"/> is set when the record broke the source's format (an unknown
/// field, a bad date, a value that isn't text): the event is then refused with that code, without asking Identity. Values may be
/// personal data: never logged.
/// </summary>
public sealed record HrSourceEvent(
    string SourceEventId,
    string Kind,
    string? EmployeeId,
    DateOnly? StartDate,
    DateTimeOffset? EffectiveAtUtc,
    IReadOnlyDictionary<string, string?> Attributes,
    string? ShapeError)
{
    public override string ToString() => $"{nameof(HrSourceEvent)} {SourceEventId} {Kind}";
}

/// <summary>What one read of the source returned: its events, and how many records were skipped because they had no usable event id.</summary>
public sealed record HrSourceBatch(string Source, IReadOnlyList<HrSourceEvent> Events, int Skipped);

/// <summary>
/// An HR source (DL-111). Phase 0 has only the mock, which reads a reviewed file of synthetic people; a real source (SuccessFactors)
/// implements the same interface later. A source that can't be read throws <see cref="HrSourceUnavailableException"/> and nothing is
/// recorded from it.
/// </summary>
public interface IHrSource
{
    /// <summary>The source's code: the catalog's source system its attributes must name.</summary>
    string Source { get; }

    Task<HrSourceBatch> ReadAsync(CancellationToken cancellationToken);
}

/// <summary>The source as a whole couldn't be read (missing, too large, not the format): a code only, never its content.</summary>
public sealed class HrSourceUnavailableException : Exception
{
    public HrSourceUnavailableException()
    {
    }

    public HrSourceUnavailableException(string message)
        : base(message)
    {
    }

    public HrSourceUnavailableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>How a processed event ended, for the worker's counters: never a value.</summary>
public enum HrEventResult
{
    Recorded = 1,
    Rejected = 2,
    Superseded = 3,

    /// <summary>Already decided in an earlier pass: nothing to do.</summary>
    AlreadyDecided = 4,

    /// <summary>Another pass holds it, or Identity couldn't finish: tried again next pass.</summary>
    Deferred = 5,
}

/// <summary>Records one HR event and asks Identity to record the person (DL-111).</summary>
public interface IHrEventProcessor
{
    Task<HrEventResult> ProcessAsync(string source, HrSourceEvent hrEvent, CancellationToken cancellationToken);

    /// <summary>
    /// Decides received events that were left undecided and the source no longer sends (DL-111 re-review), oldest first, at most
    /// <paramref name="limit"/>: from Identity's answer when it applied one, otherwise as withdrawn.
    /// </summary>
    Task<IReadOnlyList<HrEventResult>> SweepAsync(string source, IReadOnlySet<string> stillSent, DateTimeOffset receivedBefore, int limit, CancellationToken cancellationToken);

    /// <summary>
    /// Erases the employee ids of people Identity anonymised from this source's event log and keeps a keyed marker of each (DL-113, M5),
    /// so their later events are refused. Runs before every pass; a failure stops the pass. Returns how many people were erased now.
    /// </summary>
    Task<int> EraseAnonymisedAsync(string source, CancellationToken cancellationToken);
}
