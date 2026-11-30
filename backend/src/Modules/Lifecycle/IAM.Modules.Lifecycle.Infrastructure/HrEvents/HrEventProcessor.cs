using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using IAM.BuildingBlocks.Messaging;
using IAM.BuildingBlocks.Persistence;
using IAM.Modules.Audit.Contracts;
using IAM.Modules.Identity.Contracts;
using IAM.Modules.Lifecycle.Application.HrEvents;
using IAM.Modules.Lifecycle.Contracts;
using IAM.Modules.Lifecycle.Domain.HrEvents;
using IAM.Modules.Lifecycle.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace IAM.Modules.Lifecycle.Infrastructure.HrEvents;

/// <summary>Audit action codes of HR events (DL-111).</summary>
public static class HrEventAuditActions
{
    public const string Recorded = "lifecycle.hr_event.recorded";
    public const string Rejected = "lifecycle.hr_event.rejected";
    public const string Superseded = "lifecycle.hr_event.superseded";
    public const string Erased = "lifecycle.hr_event.erased";
    public const string Target = "lifecycle.hr_event";
    public const string ErasedTarget = "lifecycle.anonymised_employee";

    public static IReadOnlyList<string> All { get; } = [Recorded, Rejected, Superseded, Erased];
}

/// <summary>
/// Records one HR event and has Identity record the person (DL-111). The event is first saved as received, under a new trace; then
/// Identity is asked, through its contract only; then the decision, its audit event and (for a recorded joiner) the outbox message are
/// saved in one transaction. Identity keeps every answer with the content hash it was given (DL-111 re-review), so after a crash in
/// between the decision follows what Identity actually did: the same event is answered the same way, the same id with other content
/// is refused unless Identity already applied the first content (then that is what is recorded), and an event the source no longer
/// sends is decided by the sweep from Identity's answer, or withdrawn. Only the two races this flow expects (another pass received or
/// decided the event first) defer it; any other failure surfaces to the pass, counted by type. The content hash is keyed (DL-113, M1):
/// a stored event is always checked with the key it was stored under, and one whose key is gone is never matched. An event for a person
/// Identity anonymised is refused and its employee id isn't kept (DL-113, M5).
/// </summary>
public sealed class HrEventProcessor(
    LifecycleDbContext db, IPersonRegistry people, IPersonDirectory directory, IAuditWriter audit, TimeProvider clock, IIamDatabaseProvider provider, HrHashKeyring keyring) : IHrEventProcessor
{
    public async Task<HrEventResult> ProcessAsync(string source, HrSourceEvent hrEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(hrEvent);
        if (!HrEventRules.IsSource(source) || !HrEventRules.IsEventId(hrEvent.SourceEventId))
        {
            throw new ArgumentException("An HR event needs a source code and an event id; the source skips one without.", nameof(hrEvent));
        }

        db.ChangeTracker.Clear();
        var stored = await db.HrEvents.SingleOrDefaultAsync(e => e.Source == source && e.SourceEventId == hrEvent.SourceEventId, cancellationToken).ConfigureAwait(false);
        if (stored is { State: not HrEventState.Received })
        {
            return HrEventResult.AlreadyDecided;
        }

        var validEmployee = HrEventRules.IsEmployeeId(hrEvent.EmployeeId) ? hrEvent.EmployeeId : null;
        var anonymised = validEmployee is not null && await IsAnonymisedAsync(source, validEmployee, cancellationToken).ConfigureAwait(false);
        string hash;
        if (stored is null)
        {
            hash = ContentHash(keyring.ActiveKeyId, source, hrEvent);
            stored = HrEvent.Receive(
                Guid.CreateVersion7(), source, hrEvent.SourceEventId, HrEventRules.StoredKind(hrEvent.Kind),
                anonymised ? null : validEmployee, hrEvent.EffectiveAtUtc, hash, keyring.ActiveKeyId, ActivityTraceId.CreateRandom().ToHexString(), Now());
            db.HrEvents.Add(stored);
            try
            {
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (DbUpdateException ex) when (provider.IsUniqueViolation(ex))
            {
                // Another pass received it at the same moment: it decides it.
                return HrEventResult.Deferred;
            }
        }
        else
        {
            // Checked with the key it was stored under (a rotation never makes an unchanged event look changed); a row whose key is
            // gone, or from before keyed hashes, is never matched: the pass counts it as a failure and holds the person's later events.
            hash = keyring.Has(stored.ContentKeyId) ? ContentHash(stored.ContentKeyId!, source, hrEvent) : throw new HrHashKeyUnavailableException();
        }

        using var trace = MessageCorrelation.StartFor(stored.CorrelationId, "iam.lifecycle.hr_event");
        Decision decision;
        if (!string.Equals(stored.ContentHash, hash, StringComparison.Ordinal))
        {
            // Other content under an id already received: never taken. If Identity applied the first content before a crash, that
            // is what happened, and the decision says so.
            decision = await FromIdentityAsync(stored, cancellationToken).ConfigureAwait(false) ?? Decision.Refused(HrEventRules.ContentChanged);
        }
        else if (anonymised)
        {
            decision = Decision.Refused(HrEventRules.PersonAnonymised);
        }
        else if (hrEvent.ShapeError is { } shape)
        {
            decision = Decision.Refused(HrEventRules.IsCode(shape) ? shape : HrEventRules.MalformedEvent);
        }
        else if (!HrEventRules.IsKind(hrEvent.Kind))
        {
            decision = Decision.Refused(HrEventRules.UnsupportedKind);
        }
        else if (hrEvent.EmployeeId is null || hrEvent.StartDate is not { } start || hrEvent.EffectiveAtUtc is not { } effective)
        {
            decision = Decision.Refused(HrEventRules.MalformedEvent);
        }
        else
        {
            JoinerOutcome outcome;
            try
            {
                outcome = await people.RecordJoinerAsync(
                    new HrJoiner(source, hrEvent.SourceEventId, hrEvent.EmployeeId, start, effective, hrEvent.Attributes, stored.ContentHash, stored.CorrelationId), cancellationToken).ConfigureAwait(false);
            }
            catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException || provider.IsUniqueViolation(ex))
            {
                // Another pass recorded the same person or event at the same moment: the event stays received, and Identity's answer
                // decides it next pass.
                return HrEventResult.Deferred;
            }

            decision = Decision.From(outcome);
        }

        return await DecideAsync(stored, decision, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<HrEventResult>> SweepAsync(string source, IReadOnlySet<string> stillSent, DateTimeOffset receivedBefore, int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stillSent);
        db.ChangeTracker.Clear();
        var stale = await db.HrEvents
            .Where(e => e.Source == source && e.State == HrEventState.Received && e.ReceivedAtUtc < receivedBefore)
            .OrderBy(e => e.ReceivedAtUtc)
            .Take(limit + stillSent.Count)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var results = new List<HrEventResult>();
        foreach (var stored in stale.Where(e => !stillSent.Contains(e.SourceEventId)).Take(limit))
        {
            using var trace = MessageCorrelation.StartFor(stored.CorrelationId, "iam.lifecycle.hr_event.sweep");
            var decision = await FromIdentityAsync(stored, cancellationToken).ConfigureAwait(false) ?? Decision.Refused(HrEventRules.Withdrawn);
            results.Add(await DecideAsync(stored, decision, cancellationToken).ConfigureAwait(false));
        }

        return results;
    }

    /// <summary>The keyed hash (DL-113) of exactly what the source sent, under <paramref name="keyId"/>.</summary>
    public string ContentHash(string keyId, string source, HrSourceEvent hrEvent) => keyring.ContentHash(keyId, Canonical(source, hrEvent));

    /// <summary>Exactly what the source sent, in a fixed order and form (attributes by key, ordinal): what the keyed hash covers.</summary>
    public static string Canonical(string source, HrSourceEvent hrEvent)
    {
        ArgumentNullException.ThrowIfNull(hrEvent);
        return JsonSerializer.Serialize(new object?[]
        {
            "iam.lifecycle.hr_event.v1", source, hrEvent.SourceEventId, hrEvent.Kind, hrEvent.EmployeeId,
            hrEvent.StartDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            hrEvent.EffectiveAtUtc?.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture),
            (hrEvent.Attributes ?? new Dictionary<string, string?>()).OrderBy(a => a.Key, StringComparer.Ordinal).Select(a => new[] { a.Key, a.Value }).ToArray(),
            hrEvent.ShapeError,
        });
    }

    public async Task<int> EraseAnonymisedAsync(string source, CancellationToken cancellationToken)
    {
        if (!HrEventRules.IsSource(source))
        {
            throw new ArgumentException("An HR source code is needed.", nameof(source));
        }

        db.ChangeTracker.Clear();
        var anonymised = await directory.ListAnonymisedAsync(source, cancellationToken).ConfigureAwait(false);
        if (anonymised.Count == 0)
        {
            return 0;
        }

        var done = (await db.AnonymisedEmployees.AsNoTracking().Where(a => a.Source == source).Select(a => a.PersonId).ToListAsync(cancellationToken).ConfigureAwait(false)).ToHashSet();
        var erased = 0;
        foreach (var personId in anonymised.Where(p => !done.Contains(p)))
        {
            db.ChangeTracker.Clear();
            var employee = await db.HrEvents.AsNoTracking()
                .Where(e => e.Source == source && e.PersonId == personId && e.EmployeeId != null)
                .Select(e => e.EmployeeId)
                .FirstOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false);
            if (employee is null)
            {
                // Nothing here names them (every event Identity applied carries the employee id, so this is damage): never guessed.
                throw new InvalidOperationException("An anonymised person has no event with an employee id to erase (DL-113).");
            }

            var now = Now();
            await using var tx = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var events = await db.HrEvents.Where(e => e.Source == source && e.EmployeeId == employee).ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var hrEvent in events)
            {
                hrEvent.Erase(now);
            }

            var record = AnonymisedEmployee.Record(Guid.CreateVersion7(), source, keyring.EmployeeMarker(keyring.ActiveKeyId, source, employee), keyring.ActiveKeyId, personId, events.Count, now);
            db.AnonymisedEmployees.Add(record);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await audit.AppendAsync(tx.GetDbTransaction(), new AuditEventRecord
            {
                Action = HrEventAuditActions.Erased,
                TargetType = HrEventAuditActions.ErasedTarget,
                TargetId = record.Id.ToString(),
                Outcome = AuditOutcome.Succeeded,
                OccurredAtUtc = now,
                CorrelationId = ActivityTraceId.CreateRandom().ToHexString(),
                Payload =
                [
                    // Ids and counts only: never the employee id or the marker.
                    Field("source", source),
                    Field("personId", personId.ToString()),
                    Field("keyId", record.KeyId),
                    Field("erasedEvents", events.Count.ToString(CultureInfo.InvariantCulture)),
                ],
            }, cancellationToken).ConfigureAwait(false);
            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
            erased++;
        }

        return erased;
    }

    /// <summary>Whether Identity anonymised this employee: their keyed marker, under any key held, is on record (DL-113).</summary>
    private async Task<bool> IsAnonymisedAsync(string source, string employeeId, CancellationToken cancellationToken)
    {
        var markers = keyring.KeyIds.Select(k => keyring.EmployeeMarker(k, source, employeeId)).ToList();
        return await db.AnonymisedEmployees.AsNoTracking().AnyAsync(a => a.Source == source && markers.Contains(a.Marker), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>What Identity did with the event as first received, or null when it never applied it.</summary>
    private async Task<Decision?> FromIdentityAsync(HrEvent stored, CancellationToken cancellationToken)
    {
        var applied = await people.FindAppliedAsync(stored.Source, stored.SourceEventId, cancellationToken).ConfigureAwait(false);
        if (applied is null || !string.Equals(applied.ContentHash, stored.ContentHash, StringComparison.Ordinal))
        {
            return null;
        }

        return applied.Status == JoinerOutcomes.Recorded
            ? new Decision(HrEventState.Recorded, applied.PersonId, null)
            : new Decision(HrEventState.Superseded, applied.PersonId, null);
    }

    private async Task<HrEventResult> DecideAsync(HrEvent stored, Decision decision, CancellationToken cancellationToken)
    {
        var now = Now();
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        stored.Decide(decision.State, decision.PersonId, decision.Code, now);
        if (decision.State == HrEventState.Recorded)
        {
            var recorded = new JoinerRecorded(stored.Id, decision.PersonId!.Value, stored.Source, stored.SourceEventId);
            db.Outbox.Add(OutboxMessageRow.From(MessageEnvelopes.Create(recorded, LifecycleEvents.Source, stored.CorrelationId, null, $"lifecycle.joiner.recorded:{stored.Id:D}", now)));
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Another pass decided it first.
            return HrEventResult.Deferred;
        }

        await audit.AppendAsync(tx.GetDbTransaction(), Record(stored, now), cancellationToken).ConfigureAwait(false);
        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        return decision.State switch
        {
            HrEventState.Recorded => HrEventResult.Recorded,
            HrEventState.Superseded => HrEventResult.Superseded,
            _ => HrEventResult.Rejected,
        };
    }

    private DateTimeOffset Now() => UtcMicrosecondConverter.TruncateToMicroseconds(clock.GetUtcNow());

    private static AuditEventRecord Record(HrEvent stored, DateTimeOffset now) => new()
    {
        Action = stored.State switch
        {
            HrEventState.Recorded => HrEventAuditActions.Recorded,
            HrEventState.Superseded => HrEventAuditActions.Superseded,
            _ => HrEventAuditActions.Rejected,
        },
        TargetType = HrEventAuditActions.Target,
        TargetId = stored.Id.ToString(),
        Outcome = stored.State == HrEventState.Rejected ? AuditOutcome.Denied : AuditOutcome.Succeeded,
        OccurredAtUtc = now,
        CorrelationId = stored.CorrelationId,
        Payload =
        [
            // Ids and codes only: never the employee id or an attribute value.
            Field("source", stored.Source),
            Field("sourceEventId", stored.SourceEventId),
            Field("kind", stored.Kind),
            Field("contentHash", stored.ContentHash),
            Field("contentKeyId", stored.ContentKeyId ?? "none"),
            Field("personId", stored.PersonId?.ToString() ?? "none"),
            Field("code", stored.Code ?? "none"),
        ],
    };

    private static AuditPayloadField Field(string name, string value) => new(name, value, AuditFieldClass.Plain);

    private sealed record Decision(HrEventState State, Guid? PersonId, string? Code)
    {
        public static Decision Refused(string code) => new(HrEventState.Rejected, null, code);

        public static Decision From(JoinerOutcome outcome) => outcome.Status switch
        {
            JoinerOutcomes.Recorded when outcome.PersonId is { } person => new(HrEventState.Recorded, person, null),
            JoinerOutcomes.Superseded when outcome.PersonId is { } person => new(HrEventState.Superseded, person, null),
            JoinerOutcomes.Rejected when HrEventRules.IsCode(outcome.Code) => Refused(outcome.Code!),
            _ => Refused(HrEventRules.MalformedEvent),
        };
    }
}
