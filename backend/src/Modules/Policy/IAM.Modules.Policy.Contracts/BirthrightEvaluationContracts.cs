namespace IAM.Modules.Policy.Contracts;

/// <summary>One current person attribute value (DL-113: only values Identity marked current are passed). Never logged.</summary>
public sealed record JoinerFact(Guid AttributeId, string? Value, DateTimeOffset SynchronizedAtUtc)
{
    public override string ToString() => $"{nameof(JoinerFact)} {AttributeId:D}";
}

/// <summary>How a proposed joiner grant is classified (IAM-FR-001B, FR-BR-101).</summary>
public static class BirthrightClassifications
{
    /// <summary>A published, effective policy covers the person and entitlement, and every preventive check passed (FR-BR-102).</summary>
    public const string BirthrightAuto = "BIRTHRIGHT_AUTO";

    /// <summary>Discretionary access through a normal request (FR-BR-103). Not produced for joiners yet.</summary>
    public const string RequestApproval = "REQUEST_APPROVAL";

    /// <summary>Eligible, but two grants break an active SoD rule: only an approved exception could allow it (FR-GOV-102).</summary>
    public const string ExceptionApproval = "EXCEPTION_APPROVAL";

    /// <summary>A preventive check failed or couldn't be settled (IAM-FR-001E): held for remediation, never granted.</summary>
    public const string Blocked = "BLOCKED";

    /// <summary>The person doesn't meet the policy's condition: nothing to grant under it.</summary>
    public const string NotEligible = "NOT_ELIGIBLE";

    public static IReadOnlyList<string> All { get; } = [BirthrightAuto, RequestApproval, ExceptionApproval, Blocked, NotEligible];
}

/// <summary>Why a grant isn't BIRTHRIGHT_AUTO. Codes only, never values.</summary>
public static class BirthrightReasons
{
    public const string MissingOrStaleData = "MissingOrStaleData";
    public const string ConditionNotMet = "ConditionNotMet";
    public const string PolicyHeld = "PolicyHeld";
    public const string EvaluationHeld = "EvaluationHeld";
    public const string EntitlementUnavailable = "EntitlementUnavailable";
    public const string EntitlementChanged = "EntitlementChanged";
    public const string EntitlementPrivileged = "EntitlementPrivileged";
    public const string EntitlementHighRisk = "EntitlementHighRisk";
    public const string SodConflict = "SodConflict";

    public static IReadOnlyList<string> All { get; } =
        [MissingOrStaleData, ConditionNotMet, PolicyHeld, EvaluationHeld, EntitlementUnavailable, EntitlementChanged, EntitlementPrivileged, EntitlementHighRisk, SodConflict];
}

/// <summary>
/// One proposed grant (or, for a held policy, the policy as a whole with no entitlement) and how it was classified, with the evidence
/// IAM-FR-001G asks for: the policy version and hashes, the entitlement version, the SoD rule that applied, and the rules engine's
/// evidence of which attributes (by id, version and hash) were checked and whether each was present and fresh. Never a value.
/// </summary>
public sealed record BirthrightGrantDecision(
    Guid PolicyId,
    string PolicyKey,
    Guid PolicyVersionId,
    int PolicyVersionNumber,
    string PolicyContentHash,
    string PolicyCompiledHash,
    Guid? EntitlementId,
    int? EntitlementVersion,
    string? EntitlementContentHash,
    string Classification,
    string? Reason,
    Guid? SodRuleId,
    string? SodRuleContentHash,
    string EvidenceJson)
{
    public override string ToString() => $"{nameof(BirthrightGrantDecision)} {PolicyKey} {EntitlementId:D} {Classification}";
}

/// <summary>
/// Classifies a joiner's birthright grants (DL-114, ADR-0030 part 3). It decides nothing and grants nothing: Lifecycle records the
/// result as the joiner's plan, and provisioning (slice 10.4) checks everything again before acting. Fails closed: a held policy,
/// missing or stale data, an entitlement that changed, or an SoD conflict is never BIRTHRIGHT_AUTO.
/// </summary>
public interface IBirthrightEvaluator
{
    Task<IReadOnlyList<BirthrightGrantDecision>> EvaluateJoinerAsync(IReadOnlyList<JoinerFact> facts, DateTimeOffset asOfUtc, CancellationToken cancellationToken);
}
