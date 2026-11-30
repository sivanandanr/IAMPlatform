namespace IAM.Modules.Lifecycle.Domain.Plans;

/// <summary>The codes a joiner plan may hold (DL-114): the same as the Policy module's classifications and reasons.</summary>
public static class JoinerPlanRules
{
    public const string Planned = "Planned";

    /// <summary>The person was anonymised before the plan was made: nothing is planned for them (DL-113).</summary>
    public const string PersonAnonymised = "PersonAnonymised";

    public const string BirthrightAuto = "BIRTHRIGHT_AUTO";
    public const string RequestApproval = "REQUEST_APPROVAL";
    public const string ExceptionApproval = "EXCEPTION_APPROVAL";
    public const string Blocked = "BLOCKED";
    public const string NotEligible = "NOT_ELIGIBLE";

    public const string PolicyHeld = "PolicyHeld";
    public const string SodConflict = "SodConflict";

    /// <summary>The most items one plan holds: a deployment has a bounded number of policies and grants.</summary>
    public const int MaxItems = 2000;

    /// <summary>The longest evidence kept per item (the rules engine's evidence without values).</summary>
    public const int MaxEvidenceLength = 32 * 1024;

    public static IReadOnlyList<string> Classifications { get; } = [BirthrightAuto, RequestApproval, ExceptionApproval, Blocked, NotEligible];

    public static IReadOnlyList<string> Reasons { get; } =
        ["MissingOrStaleData", "ConditionNotMet", PolicyHeld, "EvaluationHeld", "EntitlementUnavailable", "EntitlementChanged", "EntitlementPrivileged", "EntitlementHighRisk", SodConflict];

    public static bool IsHash(string? hash) => hash is { Length: 64 } && hash.All(char.IsAsciiHexDigitLower);
}

/// <summary>
/// What a joiner should get and why (DL-114, IAM-FR-001B, FR-BR-101): one plan per recorded joiner event, one item per policy grant (or
/// per held policy), each classified with its evidence. It grants nothing; provisioning (slice 10.4) acts only on BIRTHRIGHT_AUTO items,
/// from their <see cref="JoinerPlanItem.ProvisionFrom"/> date, and checks everything again first. Never changed or deleted.
/// </summary>
public sealed class JoinerPlan
{
    private readonly List<JoinerPlanItem> _items = [];

    private JoinerPlan()
    {
        Source = SourceEventId = CorrelationId = Outcome = string.Empty;
    }

    public Guid Id { get; private set; }

    public Guid HrEventId { get; private set; }

    public Guid PersonId { get; private set; }

    public string Source { get; private set; }

    public string SourceEventId { get; private set; }

    public string CorrelationId { get; private set; }

    /// <summary><see cref="JoinerPlanRules.Planned"/> or <see cref="JoinerPlanRules.PersonAnonymised"/>.</summary>
    public string Outcome { get; private set; }

    public DateOnly StartDate { get; private set; }

    /// <summary>How many days before the start date birthright grants may be provisioned (0 to 30).</summary>
    public int LeadTimeDays { get; private set; }

    public DateTimeOffset PlannedAtUtc { get; private set; }

    public IReadOnlyList<JoinerPlanItem> Items => _items;

    public static JoinerPlan Create(
        Guid id, Guid hrEventId, Guid personId, string source, string sourceEventId, string correlationId, bool anonymised, DateOnly startDate, int leadTimeDays,
        IReadOnlyList<JoinerPlanItemData> items, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (id == Guid.Empty || hrEventId == Guid.Empty || personId == Guid.Empty || !HrEvents.HrEventRules.IsSource(source) || !HrEvents.HrEventRules.IsEventId(sourceEventId)
            || correlationId is not { Length: 32 } || !correlationId.All(char.IsAsciiHexDigitLower) || leadTimeDays is < 0 or > 30 || items.Count > JoinerPlanRules.MaxItems
            || (anonymised && items.Count > 0))
        {
            throw new ArgumentException("A joiner plan needs its event, person, source, correlation id, a lead time of 0 to 30 days, and no items for an anonymised person.");
        }

        var plan = new JoinerPlan
        {
            Id = id,
            HrEventId = hrEventId,
            PersonId = personId,
            Source = source,
            SourceEventId = sourceEventId,
            CorrelationId = correlationId,
            Outcome = anonymised ? JoinerPlanRules.PersonAnonymised : JoinerPlanRules.Planned,
            StartDate = startDate,
            LeadTimeDays = leadTimeDays,
            PlannedAtUtc = now,
        };
        var provisionFrom = startDate.AddDays(-leadTimeDays);
        plan._items.AddRange(items.Select(i => JoinerPlanItem.Create(plan.Id, i, provisionFrom)));
        return plan;
    }

