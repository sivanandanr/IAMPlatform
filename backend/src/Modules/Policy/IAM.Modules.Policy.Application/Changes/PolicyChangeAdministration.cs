using IAM.Modules.Policy.Application.Matrix;
using IAM.Modules.Policy.Domain.Changes;

namespace IAM.Modules.Policy.Application.Changes;

/// <summary>One birthright policy version. <c>Document</c> is the canonical stored JSON; <c>ConcurrencyVersion</c> is sent back when editing.</summary>
public sealed record BirthrightVersionView(
    Guid VersionId,
    int VersionNumber,
    string State,
    string Document,
    string ContentHash,
    string CompiledHash,
    string EditedBy,
    long ConcurrencyVersion);

/// <summary>A birthright policy: its active and draft versions, and the last retired one if nothing is active.</summary>
public sealed record BirthrightPolicyView(Guid Id, string Key, BirthrightVersionView? Active, BirthrightVersionView? Draft, BirthrightVersionView? Retired, long ConcurrencyVersion);

public sealed record BirthrightPolicySummary(Guid Id, string Key, int? ActiveVersion, int? DraftVersion, bool Retired);

public sealed record BirthrightChangeRequestView(
    Guid Id, Guid PolicyId, string Kind, int VersionNumber, string ContentHash, string CompiledHash, string Maker, string Reason,
    DateTimeOffset ProposedAtUtc, string State, string? Checker, string? DecisionReason, DateTimeOffset? DecidedAtUtc);

/// <summary>A request with the version it names, if that version is still the one it names.</summary>
public sealed record BirthrightChangeReview(BirthrightChangeRequestView Request, BirthrightVersionView? Version);

/// <summary>
/// Birthright policy administration (DL-112). Every write checks the caller's permission and is audited in the same transaction,
/// refusals included. A draft is compiled and its grants checked on every save, proposal and approval; a second person who
/// neither proposed nor wrote it publishes or retires it.
/// </summary>
public interface IBirthrightPolicyAdministration
{
    /// <summary>The most policies one list returns.</summary>
    const int MaxListed = 500;

    Task<IReadOnlyList<BirthrightPolicySummary>> ListAsync(CancellationToken cancellationToken);

    Task<BirthrightPolicyView?> FindAsync(Guid policyId, CancellationToken cancellationToken);

    Task<BirthrightPolicyView> CreateAsync(string key, string document, CancellationToken cancellationToken);

    Task<BirthrightPolicyView> SetDraftAsync(Guid policyId, long? expectedConcurrencyVersion, string document, CancellationToken cancellationToken);

    Task<BirthrightChangeRequestView> ProposeAsync(Guid policyId, string reason, CancellationToken cancellationToken);

    Task<BirthrightChangeRequestView> ProposeRetirementAsync(Guid policyId, string reason, CancellationToken cancellationToken);

    Task<BirthrightChangeReview?> ReviewAsync(Guid requestId, CancellationToken cancellationToken);

    Task<BirthrightChangeRequestView> ApproveAsync(Guid requestId, string reviewedContentHash, string? reason, CancellationToken cancellationToken);

    Task<BirthrightChangeRequestView> RejectAsync(Guid requestId, string reason, CancellationToken cancellationToken);

    Task<BirthrightChangeRequestView> WithdrawAsync(Guid requestId, string? reason, CancellationToken cancellationToken);
}

/// <summary>How many proposed grants a draft would give each classification and reason (DL-114). Counts only.</summary>
public sealed record BirthrightPreviewCount(string Classification, string? Reason, int Count);

/// <summary>A draft's preview: the people it was run against (capped), whether the cap was reached, and the counts.</summary>
public sealed record BirthrightPreviewView(Guid PolicyId, int VersionNumber, string ContentHash, int People, bool Capped, IReadOnlyList<BirthrightPreviewCount> Counts);

/// <summary>Previews a birthright draft against recorded people before it is approved (DL-114, IAM-FR-001G).</summary>
public interface IBirthrightPreview
{
    Task<BirthrightPreviewView> PreviewAsync(Guid policyId, CancellationToken cancellationToken);
}

public sealed record SodRuleView(Guid Id, string Key, string Name, Guid FirstEntitlementId, Guid SecondEntitlementId, string ContentHash, string State);

