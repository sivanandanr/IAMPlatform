using IAM.BuildingBlocks.Persistence;
using IAM.Modules.Audit.Contracts;
using IAM.Modules.Identity.Contracts;
using IAM.Modules.Identity.Domain.Attributes;
using IAM.Modules.Identity.Domain.People;
using IAM.Modules.Identity.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using DomainValue = IAM.Modules.Identity.Domain.People.PersonAttributeValue;

namespace IAM.Modules.Identity.Infrastructure.People;

/// <summary>Audit action codes of people recorded from HR (DL-111).</summary>
public static class PersonAuditActions
{
    public const string JoinerRecorded = "identity.person.joiner_recorded";
    public const string Target = "identity.person";

    public static IReadOnlyList<string> All { get; } = [JoinerRecorded];
}

/// <summary>
/// People from the HR source (DL-111). Every attribute must be a published catalog attribute about a person whose source is the event's
/// source, Public or Internal (DL-030 undecided), with a value the catalog's type and normalisation take, or null (the source cleared
/// it); one that isn't refuses the whole event and nothing changes. The event's attributes are the person's whole set: one the source
/// stopped sending, or sent as null, is removed and the removal kept in the history. Every answer (recorded or superseded) is kept
/// with the content hash, so the same event is always answered the same way (DL-111 re-review). The person, the values, the history and the audit event (ids and keys only, never a value) are
/// saved in one transaction.
/// </summary>
public sealed class PersonRegistry(IdentityDbContext db, IAttributeCatalog catalog, IAuditWriter audit, TimeProvider clock) : IPersonRegistry, IPersonDirectory
{
    /// <summary>How far ahead of this clock the source's effective time may be: more is a source error.</summary>
    public static readonly TimeSpan MaxClockSkew = TimeSpan.FromDays(1);

