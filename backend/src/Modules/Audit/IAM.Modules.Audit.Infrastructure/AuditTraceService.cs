using IAM.BuildingBlocks.Persistence;
using IAM.BuildingBlocks.Security;
using IAM.Modules.Audit.Application;
using IAM.Modules.Audit.Contracts;
using IAM.Modules.Audit.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace IAM.Modules.Audit.Infrastructure;

/// <summary>
/// Audit traces (DL-116), read with the audit reader login. A person's trace follows the correlation ids of the audit events that name
/// the person as their target and of the records each module says are theirs (<see cref="IPersonTraceRoots"/>): their HR events and
/// joiner plans, their requests and their provisioning items. Pages are in arrival order; payload fields are filtered by
/// <see cref="AuditTraceFields"/>; each row's hash and keyed proof are checked again (DL-121), so a changed row, or one written without
/// the key, reads as not intact. Auditors see such rows; the checks that decide leave them out (<see cref="AuditTrail"/>).
/// </summary>
public sealed class AuditTraceService(
    AuditDbContext db,
    IEnumerable<IPersonTraceRoots> roots,
    IAuditActorAccessor actor,
    IPermissionEvaluator permissions,
    IAuditTraceReadRecorder reads,
    AuditKeyring keys) : IAuditTraces
{
    public const string ReadAction = "audit.trace.read";

    /// <summary>The target type of a person's own audit events (Identity, DL-111).</summary>
    public const string PersonTarget = "identity.person";

    public async Task<AuditTracePage> ForCorrelationAsync(string correlationId, long? after, int pageSize, CancellationToken cancellationToken)
    {
        await RequireAsync(cancellationToken).ConfigureAwait(false);
        if (!AuditTraceFields.IsCorrelationId(correlationId))
        {
            throw new ArgumentException("A correlation id is 32 lower-case hex digits.", nameof(correlationId));
        }

        var page = await PageAsync([correlationId], after, pageSize, false, cancellationToken).ConfigureAwait(false);
        await reads.RecordAsync(new(null, correlationId, after, pageSize, page.Entries.Count, page.CorrelationCount, page.RootsTruncated), cancellationToken).ConfigureAwait(false);
        return page;
    }

    public async Task<AuditTracePage> ForPersonAsync(Guid personId, long? after, int pageSize, CancellationToken cancellationToken)
    {
        await RequireAsync(cancellationToken).ConfigureAwait(false);
        if (personId == Guid.Empty)
        {
            throw new ArgumentException("A person id is required.", nameof(personId));
        }

        // Every candidate root: the person's own audit events (newest first by their latest event) and each module's records of them.
        var target = personId.ToString();
        var candidates = new List<string>(await db.Events.AsNoTracking()
            .Where(e => e.TargetType == PersonTarget && e.TargetId == target)
            .GroupBy(e => e.CorrelationId)
            .Select(g => new { CorrelationId = g.Key, Latest = g.Max(e => e.Seq) })
            .OrderByDescending(g => g.Latest).ThenBy(g => g.CorrelationId)
            .Select(g => g.CorrelationId)
            .Take(IAuditTraces.MaxRoots + 1)
            .ToListAsync(cancellationToken).ConfigureAwait(false));
        foreach (var source in roots)
        {
            candidates.AddRange(await source.CorrelationIdsAsync(personId, IAuditTraces.MaxRoots + 1, cancellationToken).ConfigureAwait(false));
        }

        // DL-117: keep the newest MaxRoots, ranked by each one's latest audit event (an id with no event yet ranks last, ties by the id).
        // Each source gives at most MaxRoots + 1 distinct ids, newest first by its own records' time, so more than MaxRoots in total
        // means some were left out and the page says so. The roots are chosen again for each page: activity between pages can change them.
        var distinct = candidates.Where(AuditTraceFields.IsCorrelationId).Distinct(StringComparer.Ordinal).ToList();
        var latest = await db.Events.AsNoTracking()
            .Where(e => distinct.Contains(e.CorrelationId))
            .GroupBy(e => e.CorrelationId)
            .Select(g => new { CorrelationId = g.Key, Latest = g.Max(e => e.Seq) })
            .ToDictionaryAsync(g => g.CorrelationId, g => g.Latest, StringComparer.Ordinal, cancellationToken).ConfigureAwait(false);
        var ranked = distinct
            .OrderByDescending(c => latest.TryGetValue(c, out var seq) ? seq : long.MinValue)
            .ThenBy(c => c, StringComparer.Ordinal)
            .ToList();
        var truncated = ranked.Count > IAuditTraces.MaxRoots;
        var page = await PageAsync([.. ranked.Take(IAuditTraces.MaxRoots)], after, pageSize, truncated, cancellationToken).ConfigureAwait(false);
        await reads.RecordAsync(new(personId, null, after, pageSize, page.Entries.Count, page.CorrelationCount, page.RootsTruncated), cancellationToken).ConfigureAwait(false);
        return page;
    }

    private async Task<AuditTracePage> PageAsync(IReadOnlyList<string> correlations, long? after, int pageSize, bool truncated, CancellationToken cancellationToken)
    {
        if (pageSize is < 1 or > IAuditTraces.MaxPageSize || after is < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(pageSize), "The page size is 1 to 200 and the cursor is not negative.");
        }

        if (correlations.Count == 0)
        {
            return new([], null, 0, truncated);
        }

        var from = after ?? 0;
        var rows = await db.Events.AsNoTracking()
            .Where(e => correlations.Contains(e.CorrelationId) && e.Seq > from)
            .OrderBy(e => e.Seq)
            .Take(pageSize + 1)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var more = rows.Count > pageSize;
        var page = rows.Take(pageSize).Select(r => new AuditTraceEntry(
            r.Seq, r.OccurredAtUtc, r.Action, r.Outcome, r.TargetType, r.TargetId, r.ActorId, r.CorrelationId,
            AuditTraceFields.Select(AuditTrail.Payload(r.PayloadCanonical, out var parsed)), parsed && AuditTrail.Proven(r, keys))).ToList();
        return new(page, more ? page[^1].Seq : null, correlations.Count, truncated);
    }

    private async Task RequireAsync(CancellationToken cancellationToken)
    {
        if (actor.CurrentActor is not { Length: > 0 } subject || !await permissions.CanAsync(subject, ReadAction, cancellationToken).ConfigureAwait(false))
        {
            throw new AuditTraceAccessDeniedException();
        }
    }
}
