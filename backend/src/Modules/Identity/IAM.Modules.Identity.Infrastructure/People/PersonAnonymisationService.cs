using System.Diagnostics;
using IAM.BuildingBlocks.Abstractions.SecondPerson;
using IAM.BuildingBlocks.Persistence;
using IAM.BuildingBlocks.Security;
using IAM.Modules.Administration.Contracts;
using IAM.Modules.Audit.Contracts;
using IAM.Modules.Identity.Application.People;
using IAM.Modules.Identity.Domain.People;
using IAM.Modules.Identity.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace IAM.Modules.Identity.Infrastructure.People;

/// <summary>Audit action codes of anonymisation (DL-113).</summary>
public static class PersonAnonymisationAuditActions
{
    public const string Proposed = "identity.person.anonymisation_proposed";
    public const string Approved = "identity.person.anonymised";
    public const string Rejected = "identity.person.anonymisation_rejected";
    public const string Withdrawn = "identity.person.anonymisation_withdrawn";
    public const string Refused = "identity.person.anonymisation_refused";

    public static IReadOnlyList<string> All { get; } = [Proposed, Approved, Rejected, Withdrawn, Refused];
}

/// <summary>
/// Anonymising a person (DL-113, M5). Each step and its audit event are saved in one transaction; every refusal, including a missing
/// permission, is audited as denied with its code. The audit trail holds ids, codes and who decided: never a value or employee id.
/// </summary>
public sealed class PersonAnonymisationService(
    IdentityDbContext db,
    IAuditWriter audit,
    TimeProvider clock,
    IIamDatabaseProvider databaseProvider,
    IAuditActorAccessor actorAccessor,
    IPermissionEvaluator permissions,
    IAuditTrail trail) : IPersonAnonymisationAdministration
{
    /// <summary>The most decision records one request may have before it is refused; a real one has one before it is decided.</summary>
    public const int MaxAuditEvents = 20;

    private const string ProposedState = nameof(SecondPersonState.Proposed);

    private static readonly string[] DecisionActions =
        [PersonAnonymisationAuditActions.Proposed, PersonAnonymisationAuditActions.Approved, PersonAnonymisationAuditActions.Rejected, PersonAnonymisationAuditActions.Withdrawn];

    public async Task<PersonAnonymisationView> ProposeAsync(Guid personId, string reason, CancellationToken cancellationToken)
    {
        var actor = Actor();
        var person = await db.People.SingleOrDefaultAsync(p => p.Id == personId, cancellationToken).ConfigureAwait(false) ?? throw new PersonAnonymisationNotFoundException();
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        PersonAnonymisationRequest request;
        try
        {
            await RequireAsync(actor, AccessActions.PeopleAnonymise, AnonymisationRefusal.NotAllowed, cancellationToken).ConfigureAwait(false);
            if (await db.PersonAnonymisationRequests.AnyAsync(r => r.PersonId == personId && r.State == ProposedState, cancellationToken).ConfigureAwait(false))
            {
                throw new AnonymisationRefusedException(AnonymisationRefusal.AlreadyPending);
            }

            request = PersonAnonymisationRequest.Propose(Guid.CreateVersion7(), person, actor, reason, Now());
        }
        catch (AnonymisationRefusedException refusal)
        {
            await RefuseAsync(tx, personId, "propose", refusal, null, cancellationToken).ConfigureAwait(false);
            throw;
        }

        var row = new PersonAnonymisationRequestRow
        {
            Id = request.Id,
            PersonId = request.PersonId,
            Maker = request.Maker,
            Reason = request.Reason,
            ProposedAtUtc = request.ProposedAtUtc,
            State = request.State.ToString(),
        };
        db.PersonAnonymisationRequests.Add(row);
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        await audit.AppendAsync(tx.GetDbTransaction(), Event(PersonAnonymisationAuditActions.Proposed, request, AuditOutcome.Succeeded, request.Reason), cancellationToken).ConfigureAwait(false);
        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        return View(request);
    }

    public async Task<PersonAnonymisationView?> FindAsync(Guid requestId, CancellationToken cancellationToken)
    {
        await RequireAsync(Actor(), AccessActions.PeopleApproveAnonymisation, AnonymisationRefusal.NotAllowed, cancellationToken).ConfigureAwait(false);
        var row = await db.PersonAnonymisationRequests.AsNoTracking().SingleOrDefaultAsync(r => r.Id == requestId, cancellationToken).ConfigureAwait(false);
        return row is null ? null : View(Restore(row));
    }

    public async Task<PersonAnonymisationView> ApproveAsync(Guid requestId, bool legalHoldCleared, string? reason, CancellationToken cancellationToken)
    {
        var actor = Actor();
        var row = await LoadAsync(requestId, cancellationToken).ConfigureAwait(false);
        var person = await db.People.SingleOrDefaultAsync(p => p.Id == row.PersonId, cancellationToken).ConfigureAwait(false)
            ?? throw new AnonymisationRefusedException(AnonymisationRefusal.InvalidRecord);
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        PersonAnonymisationRequest request;
        try
        {
            request = Restore(row);
            request.RequireDecider(actor);
            await RequireAsync(actor, AccessActions.PeopleApproveAnonymisation, AnonymisationRefusal.NotAllowed, cancellationToken).ConfigureAwait(false);
            await RequireAsync(request.Maker, AccessActions.PeopleAnonymise, AnonymisationRefusal.MakerNoLongerAllowed, cancellationToken).ConfigureAwait(false);

            // DL-122 review: only a proposal the audit trail backs is approved, so a request row inserted by SQL alone is never acted on.
            if (!await ProposalBackedAsync(row, cancellationToken).ConfigureAwait(false))
            {
                throw new AnonymisationRefusedException(AnonymisationRefusal.ProposalUnproven);
            }

            request.Approve(actor, legalHoldCleared, reason, person, Now());
        }
        catch (AnonymisationRefusedException refusal)
        {
            await RefuseAsync(tx, row.PersonId, "approve", refusal, requestId, cancellationToken).ConfigureAwait(false);
            throw;
        }

        // The request is saved approved, and the values removed, before the person changes: the database lets the person's key and
        // history change only under an approved request that names them.
        Apply(row, request);
        var values = await db.PersonAttributeValues.Where(v => v.PersonId == person.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        db.PersonAttributeValues.RemoveRange(values);
        await db.SaveVersionsInOrderAsync(person, SaveAsync, cancellationToken).ConfigureAwait(false);

        // History is append-only for the application: this one change is made by a bulk update the database checks row by row.
        var blanked = await db.PersonAttributeHistory
            .Where(h => h.PersonId == person.Id && h.AnonymisedByRequestId == null)
            .ExecuteUpdateAsync(set => set.SetProperty(h => h.Value, (string?)null).SetProperty(h => h.AnonymisedByRequestId, request.Id), cancellationToken)
            .ConfigureAwait(false);

        // DL-120 h: the makers' evidence notes about the person are replaced by a fixed marker; the database allows that one change, and
        // only once the person is anonymised. A link of an anonymised person is never trusted, so nothing relies on the note any more.
        var notesErased = await db.PersonLinkRequests
            .Where(l => l.PersonId == person.Id && l.EvidenceNote != null && l.EvidenceNote != PersonLinkEvidence.Erased)
            .ExecuteUpdateAsync(set => set.SetProperty(l => l.EvidenceNote, PersonLinkEvidence.Erased), cancellationToken)
            .ConfigureAwait(false);

        await audit.AppendAsync(
            tx.GetDbTransaction(),
            Event(PersonAnonymisationAuditActions.Approved, request, AuditOutcome.Succeeded, request.DecisionReason,
                Field("valuesRemoved", values.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                Field("historyBlanked", blanked.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                Field("notesErased", notesErased.ToString(System.Globalization.CultureInfo.InvariantCulture))),
            cancellationToken).ConfigureAwait(false);
        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        return View(request);
    }

    public Task<PersonAnonymisationView> RejectAsync(Guid requestId, string reason, CancellationToken cancellationToken) =>
        DecideAsync(requestId, "reject", PersonAnonymisationAuditActions.Rejected, async (request, actor) =>
        {
            request.RequireDecider(actor);
            await RequireAsync(actor, AccessActions.PeopleApproveAnonymisation, AnonymisationRefusal.NotAllowed, cancellationToken).ConfigureAwait(false);
            request.Reject(actor, reason, Now());
        }, cancellationToken);

    public Task<PersonAnonymisationView> WithdrawAsync(Guid requestId, string? reason, CancellationToken cancellationToken) =>
        DecideAsync(requestId, "withdraw", PersonAnonymisationAuditActions.Withdrawn, async (request, actor) =>
        {
            await RequireAsync(actor, AccessActions.PeopleAnonymise, AnonymisationRefusal.NotAllowed, cancellationToken).ConfigureAwait(false);
            request.Withdraw(actor, reason, Now());
        }, cancellationToken);

    private async Task<PersonAnonymisationView> DecideAsync(Guid requestId, string step, string action, Func<PersonAnonymisationRequest, string, Task> decide, CancellationToken cancellationToken)
    {
        var actor = Actor();
        var row = await LoadAsync(requestId, cancellationToken).ConfigureAwait(false);
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        PersonAnonymisationRequest request;
        try
        {
            request = Restore(row);
            await decide(request, actor).ConfigureAwait(false);
        }
        catch (AnonymisationRefusedException refusal)
        {
            await RefuseAsync(tx, row.PersonId, step, refusal, requestId, cancellationToken).ConfigureAwait(false);
            throw;
        }

        Apply(row, request);
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        await audit.AppendAsync(tx.GetDbTransaction(), Event(action, request, AuditOutcome.Succeeded, request.DecisionReason), cancellationToken).ConfigureAwait(false);
        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        return View(request);
    }

    /// <summary>
    /// Whether the trail holds exactly one proven <c>Succeeded</c> proposal of this request by its maker, naming the maker and the Proposed
    /// state, and nothing that decided it (DL-122 review, after DL-120 and DL-121). Too many records is not backed.
    /// </summary>
    private async Task<bool> ProposalBackedAsync(PersonAnonymisationRequestRow row, CancellationToken cancellationToken)
    {
        IReadOnlyList<AuditTrailEntry> entries;
        try
        {
            entries = await trail.ForTargetMentioningAsync(
                PersonAuditActions.Target, row.PersonId.ToString(), DecisionActions, row.Id.ToString(), MaxAuditEvents, cancellationToken).ConfigureAwait(false);
        }
        catch (AuditTrailTooLongException)
        {
            return false;
        }

        var mine = entries.Where(e => e.Outcome == "Succeeded" && e.Payload.TryGetValue("requestId", out var id) && id == row.Id.ToString()).ToList();
        var proposed = mine.FindAll(e => e.Action == PersonAnonymisationAuditActions.Proposed);
        return entries.All(e => e.Intact) && proposed.Count == 1 && mine.Count == 1
            && string.Equals(proposed[0].ActorId, row.Maker, StringComparison.Ordinal)
            && proposed[0].Payload.TryGetValue("maker", out var maker) && string.Equals(maker, row.Maker, StringComparison.Ordinal)
            && proposed[0].Payload.TryGetValue("state", out var state) && state == ProposedState;
    }

    private static PersonAnonymisationRequest Restore(PersonAnonymisationRequestRow row) => PersonAnonymisationRequest.Restore(
        row.Id, row.PersonId, row.LegalHoldCleared, row.Maker, row.Reason, row.ProposedAtUtc,
        row.State switch
        {
            nameof(SecondPersonState.Proposed) => SecondPersonState.Proposed,
            nameof(SecondPersonState.Approved) => SecondPersonState.Approved,
            nameof(SecondPersonState.Rejected) => SecondPersonState.Rejected,
            nameof(SecondPersonState.Withdrawn) => SecondPersonState.Withdrawn,
            _ => 0,
        },
        row.Checker, row.DecisionReason, row.DecidedAtUtc);

    private static void Apply(PersonAnonymisationRequestRow row, PersonAnonymisationRequest request)
    {
        row.State = request.State.ToString();
        row.LegalHoldCleared = request.LegalHoldCleared;
        row.Checker = request.Checker;
        row.DecisionReason = request.DecisionReason;
        row.DecidedAtUtc = request.DecidedAtUtc;
    }

    private async Task<PersonAnonymisationRequestRow> LoadAsync(Guid id, CancellationToken cancellationToken) =>
        await db.PersonAnonymisationRequests.SingleOrDefaultAsync(r => r.Id == id, cancellationToken).ConfigureAwait(false) ?? throw new PersonAnonymisationNotFoundException();

    private async Task RequireAsync(string person, string action, AnonymisationRefusal refusal, CancellationToken cancellationToken)
    {
        if (!await permissions.CanAsync(person, action, cancellationToken).ConfigureAwait(false))
        {
            throw new AnonymisationRefusedException(refusal);
        }
    }

    private string Actor() =>
        actorAccessor.CurrentActor is { Length: > 0 } actor ? actor : throw new AnonymisationRefusedException(AnonymisationRefusal.NotAllowed);

    private DateTimeOffset Now() => UtcMicrosecondConverter.TruncateToMicroseconds(clock.GetUtcNow());

    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException || databaseProvider.IsUniqueViolation(ex) || databaseProvider.IsConcurrencyFailure(ex))
        {
            throw new PersonAnonymisationConflictException("The person or the request was changed by someone else; reload and try again.", ex);
        }
    }

    private async Task RefuseAsync(IDbContextTransaction tx, Guid personId, string step, AnonymisationRefusedException refusal, Guid? requestId, CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        List<AuditPayloadField> payload = [Field("step", step), Field("refusal", (refusal.Refusal ?? AnonymisationRefusal.InvalidRecord).ToString())];
        if (requestId is { } id)
        {
            payload.Add(Field("requestId", id.ToString()));
        }

        await audit.AppendAsync(tx.GetDbTransaction(), new AuditEventRecord
        {
            Action = PersonAnonymisationAuditActions.Refused,
            TargetType = PersonAuditActions.Target,
            TargetId = personId.ToString(),
            Outcome = AuditOutcome.Denied,
            OccurredAtUtc = Now(),
            CorrelationId = Activity.Current?.TraceId.ToHexString() ?? Guid.NewGuid().ToString("N"),
            Payload = [.. payload],
        }, cancellationToken).ConfigureAwait(false);
        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private AuditEventRecord Event(string action, PersonAnonymisationRequest request, AuditOutcome outcome, string? reason, params AuditPayloadField[] extra) => new()
    {
        Action = action,
        TargetType = PersonAuditActions.Target,
        TargetId = request.PersonId.ToString(),
        Outcome = outcome,
        OccurredAtUtc = Now(),
        CorrelationId = Activity.Current?.TraceId.ToHexString() ?? Guid.NewGuid().ToString("N"),
        Reason = reason,
        Payload =
        [
            Field("requestId", request.Id.ToString()),
            Field("maker", request.Maker),
            Field("state", request.State.ToString()),
            Field("legalHoldCleared", request.LegalHoldCleared ? "true" : "false"),
            .. extra,
        ],
    };

    private static AuditPayloadField Field(string name, string value) => new(name, value, AuditFieldClass.Plain);

    private static PersonAnonymisationView View(PersonAnonymisationRequest r) => new(
        r.Id, r.PersonId, r.Maker, r.Reason, r.ProposedAtUtc, r.State.ToString(), r.LegalHoldCleared, r.Checker, r.DecisionReason, r.DecidedAtUtc);
}
