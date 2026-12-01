namespace IAM.Modules.Audit.Contracts;

/// <summary>
/// A module's answer to "which correlation ids belong to this person?" (DL-116), so the audit trace of a person can follow their HR
/// event, joiner plan, requests and provisioning without the Audit module reading another module's tables. Ids only.
/// </summary>
public interface IPersonTraceRoots
{
    /// <summary>At most <paramref name="max"/> correlation ids of the person's records in this module, newest first.</summary>
    Task<IReadOnlyList<string>> CorrelationIdsAsync(Guid personId, int max, CancellationToken cancellationToken);
}

/// <summary>
/// One audit event in a trace (DL-116): when, what, the outcome, the target, who acted, the correlation id, whether the stored row is
/// intact, and only the payload fields that are ids, versions, hashes or codes. Never a reason, value or employee id.
/// </summary>
public sealed record AuditTraceEntry(
    long Seq,
    DateTimeOffset OccurredAtUtc,
    string Action,
    string Outcome,
    string TargetType,
    string? TargetId,
    string ActorId,
    string CorrelationId,
    IReadOnlyDictionary<string, string> Fields,
    bool Intact)
{
    public override string ToString() => $"{nameof(AuditTraceEntry)} {Seq} {Action}";
}

/// <summary>
/// One page of a trace, in the order the events arrived. <see cref="NextAfter"/> continues it; <see cref="RootsTruncated"/> says a
/// person had more correlation ids than one trace follows (the oldest were left out).
/// </summary>
public sealed record AuditTracePage(IReadOnlyList<AuditTraceEntry> Entries, long? NextAfter, int CorrelationCount, bool RootsTruncated);
