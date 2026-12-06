namespace IAM.Modules.Workflow.Contracts;

/// <summary>How an approval's stored log compares with the audit store (DL-093, R-037).</summary>
public enum ApprovalIntegrityStatus
{
    /// <summary>The log replays and every action has exactly one matching, intact audit record.</summary>
    Verified = 1,

    /// <summary>No such approval.</summary>
    NotFound = 2,

    /// <summary>The stored log, history or summary doesn't replay.</summary>
    Damaged = 3,

    /// <summary>The log replays, but the audit store doesn't agree with it.</summary>
    Mismatch = 4,

    /// <summary>The approval kept changing while it was checked; check again later.</summary>
    Changing = 5,

    /// <summary>
    /// The log and the audit agree, but someone who acted on the approval is now linked to the same HR person as its requester, the
    /// person getting access or its policy maker, or there are too many links to judge (DL-122). Nothing acts on it.
    /// </summary>
    SamePerson = 6,
}

/// <summary>One stage of the route an approval was bound to, as replayed (DL-096). Enum-like fields carry their stable names.</summary>
public sealed record ApprovedStage(
    Guid StageId,
    int Sequence,
    string Kind,
    string Source,
    string? WorkgroupKey,
    Guid? ApplicationId,
    Guid? RoleTypeId,
    Guid? EntitlementId,
    string Quorum,
    int? MinimumApprovals,
    bool Mandatory,
    bool Independent,
    int DeadlineHours,
    string OnTimeout);

/// <summary>
/// The account name an Action level stood behind when it was completed (DL-099): the request's name assignment (null for the
/// naming rule's proposal) and the name's SHA-256. Ids and a hash only.
/// </summary>
public sealed record RecordedAccountName(Guid StageId, Guid? AssignmentId, string NameHash);

/// <summary>The matrix evidence and route an approval was bound to, as replayed (DL-096).</summary>
public sealed record ApprovedRoute(Guid MatrixVersionId, string MatrixContentHash, Guid MatchedRuleId, string PolicyMaker, IReadOnlyList<ApprovedStage> Stages);

/// <summary>
/// The outcome of checking one approval (DL-093). <see cref="Problem"/> is a code, never data. The people, the
/// authorisation and <see cref="ActionsOpen"/> (an Action level that isn't finished yet, so provisioning must wait) are the
/// replayed ones, and only meaningful when <see cref="Status"/> is <see cref="ApprovalIntegrityStatus.Verified"/>.
/// <see cref="AccountName"/> is the account name the last completed Action level recorded (DL-099), if any.
/// </summary>
public sealed record ApprovalIntegrityReport(
    Guid InstanceId,
    ApprovalIntegrityStatus Status,
    string? Problem,
    Guid RequestItemId,
    string? Requester,
    string? Beneficiary,
    bool ProvisioningAuthorized,
    bool ActionsOpen,
    int Actions,
    ApprovedRoute? Route = null,
    RecordedAccountName? AccountName = null)
{
    public static ApprovalIntegrityReport Failed(Guid instanceId, ApprovalIntegrityStatus status, string problem) =>
        new(instanceId, status, problem, Guid.Empty, null, null, ProvisioningAuthorized: false, ActionsOpen: false, Actions: 0);

    /// <summary>The id and status only: logging this object must not expose a person.</summary>
    public override string ToString() => $"{nameof(ApprovalIntegrityReport)} {InstanceId} {Status} {Problem}";
}

/// <summary>
/// Checks an approval's stored action log against the audit store before anything acts on its authorisation (R-037 release
/// gate, DL-075, DL-093). Read-only: it changes and records nothing, and the caller decides what a failure means.
/// </summary>
public interface IApprovalIntegrity
{
    Task<ApprovalIntegrityReport> CheckAsync(Guid instanceId, CancellationToken cancellationToken);
}
