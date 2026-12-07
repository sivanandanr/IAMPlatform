using System.Diagnostics;
using IAM.BuildingBlocks.Abstractions.People;
using IAM.BuildingBlocks.Abstractions.SecondPerson;
using IAM.BuildingBlocks.Persistence;
using IAM.BuildingBlocks.Security;
using IAM.Modules.Administration.Contracts;
using IAM.Modules.Audit.Contracts;
using IAM.Modules.Identity.Application.People;
using IAM.Modules.Identity.Contracts;
using IAM.Modules.Identity.Domain.People;
using IAM.Modules.Identity.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace IAM.Modules.Identity.Infrastructure.People;

/// <summary>Audit action codes of person links (DL-116).</summary>
public static class PersonLinkAuditActions
{
    public const string Proposed = "identity.person.link_proposed";
    public const string Approved = "identity.person.linked";
    public const string Rejected = "identity.person.link_rejected";
    public const string Withdrawn = "identity.person.link_withdrawn";
    public const string Refused = "identity.person.link_refused";

    /// <summary>Ending a link (DL-118).</summary>
    public const string EndProposed = "identity.person.link_end_proposed";
    public const string Ended = "identity.person.unlinked";
    public const string EndRejected = "identity.person.link_end_rejected";
    public const string EndWithdrawn = "identity.person.link_end_withdrawn";

    /// <summary>A checker read a waiting link's evidence (DL-120 c).</summary>
    public const string EvidenceRead = "identity.person.link_evidence_read";

    /// <summary>The target of a refusal about a request id that names no request, so no person (DL-120 h).</summary>
    public const string RequestTarget = "identity.person_link_request";

    public static IReadOnlyList<string> All { get; } = [Proposed, Approved, Rejected, Withdrawn, Refused, EndProposed, Ended, EndRejected, EndWithdrawn, EvidenceRead];
}