    public override string ToString() => $"{nameof(JoinerPlan)} {Id} ({_items.Count} items)";
}

/// <summary>One classified grant as the Policy module returned it (ids, versions, hashes and codes only).</summary>
public sealed record JoinerPlanItemData(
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
    string Evidence);

/// <summary>One classified grant of a joiner plan (DL-114). Never changed or deleted.</summary>
public sealed class JoinerPlanItem
{
    private JoinerPlanItem()
    {
        PolicyKey = PolicyContentHash = PolicyCompiledHash = Classification = Evidence = string.Empty;
    }

    public Guid Id { get; private set; }

    public Guid PlanId { get; private set; }

    public Guid PolicyId { get; private set; }

    public string PolicyKey { get; private set; }

    public Guid PolicyVersionId { get; private set; }

    public int PolicyVersionNumber { get; private set; }

    public string PolicyContentHash { get; private set; }

    public string PolicyCompiledHash { get; private set; }

    /// <summary>Null only for a held policy, which is planned as a whole.</summary>
    public Guid? EntitlementId { get; private set; }

    public int? EntitlementVersion { get; private set; }

    public string? EntitlementContentHash { get; private set; }

    public string Classification { get; private set; }

    /// <summary>Why it isn't BIRTHRIGHT_AUTO; null exactly when it is.</summary>
    public string? Reason { get; private set; }

    public Guid? SodRuleId { get; private set; }

    public string? SodRuleContentHash { get; private set; }

    /// <summary>The first day a BIRTHRIGHT_AUTO item may be provisioned: the start date less the lead time. Null for every other item.</summary>
    public DateOnly? ProvisionFrom { get; private set; }

    /// <summary>The rules engine's evidence without values (attribute ids, versions, hashes, truth and state).</summary>
    public string Evidence { get; private set; }

    internal static JoinerPlanItem Create(Guid planId, JoinerPlanItemData data, DateOnly provisionFrom)
    {
        ArgumentNullException.ThrowIfNull(data);
        var auto = data.Classification == JoinerPlanRules.BirthrightAuto;
        var held = data.Reason == JoinerPlanRules.PolicyHeld;
        var sod = data.Reason == JoinerPlanRules.SodConflict;
        var valid = data.PolicyId != Guid.Empty && data.PolicyVersionId != Guid.Empty && data.PolicyVersionNumber >= 1 && !string.IsNullOrEmpty(data.PolicyKey) && data.PolicyKey.Length <= 64
            && JoinerPlanRules.IsHash(data.PolicyContentHash) && JoinerPlanRules.IsHash(data.PolicyCompiledHash)
            && JoinerPlanRules.Classifications.Contains(data.Classification, StringComparer.Ordinal)
            && (auto ? data.Reason is null : data.Reason is not null && JoinerPlanRules.Reasons.Contains(data.Reason, StringComparer.Ordinal))
            && (held
                ? data.EntitlementId is null && data.EntitlementVersion is null && data.EntitlementContentHash is null
                : data.EntitlementId is { } e && e != Guid.Empty && data.EntitlementVersion >= 1 && JoinerPlanRules.IsHash(data.EntitlementContentHash))
            && (sod
                ? data.Classification == JoinerPlanRules.ExceptionApproval && data.SodRuleId is { } r && r != Guid.Empty && JoinerPlanRules.IsHash(data.SodRuleContentHash)
                : data.SodRuleId is null && data.SodRuleContentHash is null)
            && data.Evidence is { Length: > 0 and <= JoinerPlanRules.MaxEvidenceLength };
        if (!valid)
        {
            throw new ArgumentException("A plan item needs its policy version and hashes, a known classification, a reason exactly when it isn't automatic, its entitlement unless the policy is held, and the SoD rule exactly for an SoD conflict.");
        }

        return new JoinerPlanItem
        {
            Id = Guid.CreateVersion7(),
            PlanId = planId,
            PolicyId = data.PolicyId,
            PolicyKey = data.PolicyKey,
            PolicyVersionId = data.PolicyVersionId,
            PolicyVersionNumber = data.PolicyVersionNumber,
            PolicyContentHash = data.PolicyContentHash,
            PolicyCompiledHash = data.PolicyCompiledHash,
            EntitlementId = data.EntitlementId,
            EntitlementVersion = data.EntitlementVersion,
            EntitlementContentHash = data.EntitlementContentHash,
            Classification = data.Classification,
            Reason = data.Reason,
            SodRuleId = data.SodRuleId,
            SodRuleContentHash = data.SodRuleContentHash,
            ProvisionFrom = auto ? provisionFrom : null,
            Evidence = data.Evidence,
        };
    }

    public override string ToString() => $"{nameof(JoinerPlanItem)} {PolicyKey} {EntitlementId:D} {Classification}";
}