public sealed record SodChangeRequestView(
    Guid Id, string Kind, Guid RuleId, string Key, string Name, Guid FirstEntitlementId, Guid SecondEntitlementId, string ContentHash,
    string Maker, string Reason, DateTimeOffset ProposedAtUtc, string State, string? Checker, string? DecisionReason, DateTimeOffset? DecidedAtUtc);

/// <summary>
/// An approved SoD change, with the active birthright policies whose grants the new rule now makes conflict: the rule wins, and
/// the joiner impact plan blocks those grants until a policy is changed (DL-112).
/// </summary>
public sealed record SodApprovalView(SodChangeRequestView Request, IReadOnlyList<string> AffectedPolicyKeys);

/// <summary>SoD rule administration (DL-112): rules are created and retired only through a request a second person approves.</summary>
public interface ISodRuleAdministration
{
    /// <summary>The most rules one list returns.</summary>
    const int MaxListed = 1000;

    Task<IReadOnlyList<SodRuleView>> ListAsync(CancellationToken cancellationToken);

    Task<SodRuleView?> FindAsync(Guid ruleId, CancellationToken cancellationToken);

    Task<SodChangeRequestView> ProposeCreateAsync(string key, string name, Guid firstEntitlementId, Guid secondEntitlementId, string reason, CancellationToken cancellationToken);

    Task<SodChangeRequestView> ProposeRetirementAsync(Guid ruleId, string reason, CancellationToken cancellationToken);

    Task<SodChangeRequestView?> ReviewAsync(Guid requestId, CancellationToken cancellationToken);

    Task<SodApprovalView> ApproveAsync(Guid requestId, string reviewedContentHash, string? reason, CancellationToken cancellationToken);

    Task<SodChangeRequestView> RejectAsync(Guid requestId, string reason, CancellationToken cancellationToken);

    Task<SodChangeRequestView> WithdrawAsync(Guid requestId, string? reason, CancellationToken cancellationToken);
}

public sealed class PolicyChangeNotFoundException : Exception
{
    public PolicyChangeNotFoundException()
        : base("The policy, rule or request was not found.")
    {
    }

    public PolicyChangeNotFoundException(string message)
        : base(message)
    {
    }

    public PolicyChangeNotFoundException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

public sealed class PolicyChangeConflictException : Exception
{
    public PolicyChangeConflictException()
        : base("Changed by someone else; reload and try again.")
    {
    }

    public PolicyChangeConflictException(string message)
        : base(message)
    {
    }

    public PolicyChangeConflictException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>Maps birthright and SoD failures to the same kinds as the approval matrix's, so the API answers them alike.</summary>
public static class PolicyChangeApi
{
    public static MatrixFailureKind Classify(Exception exception, out string? code, out string? field, out string? rule)
    {
        code = null;
        field = null;
        rule = null;
        switch (exception)
        {
            case PolicyDocumentRejectedException rejected:
                field = rejected.Field;
                rule = rejected.Message;
                return MatrixFailureKind.InvalidField;
            case PolicyChangeConflictException:
                return MatrixFailureKind.Conflict;
            case PolicyChangeNotFoundException:
                return MatrixFailureKind.NotFound;
            case PolicyChangeRefusedException refused:
                code = refused.Refusal?.ToString();
                return refused.Refusal switch
                {
                    PolicyChangeRefusal.NotAllowed or PolicyChangeRefusal.MakerCannotDecide or PolicyChangeRefusal.NotMaker or PolicyChangeRefusal.MakerNoLongerAllowed => MatrixFailureKind.Forbidden,
                    PolicyChangeRefusal.NotProposed or PolicyChangeRefusal.AlreadyPending or PolicyChangeRefusal.NoDraft or PolicyChangeRefusal.DraftChanged
                        or PolicyChangeRefusal.AttributesChanged or PolicyChangeRefusal.EntitlementChanged or PolicyChangeRefusal.NotActive
                        or PolicyChangeRefusal.KeyTaken or PolicyChangeRefusal.PairTaken => MatrixFailureKind.WrongState,
                    PolicyChangeRefusal.InvalidRecord or null => MatrixFailureKind.Unavailable,
                    _ => MatrixFailureKind.Invalid,
                };
            default:
                return MatrixFailureKind.None;
        }
    }
}