/// <summary>
/// Linking a person recorded from HR to a sign-in id (DL-116). Each step and its audit event are saved in one transaction; every
/// refusal, including a missing permission, is audited as denied with its code. The audit trail holds ids, codes and who decided:
/// never a value or employee id.
/// </summary>
public sealed class PersonLinkService(
    IdentityDbContext db,
    IAuditWriter audit,
    TimeProvider clock,
    IIamDatabaseProvider databaseProvider,
    IAuditActorAccessor actorAccessor,
    IPermissionEvaluator permissions,
    IPersonDirectory directory,
    PersonLinkEvidenceSettings evidenceSettings,
    IAttributeCatalog catalog) : IPersonLinkAdministration
{
    /// <summary>The sensitivities whose values a checker is shown as evidence; any other value is withheld (DL-120 h, rule 9).</summary>
    private static readonly HashSet<string> ShownSensitivities = new(StringComparer.Ordinal) { "Public", "Internal" };

    private const string ProposedState = nameof(SecondPersonState.Proposed);
    private const string ApprovedState = nameof(SecondPersonState.Approved);

    public async Task<PersonLinkView> ProposeAsync(Guid personId, string signInId, string reason, string evidenceNote, CancellationToken cancellationToken)
    {
        var actor = Actor();
        var person = await db.People.AsNoTracking().SingleOrDefaultAsync(p => p.Id == personId, cancellationToken).ConfigureAwait(false) ?? throw new PersonLinkNotFoundException();
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        PersonLinkRequest request;
        try
        {
            await RequireAsync(actor, AccessActions.PeopleLink, PersonLinkRefusal.NotAllowed, cancellationToken).ConfigureAwait(false);
            request = PersonLinkRequest.Propose(Guid.CreateVersion7(), person, signInId, actor, reason, evidenceNote, Now());
            await RequireNotSamePersonAsync(actor, personId, cancellationToken, signInId: request.SignInId).ConfigureAwait(false);
            await RequireFreeAsync(request, cancellationToken).ConfigureAwait(false);
            if (await db.PersonLinkRequests.AnyAsync(r => (r.PersonId == personId || r.SignInId == request.SignInId) && r.State == ProposedState, cancellationToken).ConfigureAwait(false))
            {
                throw new PersonLinkRefusedException(PersonLinkRefusal.AlreadyPending);
            }
        }
        catch (PersonLinkRefusedException refusal)
        {
            await RefuseAsync(tx, personId, "propose", refusal, null, cancellationToken).ConfigureAwait(false);
            throw;
        }

        db.PersonLinkRequests.Add(new PersonLinkRequestRow
        {
            Id = request.Id,
            PersonId = request.PersonId,
            SignInId = request.SignInId,
            Maker = request.Maker,
            Reason = request.Reason,
            EvidenceNote = request.EvidenceNote,
            ProposedAtUtc = request.ProposedAtUtc,
            State = request.State.ToString(),
        });
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        await audit.AppendAsync(tx.GetDbTransaction(), Event(PersonLinkAuditActions.Proposed, request, request.Reason), cancellationToken).ConfigureAwait(false);
        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        return View(request);
    }

    public async Task<PersonLinkView?> FindAsync(Guid requestId, CancellationToken cancellationToken)
    {
        await RequireAsync(Actor(), AccessActions.PeopleApproveLink, PersonLinkRefusal.NotAllowed, cancellationToken).ConfigureAwait(false);
        var row = await db.PersonLinkRequests.AsNoTracking().SingleOrDefaultAsync(r => r.Id == requestId, cancellationToken).ConfigureAwait(false);
        return row is null ? null : View(Restore(row));
    }

    public async Task<PersonLinkEvidenceView?> EvidenceAsync(Guid requestId, CancellationToken cancellationToken)
    {
        var actor = Actor();
        var row = await db.PersonLinkRequests.AsNoTracking().SingleOrDefaultAsync(r => r.Id == requestId, cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            // The permission still decides first, so an id never tells someone without it whether a request exists; a refusal is audited
            // against the request id, as there is no person to name (DL-120 h).
            try
            {
                await RequireAsync(actor, AccessActions.PeopleApproveLink, PersonLinkRefusal.NotAllowed, cancellationToken).ConfigureAwait(false);
            }
            catch (PersonLinkRefusedException refusal)
            {
                await using var refused = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
                await RefuseAsync(refused, null, "evidence", refusal, requestId, cancellationToken).ConfigureAwait(false);
                throw;
            }

            return null;
        }

        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        PersonRecord person;
        try
        {
            await RequireAsync(actor, AccessActions.PeopleApproveLink, PersonLinkRefusal.NotAllowed, cancellationToken).ConfigureAwait(false);
            var request = Restore(row);
            if (request.State != SecondPersonState.Proposed)
            {
                throw new PersonLinkRefusedException(PersonLinkRefusal.NotProposed);
            }

            request.RequireDecider(actor);
            await RequireNotSamePersonAsync(actor, row.PersonId, cancellationToken, row.Maker, row.SignInId).ConfigureAwait(false);
            person = await directory.FindAsync(row.PersonId, cancellationToken).ConfigureAwait(false) ?? throw new PersonLinkRefusedException(PersonLinkRefusal.InvalidRecord);
            if (person.Anonymised)
            {
                throw new PersonLinkRefusedException(PersonLinkRefusal.PersonAnonymised);
            }
        }
        catch (PersonLinkRefusedException refusal)
        {
            await RefuseAsync(tx, row.PersonId, "evidence", refusal, requestId, cancellationToken).ConfigureAwait(false);
            throw;
        }

        // DL-120 h: each key's sensitivity is read as published now, so a value raised to Confidential or Restricted is withheld at once;
        // a key that is not registered shows nothing either.
        var values = new List<PersonLinkEvidenceValue>(evidenceSettings.AttributeKeys.Count);
        foreach (var key in evidenceSettings.AttributeKeys)
        {
            var definition = await catalog.FindPublishedByKeyAsync(key, cancellationToken).ConfigureAwait(false);
            var held = person.Values.FirstOrDefault(v => string.Equals(v.Key, key, StringComparison.Ordinal));
            values.Add(definition is null || !ShownSensitivities.Contains(definition.Sensitivity)
                ? new PersonLinkEvidenceValue(key, null, false, Withheld: true)
                : new PersonLinkEvidenceValue(key, held?.Value, held?.Current ?? false));
        }

        await audit.AppendAsync(tx.GetDbTransaction(), new AuditEventRecord
        {
            Action = PersonLinkAuditActions.EvidenceRead,
            TargetType = PersonAuditActions.Target,
            TargetId = row.PersonId.ToString(),
            Outcome = AuditOutcome.Succeeded,
            OccurredAtUtc = Now(),
            CorrelationId = Activity.Current?.TraceId.ToHexString() ?? Guid.NewGuid().ToString("N"),
            Payload =
            [
                Field("requestId", row.Id.ToString()),
                Field("valuesShown", values.Count(v => !v.Withheld).ToString(System.Globalization.CultureInfo.InvariantCulture)),
                Field("valuesWithheld", values.Count(v => v.Withheld).ToString(System.Globalization.CultureInfo.InvariantCulture)),
            ],
        }, cancellationToken).ConfigureAwait(false);
        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new PersonLinkEvidenceView(row.Id, row.PersonId, row.SignInId, person.StartDate, row.EvidenceNote, values);
    }

    public Task<PersonLinkView> ApproveAsync(Guid requestId, string? reason, CancellationToken cancellationToken) =>
        DecideAsync(requestId, "approve", PersonLinkAuditActions.Approved, async (request, actor) =>
        {
            request.RequireDecider(actor);
            await RequireAsync(actor, AccessActions.PeopleApproveLink, PersonLinkRefusal.NotAllowed, cancellationToken).ConfigureAwait(false);
            await RequireNotSamePersonAsync(actor, request.PersonId, cancellationToken, request.Maker, request.SignInId).ConfigureAwait(false);
            await RequireAsync(request.Maker, AccessActions.PeopleLink, PersonLinkRefusal.MakerNoLongerAllowed, cancellationToken).ConfigureAwait(false);
            var person = await db.People.AsNoTracking().SingleOrDefaultAsync(p => p.Id == request.PersonId, cancellationToken).ConfigureAwait(false)
                ?? throw new PersonLinkRefusedException(PersonLinkRefusal.InvalidRecord);
            await RequireFreeAsync(request, cancellationToken).ConfigureAwait(false);
            request.Approve(actor, reason, person, Now());
        }, cancellationToken);

    public Task<PersonLinkView> RejectAsync(Guid requestId, string reason, CancellationToken cancellationToken) =>
        DecideAsync(requestId, "reject", PersonLinkAuditActions.Rejected, async (request, actor) =>
        {
            request.RequireDecider(actor);
            await RequireAsync(actor, AccessActions.PeopleApproveLink, PersonLinkRefusal.NotAllowed, cancellationToken).ConfigureAwait(false);
            await RequireNotSamePersonAsync(actor, request.PersonId, cancellationToken, request.Maker, request.SignInId).ConfigureAwait(false);
            request.Reject(actor, reason, Now());
        }, cancellationToken);

    public Task<PersonLinkView> WithdrawAsync(Guid requestId, string? reason, CancellationToken cancellationToken) =>
        DecideAsync(requestId, "withdraw", PersonLinkAuditActions.Withdrawn, async (request, actor) =>
        {
            await RequireAsync(actor, AccessActions.PeopleLink, PersonLinkRefusal.NotAllowed, cancellationToken).ConfigureAwait(false);
            request.Withdraw(actor, reason, Now());
        }, cancellationToken);

    private async Task<PersonLinkView> DecideAsync(Guid requestId, string step, string action, Func<PersonLinkRequest, string, Task> decide, CancellationToken cancellationToken)
    {
        var actor = Actor();
        var row = await db.PersonLinkRequests.SingleOrDefaultAsync(r => r.Id == requestId, cancellationToken).ConfigureAwait(false) ?? throw new PersonLinkNotFoundException();
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        PersonLinkRequest request;
        try
        {
            request = Restore(row);
            await decide(request, actor).ConfigureAwait(false);
        }
        catch (PersonLinkRefusedException refusal)
        {
            await RefuseAsync(tx, row.PersonId, step, refusal, requestId, cancellationToken).ConfigureAwait(false);
            throw;
        }

        row.State = request.State.ToString();
        row.Checker = request.Checker;
        row.DecisionReason = request.DecisionReason;
        row.DecidedAtUtc = request.DecidedAtUtc;
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        await audit.AppendAsync(tx.GetDbTransaction(), Event(action, request, request.DecisionReason), cancellationToken).ConfigureAwait(false);
        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        return View(request);
    }

    public async Task<PersonLinkEndView> ProposeEndAsync(Guid linkId, string reason, CancellationToken cancellationToken)
    {
        var actor = Actor();
        var linkRow = await db.PersonLinkRequests.AsNoTracking().SingleOrDefaultAsync(r => r.Id == linkId, cancellationToken).ConfigureAwait(false) ?? throw new PersonLinkNotFoundException();
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        PersonLinkEndRequest request;
        try
        {
            await RequireAsync(actor, AccessActions.PeopleLink, PersonLinkRefusal.NotAllowed, cancellationToken).ConfigureAwait(false);
            request = PersonLinkEndRequest.Propose(Guid.CreateVersion7(), Restore(linkRow), actor, reason, Now());
            await RequireNotSamePersonAsync(actor, linkRow.PersonId, cancellationToken, signInId: linkRow.SignInId).ConfigureAwait(false);
            if (await db.PersonLinkEndRequests.AnyAsync(r => r.LinkId == linkId && r.State == ProposedState, cancellationToken).ConfigureAwait(false))
            {
                throw new PersonLinkRefusedException(PersonLinkRefusal.AlreadyPending);
            }
        }
        catch (PersonLinkRefusedException refusal)
        {
            await RefuseAsync(tx, linkRow.PersonId, "end-propose", refusal, linkId, cancellationToken, "linkId").ConfigureAwait(false);
            throw;
        }

        db.PersonLinkEndRequests.Add(new PersonLinkEndRequestRow
        {
            Id = request.Id,
            LinkId = request.LinkId,
            PersonId = request.PersonId,
            SignInId = request.SignInId,
            Maker = request.Maker,
            Reason = request.Reason,
            ProposedAtUtc = request.ProposedAtUtc,
            State = request.State.ToString(),
        });
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        await audit.AppendAsync(tx.GetDbTransaction(), EndEvent(PersonLinkAuditActions.EndProposed, request, request.Reason), cancellationToken).ConfigureAwait(false);
        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        return EndView(request);
    }

    public async Task<PersonLinkEndView?> FindEndAsync(Guid endRequestId, CancellationToken cancellationToken)
    {
        await RequireAsync(Actor(), AccessActions.PeopleApproveLink, PersonLinkRefusal.NotAllowed, cancellationToken).ConfigureAwait(false);
        var row = await db.PersonLinkEndRequests.AsNoTracking().SingleOrDefaultAsync(r => r.Id == endRequestId, cancellationToken).ConfigureAwait(false);
        return row is null ? null : EndView(RestoreEnd(row));
    }

    public Task<PersonLinkEndView> ApproveEndAsync(Guid endRequestId, string? reason, CancellationToken cancellationToken) =>
        DecideEndAsync(endRequestId, "end-approve", PersonLinkAuditActions.Ended, async (request, link, actor) =>
        {
            request.RequireDecider(actor);
            await RequireAsync(actor, AccessActions.PeopleApproveLink, PersonLinkRefusal.NotAllowed, cancellationToken).ConfigureAwait(false);
            await RequireNotSamePersonAsync(actor, request.PersonId, cancellationToken, request.Maker, request.SignInId).ConfigureAwait(false);
            await RequireAsync(request.Maker, AccessActions.PeopleLink, PersonLinkRefusal.MakerNoLongerAllowed, cancellationToken).ConfigureAwait(false);
            request.Approve(actor, reason, link, Now());
        }, cancellationToken);

    public Task<PersonLinkEndView> RejectEndAsync(Guid endRequestId, string reason, CancellationToken cancellationToken) =>
        DecideEndAsync(endRequestId, "end-reject", PersonLinkAuditActions.EndRejected, async (request, _, actor) =>
        {
            request.RequireDecider(actor);
            await RequireAsync(actor, AccessActions.PeopleApproveLink, PersonLinkRefusal.NotAllowed, cancellationToken).ConfigureAwait(false);
            await RequireNotSamePersonAsync(actor, request.PersonId, cancellationToken, request.Maker, request.SignInId).ConfigureAwait(false);
            request.Reject(actor, reason, Now());
        }, cancellationToken);

    public Task<PersonLinkEndView> WithdrawEndAsync(Guid endRequestId, string? reason, CancellationToken cancellationToken) =>
        DecideEndAsync(endRequestId, "end-withdraw", PersonLinkAuditActions.EndWithdrawn, async (request, _, actor) =>
        {
            await RequireAsync(actor, AccessActions.PeopleLink, PersonLinkRefusal.NotAllowed, cancellationToken).ConfigureAwait(false);
            request.Withdraw(actor, reason, Now());
        }, cancellationToken);

    /// <summary>One step of an end request; approving it marks the link ended in the same transaction (DL-118).</summary>
    private async Task<PersonLinkEndView> DecideEndAsync(
        Guid endRequestId, string step, string action, Func<PersonLinkEndRequest, PersonLinkRequest, string, Task> decide, CancellationToken cancellationToken)
    {
        var actor = Actor();
        var row = await db.PersonLinkEndRequests.SingleOrDefaultAsync(r => r.Id == endRequestId, cancellationToken).ConfigureAwait(false) ?? throw new PersonLinkNotFoundException();
        var linkRow = await db.PersonLinkRequests.SingleOrDefaultAsync(r => r.Id == row.LinkId, cancellationToken).ConfigureAwait(false) ?? throw new PersonLinkNotFoundException();
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        PersonLinkEndRequest request;
        PersonLinkRequest link;
        try
        {
            request = RestoreEnd(row);
            link = Restore(linkRow);
            await decide(request, link, actor).ConfigureAwait(false);
        }
        catch (PersonLinkRefusedException refusal)
        {
            await RefuseAsync(tx, row.PersonId, step, refusal, endRequestId, cancellationToken, "endRequestId").ConfigureAwait(false);
            throw;
        }

        row.State = request.State.ToString();
        row.Checker = request.Checker;
        row.DecisionReason = request.DecisionReason;
        row.DecidedAtUtc = request.DecidedAtUtc;

        // The end request first, then the link: the database ends a link only by its own approved end request (DL-118 i).
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        if (link.EndRequestId is { } ended && linkRow.EndRequestId is null)
        {
            linkRow.EndRequestId = ended;
            linkRow.EndedAtUtc = link.EndedAtUtc;
            await SaveAsync(cancellationToken).ConfigureAwait(false);
        }

        await audit.AppendAsync(tx.GetDbTransaction(), EndEvent(action, request, request.DecisionReason, link.EndedAtUtc), cancellationToken).ConfigureAwait(false);
        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        return EndView(request);
    }

    /// <summary>Neither the person nor the sign-in id may already be linked by a link in force (the database also refuses it).</summary>
    private async Task RequireFreeAsync(PersonLinkRequest request, CancellationToken cancellationToken)
    {
        var linked = await db.PersonLinkRequests.AsNoTracking()
            .Where(r => r.State == ApprovedState && r.EndedAtUtc == null && (r.PersonId == request.PersonId || r.SignInId == request.SignInId))
            .Select(r => new { r.PersonId, r.SignInId })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        if (linked.Any(l => l.PersonId == request.PersonId))
        {
            throw new PersonLinkRefusedException(PersonLinkRefusal.PersonAlreadyLinked);
        }

        if (linked.Count > 0)
        {
            throw new PersonLinkRefusedException(PersonLinkRefusal.SignInAlreadyLinked);
        }
    }

    private static PersonLinkRequest Restore(PersonLinkRequestRow row) => PersonLinkRequest.Restore(
        row.Id, row.PersonId, row.SignInId, row.Maker, row.Reason, row.ProposedAtUtc,
        row.State switch
        {
            nameof(SecondPersonState.Proposed) => SecondPersonState.Proposed,
            nameof(SecondPersonState.Approved) => SecondPersonState.Approved,
            nameof(SecondPersonState.Rejected) => SecondPersonState.Rejected,
            nameof(SecondPersonState.Withdrawn) => SecondPersonState.Withdrawn,
            _ => 0,
        },
        row.Checker, row.DecisionReason, row.DecidedAtUtc, row.EndRequestId, row.EndedAtUtc, row.EvidenceNote);

    private static PersonLinkEndRequest RestoreEnd(PersonLinkEndRequestRow row) => PersonLinkEndRequest.Restore(
        row.Id, row.LinkId, row.PersonId, row.SignInId, row.Maker, row.Reason, row.ProposedAtUtc,
        row.State switch
        {
            nameof(SecondPersonState.Proposed) => SecondPersonState.Proposed,
            nameof(SecondPersonState.Approved) => SecondPersonState.Approved,
            nameof(SecondPersonState.Rejected) => SecondPersonState.Rejected,
            nameof(SecondPersonState.Withdrawn) => SecondPersonState.Withdrawn,
            _ => 0,
        },
        row.Checker, row.DecisionReason, row.DecidedAtUtc);

    /// <summary>
    /// DL-120 d and h: the actor's sign-in id must never have been linked, by an approved link in force or ended, to the HR person the step is
    /// about, so a person's former sign-in id can't link, approve, read or end their own record. When a maker is named, the actor and the
    /// maker must not have been linked to one same HR person either: the two people of a decision are two people. DL-120 i: when the sign-in
    /// id being linked or ended is named, neither the actor nor the maker may have been linked to one same HR person as it, so nobody links
    /// or decides about their own other sign-in id. A sign-in id that was never linked is not known to be anyone (R-046).
    /// </summary>
    private async Task RequireNotSamePersonAsync(string actor, Guid personId, CancellationToken cancellationToken, string? maker = null, string? signInId = null)
    {
        var approved = db.PersonLinkRequests.AsNoTracking().Where(l => l.State == ApprovedState);
        if (await approved.AnyAsync(l => l.SignInId == actor && l.PersonId == personId, cancellationToken).ConfigureAwait(false)
            || (maker is not null && await SharePersonAsync(approved, actor, maker, cancellationToken).ConfigureAwait(false))
            || (signInId is not null && await SharePersonAsync(approved, actor, signInId, cancellationToken).ConfigureAwait(false))
            || (signInId is not null && maker is not null && await SharePersonAsync(approved, maker, signInId, cancellationToken).ConfigureAwait(false)))
        {
            throw new PersonLinkRefusedException(PersonLinkRefusal.SamePerson);
        }
    }

    /// <summary>Whether two sign-in ids were ever linked, by an approved link in force or ended, to one same HR person.</summary>
    private static Task<bool> SharePersonAsync(IQueryable<PersonLinkRequestRow> approved, string first, string second, CancellationToken cancellationToken) =>
        approved.AnyAsync(l => l.SignInId == first && approved.Any(m => m.SignInId == second && m.PersonId == l.PersonId), cancellationToken);

    private async Task RequireAsync(string person, string action, PersonLinkRefusal refusal, CancellationToken cancellationToken)
    {
        if (!await permissions.CanAsync(person, action, cancellationToken).ConfigureAwait(false))
        {
            throw new PersonLinkRefusedException(refusal);
        }
    }

    private string Actor() =>
        actorAccessor.CurrentActor is { Length: > 0 } actor ? actor : throw new PersonLinkRefusedException(PersonLinkRefusal.NotAllowed);

    private DateTimeOffset Now() => UtcMicrosecondConverter.TruncateToMicroseconds(clock.GetUtcNow());

    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException || databaseProvider.IsUniqueViolation(ex) || databaseProvider.IsConcurrencyFailure(ex))
        {
            throw new PersonLinkConflictException("The person, the sign-in id or the request was changed by someone else; reload and try again.", ex);
        }
    }

    private async Task RefuseAsync(
        IDbContextTransaction tx, Guid? personId, string step, PersonLinkRefusedException refusal, Guid? requestId, CancellationToken cancellationToken, string idField = "requestId")
    {
        db.ChangeTracker.Clear();
        List<AuditPayloadField> payload = [Field("step", step), Field("refusal", (refusal.Refusal ?? PersonLinkRefusal.InvalidRecord).ToString())];
        if (requestId is { } id)
        {
            payload.Add(Field(idField, id.ToString()));
        }

        await audit.AppendAsync(tx.GetDbTransaction(), new AuditEventRecord
        {
            Action = PersonLinkAuditActions.Refused,
            TargetType = personId is null ? PersonLinkAuditActions.RequestTarget : PersonAuditActions.Target,
            TargetId = personId?.ToString() ?? requestId?.ToString(),
            Outcome = AuditOutcome.Denied,
            OccurredAtUtc = Now(),
            CorrelationId = Activity.Current?.TraceId.ToHexString() ?? Guid.NewGuid().ToString("N"),
            Payload = [.. payload],
        }, cancellationToken).ConfigureAwait(false);
        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private AuditEventRecord Event(string action, PersonLinkRequest request, string? reason) => new()
    {
        Action = action,
        TargetType = PersonAuditActions.Target,
        TargetId = request.PersonId.ToString(),
        Outcome = AuditOutcome.Succeeded,
        OccurredAtUtc = Now(),
        CorrelationId = Activity.Current?.TraceId.ToHexString() ?? Guid.NewGuid().ToString("N"),
        Reason = reason,
        Payload =
        [
            Field("requestId", request.Id.ToString()),
            Field("signInId", request.SignInId),
            Field("maker", request.Maker),
            Field("state", request.State.ToString()),

            // DL-120 c: the note's hash, never its text; the integrity check compares it with the stored note.
            .. request.EvidenceNote is { } note ? [Field("evidenceHash", PersonLinkEvidence.Hash(note))] : Array.Empty<AuditPayloadField>(),
        ],
    };

    private AuditEventRecord EndEvent(string action, PersonLinkEndRequest request, string? reason, DateTimeOffset? endedAtUtc = null) => new()
    {
        Action = action,
        TargetType = PersonAuditActions.Target,
        TargetId = request.PersonId.ToString(),
        Outcome = AuditOutcome.Succeeded,
        OccurredAtUtc = Now(),
        CorrelationId = Activity.Current?.TraceId.ToHexString() ?? Guid.NewGuid().ToString("N"),
        Reason = reason,
        Payload =
        [
            Field("endRequestId", request.Id.ToString()),
            Field("linkId", request.LinkId.ToString()),
            Field("signInId", request.SignInId),
            Field("maker", request.Maker),
            Field("state", request.State.ToString()),
            Field("endedAtUtc", endedAtUtc is { } at ? at.ToString("O", System.Globalization.CultureInfo.InvariantCulture) : "none"),
        ],
    };

    private static AuditPayloadField Field(string name, string value) => new(name, value, AuditFieldClass.Plain);

    private static PersonLinkView View(PersonLinkRequest r) => new(
        r.Id, r.PersonId, r.SignInId, r.Maker, r.Reason, r.ProposedAtUtc, r.State.ToString(), r.Checker, r.DecisionReason, r.DecidedAtUtc, r.EndRequestId, r.EndedAtUtc, r.EvidenceNote is not null);

    private static PersonLinkEndView EndView(PersonLinkEndRequest r) => new(
        r.Id, r.LinkId, r.PersonId, r.SignInId, r.Maker, r.Reason, r.ProposedAtUtc, r.State.ToString(), r.Checker, r.DecisionReason, r.DecidedAtUtc);
}

