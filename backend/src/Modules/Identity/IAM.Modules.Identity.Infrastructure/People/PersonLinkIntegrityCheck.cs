using IAM.BuildingBlocks.Abstractions.SecondPerson;
using IAM.Modules.Audit.Contracts;
using IAM.Modules.Identity.Contracts;
using IAM.Modules.Identity.Domain.People;
using IAM.Modules.Identity.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace IAM.Modules.Identity.Infrastructure.People;

/// <summary>
/// The DL-120 check, after the R-037 pattern (DL-093): reads the link with the identity login and the person's audit trail with the audit
/// login, and trusts the link only when it is approved and in force and the trail holds exactly one intact <c>Succeeded</c> proposal by
/// its maker and exactly one intact approval by its checker, each naming the same request, sign-in id and maker (and, when recorded, the
/// same evidence note), with nothing in the trail rejecting, withdrawing or ending it. A forged link then has to change two stores
/// through two logins. Nothing is recorded here: the caller blocks or refuses, and says why.
/// </summary>
public sealed class PersonLinkIntegrityCheck(IdentityDbContext db, IAuditTrail trail) : IPersonLinkIntegrity
{
    /// <summary>The most audit events one person may have before their links are no longer trusted (fails closed; see R-046).</summary>
    public const int MaxAuditEvents = 5_000;

    private const string Succeeded = "Succeeded";

    private static readonly HashSet<string> LinkActions = new(PersonLinkAuditActions.All, StringComparer.Ordinal);

    public async Task<string?> ProblemAsync(Guid linkId, CancellationToken cancellationToken)
    {
        if (linkId == Guid.Empty)
        {
            return "NotFound";
        }

        var row = await db.PersonLinkRequests.AsNoTracking().SingleOrDefaultAsync(r => r.Id == linkId, cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            return "NotFound";
        }

        IReadOnlyList<AuditTrailEntry> entries;
        try
        {
            entries = await trail.ForTargetAsync(PersonAuditActions.Target, row.PersonId.ToString(), MaxAuditEvents, cancellationToken).ConfigureAwait(false);
        }
        catch (AuditTrailTooLongException)
        {
            return "AuditTooLong";
        }

        return Compare(row, entries);
    }

    /// <summary>Null when the link row is in force and agrees with the trail, else a problem code.</summary>
    public static string? Compare(PersonLinkRequestRow row, IReadOnlyList<AuditTrailEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(entries);
        if (row.State != nameof(SecondPersonState.Approved) || row.Checker is null || row.DecidedAtUtc is null)
        {
            return "NotApproved";
        }

        if (row.EndedAtUtc is not null || row.EndRequestId is not null)
        {
            return "Ended";
        }

        var linkRecords = entries.Where(e => LinkActions.Contains(e.Action)).ToList();
        if (linkRecords.Exists(e => !e.Intact))
        {
            return "AuditChanged";
        }

        var id = row.Id.ToString();
        var proposed = Naming(linkRecords, PersonLinkAuditActions.Proposed, "requestId", id);
        var approved = Naming(linkRecords, PersonLinkAuditActions.Approved, "requestId", id);
        if (proposed.Count == 0 || approved.Count == 0)
        {
            return "AuditMissing";
        }

        if (proposed.Count > 1 || approved.Count > 1)
        {
            return "AuditDuplicate";
        }

        if (!Agrees(proposed[0], row, nameof(SecondPersonState.Proposed), row.Maker) || !Agrees(approved[0], row, nameof(SecondPersonState.Approved), row.Checker)
            || string.Equals(row.Checker, row.Maker, StringComparison.Ordinal))
        {
            return "AuditMismatch";
        }

        // DL-120 c: a link proposed with evidence carries its hash in the proposal record; the row's note must be the one recorded.
        if (proposed[0].Payload.TryGetValue("evidenceHash", out var evidenceHash)
            ? row.EvidenceNote is null || !string.Equals(evidenceHash, PersonLinkEvidence.Hash(row.EvidenceNote), StringComparison.Ordinal)
            : row.EvidenceNote is not null)
        {
            return "EvidenceMismatch";
        }

        // The trail says the request was turned down, or the link was ended: a row that still says otherwise was changed.
        if (Naming(linkRecords, PersonLinkAuditActions.Rejected, "requestId", id).Count > 0
            || Naming(linkRecords, PersonLinkAuditActions.Withdrawn, "requestId", id).Count > 0
            || Naming(linkRecords, PersonLinkAuditActions.Ended, "linkId", id).Count > 0)
        {
            return "AuditConflict";
        }

        return null;
    }

    private static List<AuditTrailEntry> Naming(List<AuditTrailEntry> records, string action, string field, string id) =>
        records.FindAll(e => e.Action == action && e.Outcome == Succeeded
            && e.Payload.TryGetValue(field, out var value) && string.Equals(value, id, StringComparison.Ordinal));

    private static bool Agrees(AuditTrailEntry record, PersonLinkRequestRow row, string state, string? actor) =>
        string.Equals(record.ActorId, actor, StringComparison.Ordinal)
        && record.Payload.TryGetValue("signInId", out var signIn) && string.Equals(signIn, row.SignInId, StringComparison.Ordinal)
        && record.Payload.TryGetValue("maker", out var maker) && string.Equals(maker, row.Maker, StringComparison.Ordinal)
        && record.Payload.TryGetValue("state", out var recorded) && string.Equals(recorded, state, StringComparison.Ordinal);
}