    public async Task<JoinerOutcome> RecordJoinerAsync(HrJoiner joiner, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(joiner);
        if (!PersonRules.IsContentHash(joiner.ContentHash))
        {
            throw new ArgumentException("A joiner needs Lifecycle's content hash.", nameof(joiner));
        }

        var now = UtcMicrosecondConverter.TruncateToMicroseconds(clock.GetUtcNow());
        if (Shape(joiner, now) is { } shape)
        {
            return JoinerOutcome.Rejected(shape);
        }

        // An event already answered gets the same answer, whatever the catalog says now (DL-111 re-review): after a crash between
        // this save and Lifecycle's decision, Lifecycle asks again and must hear what was done.
        if (await FindAppliedAsync(joiner.Source, joiner.SourceEventId, cancellationToken).ConfigureAwait(false) is { } answered)
        {
            return string.Equals(answered.ContentHash, joiner.ContentHash, StringComparison.Ordinal)
                ? new JoinerOutcome(answered.Status, answered.PersonId, null)
                : JoinerOutcome.Rejected(JoinerCodes.ContentChanged);
        }

        var effective = UtcMicrosecondConverter.TruncateToMicroseconds(joiner.EffectiveAtUtc.ToUniversalTime());
        var checkedValues = new List<(PublishedAttributeDefinition Definition, string? Value)>(joiner.Attributes.Count);
        foreach (var (key, raw) in joiner.Attributes.OrderBy(a => a.Key, StringComparer.Ordinal))
        {
            var definition = await catalog.FindPublishedByKeyAsync(key, cancellationToken).ConfigureAwait(false);
            if (Check(definition, joiner.Source, raw) is { } code)
            {
                return JoinerOutcome.Rejected(code);
            }

            checkedValues.Add((definition!, raw is null ? null : Canonical(definition!, raw)));
        }

        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var person = await db.People.SingleOrDefaultAsync(p => p.Source == joiner.Source && p.EmployeeId == joiner.EmployeeId, cancellationToken).ConfigureAwait(false);
        if (person is not null && !person.IsLater(effective, joiner.SourceEventId))
        {
            // An event that isn't later than the one the person holds changes nothing; the answer is kept all the same.
            db.PersonEvents.Add(PersonEvent.Answer(Guid.CreateVersion7(), joiner.Source, joiner.SourceEventId, person.Id, joiner.ContentHash, PersonEvent.Superseded, now));
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new JoinerOutcome(JoinerOutcomes.Superseded, person.Id, null);
        }

        var created = person is null;
        if (person is null)
        {
            person = Person.Join(Guid.CreateVersion7(), joiner.Source, joiner.EmployeeId, joiner.StartDate, effective, joiner.SourceEventId);
            db.People.Add(person);
        }
        else
        {
            person.Apply(joiner.StartDate, effective, joiner.SourceEventId);
        }

        var current = created
            ? []
            : await db.PersonAttributeValues.Where(v => v.PersonId == person.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        var changed = Reconcile(person.Id, current, checkedValues, joiner.SourceEventId, effective, now);
        db.PersonEvents.Add(PersonEvent.Answer(Guid.CreateVersion7(), joiner.Source, joiner.SourceEventId, person.Id, joiner.ContentHash, PersonEvent.Recorded, now));

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await audit.AppendAsync(tx.GetDbTransaction(), Record(person, created, checkedValues, changed, joiner.CorrelationId, now), cancellationToken).ConfigureAwait(false);
        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new JoinerOutcome(JoinerOutcomes.Recorded, person.Id, null);
    }

    public async Task<AppliedHrEvent?> FindAppliedAsync(string source, string sourceEventId, CancellationToken cancellationToken)
    {
        if (!PersonRules.IsSource(source) || !PersonRules.IsEventId(sourceEventId))
        {
            return null;
        }

        var answered = await db.PersonEvents.AsNoTracking()
            .SingleOrDefaultAsync(e => e.Source == source && e.SourceEventId == sourceEventId, cancellationToken).ConfigureAwait(false);
        return answered is null ? null : new AppliedHrEvent(answered.Outcome, answered.PersonId, answered.ContentHash);
    }

    public async Task<PersonRecord?> FindAsync(Guid personId, CancellationToken cancellationToken)
    {
        var person = await db.People.AsNoTracking().SingleOrDefaultAsync(p => p.Id == personId, cancellationToken).ConfigureAwait(false);
        if (person is null)
        {
            return null;
        }

        var stored = await (from v in db.PersonAttributeValues.AsNoTracking()
                            join d in db.AttributeDefinitions.AsNoTracking() on v.AttributeDefinitionId equals d.Id
                            where v.PersonId == personId
                            orderby d.Key
                            select new { v.AttributeDefinitionId, v.AttributeVersionId, d.Key, v.Value, v.SynchronizedAtUtc })
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        // Each value is current only under the attribute's current published version, and only if it still passes that version's
        // rules (DL-113, M5): a stale one counts as missing, so a rule that needs it holds. The next HR event stores fresh values.
        var values = new List<Contracts.PersonAttributeValue>(stored.Count);
        foreach (var v in stored)
        {
            var published = await catalog.FindPublishedByIdAsync(v.AttributeDefinitionId, cancellationToken).ConfigureAwait(false);
            var current = published is not null && published.VersionId == v.AttributeVersionId
                && Check(published, person.Source, v.Value) is null
                && string.Equals(Canonical(published, v.Value), v.Value, StringComparison.Ordinal);
            values.Add(new Contracts.PersonAttributeValue(v.AttributeDefinitionId, v.Key, v.Value, v.SynchronizedAtUtc) { Current = current });
        }

        return new PersonRecord(person.Id, person.Source, person.EmployeeId, person.StartDate, person.LastSourceEventId, values) { Anonymised = person.IsAnonymised };
    }

    public async Task<IReadOnlyList<PersonRecord>> ListAsync(int limit, CancellationToken cancellationToken)
    {
        var take = Math.Clamp(limit, 0, IPersonDirectory.MaxListed);
        var people = await db.People.AsNoTracking()
            .Where(p => p.AnonymisedByRequestId == null)
            .OrderBy(p => p.Id)
            .Take(take)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        if (people.Count == 0)
        {
            return [];
        }

        var ids = people.Select(p => p.Id).ToList();
        var stored = await (from v in db.PersonAttributeValues.AsNoTracking()
                            join d in db.AttributeDefinitions.AsNoTracking() on v.AttributeDefinitionId equals d.Id
                            where ids.Contains(v.PersonId)
                            select new { v.PersonId, v.AttributeDefinitionId, v.AttributeVersionId, d.Key, v.Value, v.SynchronizedAtUtc })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var published = new Dictionary<Guid, PublishedAttributeDefinition?>();
        foreach (var definitionId in stored.Select(v => v.AttributeDefinitionId).Distinct())
        {
            published[definitionId] = await catalog.FindPublishedByIdAsync(definitionId, cancellationToken).ConfigureAwait(false);
        }

        var byPerson = stored.ToLookup(v => v.PersonId);
        return [.. people.Select(person => new PersonRecord(
            person.Id, person.Source, person.EmployeeId, person.StartDate, person.LastSourceEventId,
            [.. byPerson[person.Id].OrderBy(v => v.Key, StringComparer.Ordinal).Select(v =>
            {
                var definition = published[v.AttributeDefinitionId];
                var current = definition is not null && definition.VersionId == v.AttributeVersionId
                    && Check(definition, person.Source, v.Value) is null
                    && string.Equals(Canonical(definition, v.Value), v.Value, StringComparison.Ordinal);
                return new Contracts.PersonAttributeValue(v.AttributeDefinitionId, v.Key, v.Value, v.SynchronizedAtUtc) { Current = current };
            })]))];
    }

    public async Task<IReadOnlyList<Guid>> ListAnonymisedAsync(string source, CancellationToken cancellationToken)
    {
        if (!PersonRules.IsSource(source))
        {
            return [];
        }

        return await db.People.AsNoTracking()
            .Where(p => p.Source == source && p.AnonymisedByRequestId != null)
            .OrderBy(p => p.AnonymisedByRequestId)
            .Select(p => p.Id)
            .Take(IPersonDirectory.MaxAnonymisedListed)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>The shape of the event, before anything is read: a code, or null when it is well formed.</summary>
    public static string? Shape(HrJoiner joiner, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(joiner);
        if (!PersonRules.IsSource(joiner.Source))
        {
            return JoinerCodes.InvalidSource;
        }

        if (!PersonRules.IsEventId(joiner.SourceEventId))
        {
            return JoinerCodes.InvalidEventId;
        }

        if (!PersonRules.IsEmployeeId(joiner.EmployeeId))
        {
            return JoinerCodes.InvalidEmployeeId;
        }

        if (joiner.StartDate < PersonRules.EarliestStart || joiner.StartDate > PersonRules.LatestStart
            || joiner.EffectiveAtUtc == default || joiner.EffectiveAtUtc > now + MaxClockSkew)
        {
            return JoinerCodes.InvalidDates;
        }

        if (joiner.Attributes is null)
        {
            return JoinerCodes.InvalidAttributes;
        }

        return joiner.Attributes.Count > PersonRules.MaxAttributes ? JoinerCodes.TooManyAttributes : null;
    }

    /// <summary>
    /// Why an attribute and its value are refused, or null when they are taken. A null value is the source clearing the field: the
    /// attribute must still be one this source may send, and the stored value is then removed.
    /// </summary>
    public static string? Check(PublishedAttributeDefinition? definition, string source, string? raw)
    {
        if (definition is null)
        {
            return JoinerCodes.UnknownAttribute;
        }

        if (definition.SubjectScope != nameof(AttributeSubjectScope.Beneficiary))
        {
            return JoinerCodes.NotPersonAttribute;
        }

        if (!string.Equals(definition.SourceSystem, source, StringComparison.Ordinal))
        {
            return JoinerCodes.NotFromSource;
        }

        // Only Public and Internal values are stored in plain columns until encryption is decided (DL-030).
        if (definition.Sensitivity is not (nameof(AttributeSensitivity.Public) or nameof(AttributeSensitivity.Internal)))
        {
            return JoinerCodes.SensitiveAttribute;
        }

        return raw is not null && Canonical(definition, raw) is null ? JoinerCodes.InvalidValue : null;
    }

    private static string? Canonical(PublishedAttributeDefinition definition, string? raw)
    {
        if (!Enum.TryParse<AttributeDataType>(definition.DataType, out var type) || !Enum.IsDefined(type)
            || !Enum.TryParse<AttributeSubjectScope>(definition.SubjectScope, out var scope)
            || !Enum.TryParse<AttributeSensitivity>(definition.Sensitivity, out var sensitivity)
            || !Enum.TryParse<AttributeNormalization>(definition.Normalization, out var normalization))
        {
            return null;
        }

        var draft = new AttributeDraft(definition.DisplayName, type, scope, definition.SourceSystem, sensitivity, normalization, definition.FreshnessMaxAgeMinutes, definition.MaxLength, []);
        var result = AttributeValueValidator.Validate(draft, raw);
        return result.IsValid && result.Canonical is { Length: > 0 and <= PersonRules.ValueMaxLength } canonical ? canonical : null;
    }

    /// <summary>Brings the stored values to the event's set and keeps every change in the history. Returns how many changed.</summary>
    private int Reconcile(Guid personId, List<DomainValue> current, List<(PublishedAttributeDefinition Definition, string? Value)> incoming, string eventId, DateTimeOffset effective, DateTimeOffset now)
    {
        var changed = 0;
        var byDefinition = current.ToDictionary(v => v.AttributeDefinitionId);
        foreach (var (definition, value) in incoming)
        {
            // A null value is a removal (left in byDefinition and removed below), or nothing at all when none was stored.
            if (value is null)
            {
                continue;
            }

            if (byDefinition.Remove(definition.AttributeDefinitionId, out var stored))
            {
                var differs = !string.Equals(stored.Value, value, StringComparison.Ordinal) || stored.AttributeVersionId != definition.VersionId;
                stored.Confirm(definition.VersionId, value, eventId, now);
                if (!differs)
                {
                    continue;
                }
            }
            else
            {
                db.PersonAttributeValues.Add(DomainValue.Create(personId, definition.AttributeDefinitionId, definition.VersionId, value, eventId, now));
            }

            db.PersonAttributeHistory.Add(PersonAttributeHistory.Create(Guid.CreateVersion7(), personId, definition.AttributeDefinitionId, definition.VersionId, value, eventId, effective, now));
            changed++;
        }

        // What the source no longer sends is removed, and the removal kept.
        foreach (var gone in byDefinition.Values)
        {
            db.PersonAttributeValues.Remove(gone);
            db.PersonAttributeHistory.Add(PersonAttributeHistory.Create(Guid.CreateVersion7(), personId, gone.AttributeDefinitionId, null, null, eventId, effective, now));
            changed++;
        }

        return changed;
    }

    private static AuditEventRecord Record(Person person, bool created, List<(PublishedAttributeDefinition Definition, string? Value)> values, int changed, string correlation, DateTimeOffset now) => new()
    {
        Action = PersonAuditActions.JoinerRecorded,
        TargetType = PersonAuditActions.Target,
        TargetId = person.Id.ToString(),
        Outcome = AuditOutcome.Succeeded,
        OccurredAtUtc = now,
        CorrelationId = correlation,
        Payload =
        [
            // Ids, keys and counts only: never the employee id or a value (they may be personal data).
            Field("created", created ? "true" : "false"),
            Field("source", person.Source),
            Field("sourceEventId", person.LastSourceEventId),
            Field("attributes", string.Join(',', values.Select(v => v.Definition.Key))),
            Field("attributeVersions", string.Join(',', values.Select(v => v.Definition.VersionId.ToString()))),
            Field("changed", changed.ToString(System.Globalization.CultureInfo.InvariantCulture)),
        ],
    };

    private static AuditPayloadField Field(string name, string value) => new(name, value, AuditFieldClass.Plain);
}