/// <summary>
/// Reads links. <see cref="FindPersonAsync"/> and the lookups for access read approved links in force (DL-116, DL-118: an ended link
/// links nothing; a link whose person was anonymised is never answered; a damaged store answers nothing rather than guess). The
/// same-person lookups <see cref="PeopleOfSignInAsync"/> and <see cref="SignInIdsOfPersonAsync"/> instead read every approved link, in
/// force or ended, anonymised or not (DL-122), because they can only exclude people, never grant.
/// </summary>
public sealed class PersonLinks(IdentityDbContext db) : IPersonLinks
{
    private const string ApprovedState = nameof(SecondPersonState.Approved);

    public async Task<Guid?> FindPersonAsync(string signInId, CancellationToken cancellationToken)
    {
        if (!SignInIds.IsSignInId(signInId))
        {
            return null;
        }

        var found = await Linked().Where(l => l.SignInId == signInId).Select(l => l.PersonId).Take(2).ToListAsync(cancellationToken).ConfigureAwait(false);
        return found.Count == 1 ? found[0] : null;
    }

    public async Task<string?> FindSignInAsync(Guid personId, CancellationToken cancellationToken)
    {
        var found = await Linked().Where(l => l.PersonId == personId).Select(l => l.SignInId).Take(2).ToListAsync(cancellationToken).ConfigureAwait(false);
        return found.Count == 1 && SignInIds.IsSignInId(found[0]) ? found[0] : null;
    }

