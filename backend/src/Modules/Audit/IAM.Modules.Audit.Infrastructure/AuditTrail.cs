using System.Text.Json;
using IAM.Modules.Audit.Application;
using IAM.Modules.Audit.Contracts;
using IAM.Modules.Audit.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace IAM.Modules.Audit.Infrastructure;

/// <summary>
/// Reads one target's audit events with the audit login (DL-093). Each row's hash is recomputed from its stored columns and its keyed
/// proof checked against it (P0-013b, DL-121): a row without a valid proof (written by SQL without the key, changed after it was written,
/// or written before the proof existed) is no evidence, so it is left out and logged, and an inserted row can neither add evidence nor
/// make real evidence look tampered with. Leaving a row out never makes evidence appear: a check that needs a row still finds it missing.
/// The payload is the stored canonical JSON object of strings.
/// </summary>
public sealed partial class AuditTrail(AuditDbContext db, AuditKeyring keys, ILogger<AuditTrail> logger) : IAuditTrail
{
    public const int MaxEvents = 10_000;

    public async Task<IReadOnlyList<AuditTrailEntry>> ForTargetAsync(string targetType, string targetId, int max, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(targetType);
        ArgumentException.ThrowIfNullOrEmpty(targetId);
        ArgumentOutOfRangeException.ThrowIfLessThan(max, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(max, MaxEvents);
        return Read(await db.Events.AsNoTracking()
            .Where(e => e.TargetType == targetType && e.TargetId == targetId)
            .OrderBy(e => e.Seq)
            .Take(max + 1)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false), max);
    }

    public async Task<IReadOnlyList<AuditTrailEntry>> ForTargetMentioningAsync(
        string targetType, string targetId, IReadOnlyCollection<string> actions, string mention, int max, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(targetType);
        ArgumentException.ThrowIfNullOrEmpty(targetId);
        ArgumentNullException.ThrowIfNull(actions);
        ArgumentOutOfRangeException.ThrowIfLessThan(max, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(max, MaxEvents);

        // A fixed id only (letters, digits and hyphens), so the LIKE pattern EF builds from it has nothing to escape.
        if (string.IsNullOrEmpty(mention) || mention.Length > 64 || !mention.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') || actions.Count is 0 or > 20)
        {
            throw new ArgumentException("A mention is a fixed id, and one to twenty actions are named.", nameof(mention));
        }

        var named = actions.ToList();
        return Read(await db.Events.AsNoTracking()
            .Where(e => e.TargetType == targetType && e.TargetId == targetId && named.Contains(e.Action) && e.PayloadCanonical.Contains(mention))
            .OrderBy(e => e.Seq)
            .Take(max + 1)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false), max);
    }

    private List<AuditTrailEntry> Read(List<AuditEventRow> rows, int max)
    {
        // Counted before rows are left out: a target flooded with rows past the limit still fails closed (DL-121).
        if (rows.Count > max)
        {
            throw new AuditTrailTooLongException("The target has more audit events than allowed.");
        }

        var entries = new List<AuditTrailEntry>(rows.Count);
        foreach (var r in rows)
        {
            if (!Proven(r, keys))
            {
                LogUnproven(logger, r.Id, r.Seq, r.Action);
                continue;
            }

            entries.Add(new AuditTrailEntry(r.Id, r.Seq, r.Action, r.Outcome, Payload(r.PayloadCanonical, out var parsed), parsed, r.ActorId));
        }

        return entries;
    }

    /// <summary>
    /// Whether the row's stored hash matches its columns and its keyed proof matches that hash (P0-013b, DL-121). The proof is checked
    /// against the recomputed hash, so it covers every field.
    /// </summary>
    internal static bool Proven(AuditEventRow r, AuditKeyring keys)
    {
        var hash = AuditEventValidator.ComputeRowHash(new ValidatedAuditEvent(
            r.Id, r.RecordedAtUtc, r.OccurredAtUtc, r.ActorId, r.EffectiveActorId, r.Action, r.TargetType, r.TargetId, r.Outcome, r.Reason,
            r.CorrelationId, r.CausationId, r.PolicyVersionRef, r.PolicyVersionHash, r.PayloadCanonical, r.SchemaVersion));
        return string.Equals(r.RowHash, hash, StringComparison.Ordinal) && keys.Verify(r.MacKeyId, r.RowMac, hash);
    }

    // Ids and the action code only: never the payload or the actor.
    [LoggerMessage(EventId = 4121, Level = LogLevel.Warning,
        Message = "Audit row {RowId} (seq {Seq}, action {Action}) has no valid integrity proof and is not used as evidence (DL-121).")]
    private static partial void LogUnproven(ILogger logger, Guid rowId, long seq, string action);

    /// <summary>The payload's fields, or none (and <paramref name="parsed"/> false) if it isn't a flat object of strings.</summary>
    internal static Dictionary<string, string?> Payload(string canonical, out bool parsed)
    {
        var fields = new Dictionary<string, string?>(StringComparer.Ordinal);
        parsed = false;
        try
        {
            using var document = JsonDocument.Parse(canonical, new JsonDocumentOptions { MaxDepth = 2 });
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return fields;
            }

            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (property.Value.ValueKind is not (JsonValueKind.String or JsonValueKind.Null) || !fields.TryAdd(property.Name, property.Value.GetString()))
                {
                    fields.Clear();
                    return fields;
                }
            }

            parsed = true;
            return fields;
        }
        catch (JsonException)
        {
            return fields;
        }
    }
}
