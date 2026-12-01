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
/// <see cref="AuditTraceFields"/>; each row's hash is checked again, so a changed row reads as not intact.
/// </summary>
public sealed class AuditTraceService(
    AuditDbContext db, IEnumerable<IPersonTraceRoots> roots, IAuditActorAccessor actor, IPermissionEvaluator permissions) : IAuditTraces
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

        return await PageAsync([correlationId], after, pageSize, false, cancellationToken).ConfigureAwait(false);
    }

    public async Task<AuditTracePage> ForPersonAsync(Guid personId, long? after, int pageSize, CancellationToken cancellationToken)
    {
        await RequireAsync(cancellationToken).ConfigureAwait(false);
        if (personId == Guid.Empty)
        {
            throw new ArgumentException("A person id is required.", nameof(personId));
        }

        var target = personId.ToString();
        var found = new List<string>(await db.Events.AsNoTracking()
            .Where(e => e.TargetType == PersonTarget && e.TargetId == target)
            .OrderByDescending(e => e.Seq)
            .Select(e => e.CorrelationId)
            .Distinct()
            .Take(IAuditTraces.MaxRoots + 1)
            .ToListAsync(cancellationToken).ConfigureAwait(false));
        foreach (var source in roots)
        {
            found.AddRange(await source.CorrelationIdsAsync(personId, IAuditTraces.MaxRoots + 1, cancellationToken).ConfigureAwait(false));
        }

        var distinct = found.Where(AuditTraceFields.IsCorrelationId).Distinct(StringComparer.Ordinal).ToList();
        var truncated = distinct.Count > IAuditTraces.MaxRoots;
        return await PageAsync([.. distinct.Take(IAuditTraces.MaxRoots)], after, pageSize, truncated, cancellationToken).ConfigureAwait(false);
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
            AuditTraceFields.Select(AuditTrail.Payload(r.PayloadCanonical, out var parsed)), parsed && AuditTrail.Intact(r))).ToList();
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