    public async Task<IReadOnlyList<PersonLinkWindow>> LinkHistoryAsync(Guid personId, CancellationToken cancellationToken)
    {
        var found = await Approved().Where(l => l.PersonId == personId && l.DecidedAtUtc != null)
            .OrderByDescending(l => l.DecidedAtUtc).ThenByDescending(l => l.Id)
            .Select(l => new { l.SignInId, From = l.DecidedAtUtc!.Value, To = l.EndedAtUtc })
            .Take(20).ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. found.Where(l => SignInIds.IsSignInId(l.SignInId)).Select(l => new PersonLinkWindow(l.SignInId, l.From, l.To))];
    }

    public async Task<Guid?> FindLinkIdAsync(string signInId, CancellationToken cancellationToken)
    {
        if (!SignInIds.IsSignInId(signInId))
        {
            return null;
        }

        var found = await Linked().Where(l => l.SignInId == signInId).Select(l => l.Id).Take(2).ToListAsync(cancellationToken).ConfigureAwait(false);
        return found.Count == 1 ? found[0] : null;
    }

    public async Task<IReadOnlyList<EndedPersonLink>> EndedLinksAsync(string signInId, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken)
    {
        if (!SignInIds.IsSignInId(signInId))
        {
            return [];
        }

        // In force at some time in [fromUtc, toUtc]: approved by its end and ended after its start. Filtered in the query, so an account
        // made long ago is judged against its own links however many came later (DL-119 h).
        var found = await db.PersonLinkRequests.AsNoTracking()
            .Where(l => l.SignInId == signInId && l.State == ApprovedState && l.DecidedAtUtc != null && l.EndedAtUtc != null
                && l.DecidedAtUtc <= toUtc && l.EndedAtUtc > fromUtc)
            .OrderBy(l => l.DecidedAtUtc).ThenBy(l => l.Id)
            .Select(l => new { l.Id, From = l.DecidedAtUtc!.Value, To = l.EndedAtUtc!.Value })
            .Take(IPersonLinks.EndedLinksLimit + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. found.Select(l => new EndedPersonLink(l.Id, l.From, l.To))];
    }

    public async Task<IReadOnlyList<string>> EndedSignInIdsAsync(Guid personId, CancellationToken cancellationToken) =>
        await db.PersonLinkRequests.AsNoTracking()
            .Where(l => l.PersonId == personId && l.State == ApprovedState && l.DecidedAtUtc != null && l.EndedAtUtc != null)
            .Select(l => l.SignInId).Distinct().OrderBy(s => s)
            .Take(IPersonLinks.EndedLinksLimit + 1).ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task<Guid?> LinkPersonAsync(Guid linkId, CancellationToken cancellationToken) =>
        await db.PersonLinkRequests.AsNoTracking()
            .Where(l => l.Id == linkId && l.State == ApprovedState)
            .Select(l => (Guid?)l.PersonId)
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);

    public async Task<Guid?> FindLinkOfPersonAsync(Guid personId, CancellationToken cancellationToken)
    {
        var found = await db.PersonLinkRequests.AsNoTracking()
            .Where(l => l.PersonId == personId && l.State == ApprovedState && l.EndedAtUtc == null)
            .Select(l => l.Id).Take(2).ToListAsync(cancellationToken).ConfigureAwait(false);
        return found.Count switch
        {
            0 => null,
            1 => found[0],
            _ => Guid.Empty,
        };
    }

    public async Task<IReadOnlyList<Guid>> PeopleOfSignInAsync(string signInId, CancellationToken cancellationToken) =>
        string.IsNullOrEmpty(signInId)
            ? []
            : await db.PersonLinkRequests.AsNoTracking()
                .Where(l => l.SignInId == signInId && l.State == ApprovedState)
                .Select(l => l.PersonId).Distinct().OrderBy(p => p)
                .Take(IPersonLinks.EndedLinksLimit + 1).ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task<IReadOnlyList<string>> SignInIdsOfPersonAsync(Guid personId, CancellationToken cancellationToken) =>
        personId == Guid.Empty
            ? []
            : await db.PersonLinkRequests.AsNoTracking()
                .Where(l => l.PersonId == personId && l.State == ApprovedState)
                .Select(l => l.SignInId).Distinct().OrderBy(s => s)
                .Take(IPersonLinks.EndedLinksLimit + 1).ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task<bool> HasEndedAsync(Guid linkId, CancellationToken cancellationToken) =>
        !await db.PersonLinkRequests.AsNoTracking()
            .AnyAsync(l => l.Id == linkId && l.State == ApprovedState && l.EndedAtUtc == null, cancellationToken).ConfigureAwait(false);

    public async Task<DateTimeOffset?> LastEndedAsync(string signInId, CancellationToken cancellationToken)
    {
        if (!SignInIds.IsSignInId(signInId))
        {
            return null;
        }

        return await db.PersonLinkRequests.AsNoTracking()
            .Where(l => l.SignInId == signInId && l.State == ApprovedState && l.EndedAtUtc != null)
            .MaxAsync(l => l.EndedAtUtc, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Approved links in force.</summary>
    private IQueryable<PersonLinkRequestRow> Linked() => Approved().Where(l => l.EndedAtUtc == null);

    /// <summary>Approved links, in force or ended, of people not anonymised.</summary>
    private IQueryable<PersonLinkRequestRow> Approved() =>
        from link in db.PersonLinkRequests.AsNoTracking()
        join person in db.People.AsNoTracking() on link.PersonId equals person.Id
        where link.State == ApprovedState && person.AnonymisedByRequestId == null
        select link;
}
