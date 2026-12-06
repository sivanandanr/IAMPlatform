using IAM.BuildingBlocks.Abstractions.SecondPerson;
using IAM.Modules.Audit.Contracts;
using IAM.Modules.Identity.Contracts;
using IAM.Modules.Identity.Domain.People;
using IAM.Modules.Identity.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace IAM.Modules.Identity.Infrastructure.People;

/// <summary>
/// The DL-120 check, after the R-037 pattern (DL-093): reads the link with the identity login and the person's audit trail with the audit
/// login, and trusts the link only when it is approved and in force and the trail holds exactly one intact <c>Succeeded</c> proposal by
/// its maker and exactly one intact approval by its checker, each naming the same request, sign-in id and maker (and, when recorded, the
/// same evidence note), with the proposal before the approval and nothing in the trail rejecting, withdrawing or ending it.
/// <para>
/// What it catches: a link row written or changed by SQL alone, with no matching records. What it does not (DL-120 h, R-046): every module
/// login may insert audit rows, and the row hash is unkeyed, so someone holding the Identity login can insert a link row and a matching
/// proposal and approval record and the link passes. That waits on a keyed integrity proof (P0-013b, as R-033 to R-037).
/// </para>
/// Only this link's own decision records are read (DL-120 h), so other events on the person never count against the limit. Nothing is
/// recorded here: the caller blocks or refuses with the problem code; a code that means records were changed is also logged as a warning.
/// </summary>
public sealed partial class PersonLinkIntegrityCheck(IdentityDbContext db, IAuditTrail trail, ILogger<PersonLinkIntegrityCheck>? logger = null) : IPersonLinkIntegrity
{
    /// <summary>The most decision records one link may have; a real link has at most five (fails closed; see R-046).</summary>
    public const int MaxAuditEvents = 50;

    private const string Succeeded = "Succeeded";

    /// <summary>The decision records the check reads: a proposal, its approval, rejection or withdrawal, and the end.</summary>
    public static IReadOnlyList<string> DecisionActions { get; } =
        [PersonLinkAuditActions.Proposed, PersonLinkAuditActions.Approved, PersonLinkAuditActions.Rejected, PersonLinkAuditActions.Withdrawn, PersonLinkAuditActions.Ended];

    /// <summary>The codes that mean a row or a record was changed, not just that a link is no longer in force.</summary>
    public static IReadOnlySet<string> TamperCodes { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "AuditChanged", "AuditMissing", "AuditDuplicate", "AuditMismatch", "EvidenceMismatch", "AuditConflict",
    };

    private static readonly HashSet<string> LinkActions = new(DecisionActions, StringComparer.Ordinal);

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
            entries = await trail.ForTargetMentioningAsync(
                PersonAuditActions.Target, row.PersonId.ToString(), DecisionActions, row.Id.ToString(), MaxAuditEvents, cancellationToken).ConfigureAwait(false);
        }
        catch (AuditTrailTooLongException)
        {
            // DL-120 i: a flood of decision records naming the link is logged too.
            if (logger is not null)
            {
                LogUntrusted(logger, linkId, "AuditTooLong");
            }

            return "AuditTooLong";
        }

        // DL-120 j: whether the person is anonymised is read from the person, not guessed from the note (a link from before DL-120 has
        // none). The records are still compared, so a changed record is logged even then.
        var anonymised = await db.People.AsNoTracking().AnyAsync(p => p.Id == row.PersonId && p.AnonymisedByRequestId != null, cancellationToken).ConfigureAwait(false);
        var problem = Compare(row, entries, anonymised);
        if (problem is not null && TamperCodes.Contains(problem) && logger is not null)
        {
            // Ids and a code only: never a sign-in id, a value or the note.
            LogUntrusted(logger, linkId, problem);
        }

        return anonymised ? "PersonAnonymised" : problem;
    }

    /// <summary>Null when the link row is in force and agrees with the trail, else a problem code.</summary>
    public static string? Compare(PersonLinkRequestRow row, IReadOnlyList<AuditTrailEntry> entries, bool personAnonymised = false)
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

        // DL-120 i and j: the database allows the erased marker only once the person is anonymised. Then the note can't be checked against
        // its hash, and the rest still is; the marker on a person who isn't anonymised was written by someone else.
        var erased = string.Equals(row.EvidenceNote, PersonLinkEvidence.Erased, StringComparison.Ordinal);
        if (erased && !personAnonymised)
        {
            return "EvidenceMismatch";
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
            || string.Equals(row.Checker, row.Maker, StringComparison.Ordinal) || proposed[0].Seq >= approved[0].Seq)
        {
            return "AuditMismatch";
        }

        // DL-120 c: a link proposed with evidence carries its hash in the proposal record; the row's note must be the one recorded.
        if (!erased && (proposed[0].Payload.TryGetValue("evidenceHash", out var evidenceHash)
            ? row.EvidenceNote is null || !string.Equals(evidenceHash, PersonLinkEvidence.Hash(row.EvidenceNote), StringComparison.Ordinal)
            : row.EvidenceNote is not null))
        {
            return "EvidenceMismatch";
        }

        // The approval record carries the same hash as the proposal, or neither does (DL-120 h).
        proposed[0].Payload.TryGetValue("evidenceHash", out var proposedHash);
        approved[0].Payload.TryGetValue("evidenceHash", out var approvedHash);
        if (!string.Equals(proposedHash, approvedHash, StringComparison.Ordinal))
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

    [LoggerMessage(EventId = 1201, Level = LogLevel.Warning, Message = "Person link {LinkId} does not agree with its audit records: {Problem} (DL-120).")]
    private static partial void LogUntrusted(ILogger logger, Guid linkId, string problem);

    private static List<AuditTrailEntry> Naming(List<AuditTrailEntry> records, string action, string field, string id) =>
        records.FindAll(e => e.Action == action && e.Outcome == Succeeded
            && e.Payload.TryGetValue(field, out var value) && string.Equals(value, id, StringComparison.Ordinal));

    private static bool Agrees(AuditTrailEntry record, PersonLinkRequestRow row, string state, string? actor) =>
        string.Equals(record.ActorId, actor, StringComparison.Ordinal)
        && record.Payload.TryGetValue("signInId", out var signIn) && string.Equals(signIn, row.SignInId, StringComparison.Ordinal)
        && record.Payload.TryGetValue("maker", out var maker) && string.Equals(maker, row.Maker, StringComparison.Ordinal)
        && record.Payload.TryGetValue("state", out var recorded) && string.Equals(recorded, state, StringComparison.Ordinal);
}
