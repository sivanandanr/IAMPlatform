using System.Buffers;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using IAM.BuildingBlocks.Abstractions.SecondPerson;
using IAM.Modules.Policy.Domain.Birthright;
using IAM.Modules.Policy.Domain.Changes;

namespace IAM.Modules.Policy.Domain.Sod;

/// <summary>Where an SoD rule stands. A rule exists only once a second person approved it; retiring it needs another approval.</summary>
public enum SodRuleState
{
    Active = 1,
    Retired = 2,
}

/// <summary>
/// What an SoD rule says (DL-112, IAM-FR-018, minimal form): one person must not hold these two entitlements together. The
/// pair is stored in a fixed order (by the entitlement ids' lower-case text, ordinal), so (A, B) and (B, A) are the same rule.
/// </summary>
public sealed record SodRuleContent(string Key, string Name, Guid FirstEntitlementId, Guid SecondEntitlementId)
{
    public const int MaxNameLength = 200;

    /// <summary>Part of the hashed text, so the layout can change later without ambiguity.</summary>
    public const string ContentHashLayout = "iam.policy.sod-rule.v1";

    /// <summary>Checks and orders the pair. Refuses an entitlement paired with itself.</summary>
    public static SodRuleContent Create(string? key, string? name, Guid first, Guid second)
    {
        if (!BirthrightPolicy.IsKey(key))
        {
            throw new PolicyDocumentRejectedException("key", "must be 2-64 lower-case letters, digits or _, starting with a letter");
        }

        if (!SecondPersonText.IsText(name, MaxNameLength) || name!.Trim().Length != name.Length)
        {
            throw new PolicyDocumentRejectedException("name", $"must be 1-{MaxNameLength} visible characters with no surrounding spaces");
        }

        if (first == Guid.Empty || second == Guid.Empty || first == second)
        {
            throw new PolicyDocumentRejectedException("entitlements", "must be two different entitlements");
        }

        return IsOrdered(first, second) ? new SodRuleContent(key!, name, first, second) : new SodRuleContent(key!, name, second, first);
    }

    /// <summary>True when <paramref name="first"/> comes before <paramref name="second"/> by their lower-case text (both engines check the same order).</summary>
    public static bool IsOrdered(Guid first, Guid second) => string.CompareOrdinal(first.ToString("D"), second.ToString("D")) < 0;

    /// <summary>Lower-case hex SHA-256 over <c>[layout, key, name, first, second]</c> as compact JSON.</summary>
    public string ComputeContentHash()
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Encoder = JavaScriptEncoder.Default, Indented = false }))
        {
            writer.WriteStartArray();
            writer.WriteStringValue(ContentHashLayout);
            writer.WriteStringValue(Key);
            writer.WriteStringValue(Name);
            writer.WriteStringValue(FirstEntitlementId.ToString("D"));
            writer.WriteStringValue(SecondEntitlementId.ToString("D"));
            writer.WriteEndArray();
        }

        return Convert.ToHexStringLower(SHA256.HashData(buffer.WrittenSpan));
    }

    public bool Covers(Guid a, Guid b) => (a == FirstEntitlementId && b == SecondEntitlementId) || (a == SecondEntitlementId && b == FirstEntitlementId);
}

/// <summary>
/// An active or retired SoD rule. Its content never changes; it is created by an approved request and retired by another
/// (rule 4). The database refuses inserting a rule no approved request names, and every other change.
/// </summary>
public sealed class SodRule
{
    private SodRule()
    {
        Key = string.Empty;
        Name = string.Empty;
        ContentHash = string.Empty;
    }

    public Guid Id { get; private set; }

    public string Key { get; private set; }

    public string Name { get; private set; }

    public Guid FirstEntitlementId { get; private set; }

    public Guid SecondEntitlementId { get; private set; }

    public string ContentHash { get; private set; }

    public SodRuleState State { get; private set; }

    public Guid ActivatedByRequestId { get; private set; }

    public Guid? RetiredByRequestId { get; private set; }

    public SodRuleContent Content => new(Key, Name, FirstEntitlementId, SecondEntitlementId);

    internal static SodRule Activate(SodChangeRequest request) => new()
    {
        Id = request.RuleId,
        Key = request.Content.Key,
        Name = request.Content.Name,
        FirstEntitlementId = request.Content.FirstEntitlementId,
        SecondEntitlementId = request.Content.SecondEntitlementId,
        ContentHash = request.ContentHash,
        State = SodRuleState.Active,
        ActivatedByRequestId = request.Id,
    };

    internal void Retire(Guid requestId)
    {
        if (State != SodRuleState.Active)
        {
            throw new PolicyChangeRefusedException(PolicyChangeRefusal.NotActive);
        }

        State = SodRuleState.Retired;
        RetiredByRequestId = requestId;
    }
}

/// <summary>
/// A request to create an SoD rule (kind Publish) or retire one (kind Retire), decided by a second person (rule 4). A create
/// request carries the whole rule and its hash; the rule is written only when it is approved.
/// </summary>
public sealed class SodChangeRequest
{
    private readonly SecondPersonDecision _decision;

    private SodChangeRequest(Guid id, PolicyChangeKind kind, Guid ruleId, SodRuleContent content, string contentHash, SecondPersonDecision decision)
    {
        Id = id;
        Kind = kind;
        RuleId = ruleId;
        Content = content;
        ContentHash = contentHash;
        _decision = decision;
    }

    public Guid Id { get; }

    public PolicyChangeKind Kind { get; }

    public Guid RuleId { get; }

    public SodRuleContent Content { get; }

    public string ContentHash { get; }

    public string Maker => _decision.Maker;

    public string Reason => _decision.Reason;

    public DateTimeOffset ProposedAtUtc => _decision.ProposedAtUtc;

    public SecondPersonState State => _decision.State;

    public string? Checker => _decision.Checker;

    public string? DecisionReason => _decision.DecisionReason;

    public DateTimeOffset? DecidedAtUtc => _decision.DecidedAtUtc;

    public static SodChangeRequest ProposeCreate(Guid id, Guid ruleId, SodRuleContent content, string maker, string? reason, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (id == Guid.Empty || ruleId == Guid.Empty)
        {
            throw new PolicyChangeRefusedException(PolicyChangeRefusal.InvalidRecord);
        }

        var ordered = SodRuleContent.Create(content.Key, content.Name, content.FirstEntitlementId, content.SecondEntitlementId);
        var decision = PolicyChanges.Shared(() => SecondPersonDecision.Propose(maker, reason, now));
        return new SodChangeRequest(id, PolicyChangeKind.Publish, ruleId, ordered, ordered.ComputeContentHash(), decision);
    }

    public static SodChangeRequest ProposeRetire(Guid id, SodRule rule, string maker, string? reason, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(rule);
        if (id == Guid.Empty)
        {
            throw new PolicyChangeRefusedException(PolicyChangeRefusal.InvalidRecord);
        }

        if (rule.State != SodRuleState.Active)
        {
            throw new PolicyChangeRefusedException(PolicyChangeRefusal.NotActive);
        }

        var decision = PolicyChanges.Shared(() => SecondPersonDecision.Propose(maker, reason, now));
        return new SodChangeRequest(id, PolicyChangeKind.Retire, rule.Id, rule.Content, rule.ContentHash, decision);
    }

    public static SodChangeRequest Restore(
        Guid id, PolicyChangeKind kind, Guid ruleId, string key, string name, Guid first, Guid second, string contentHash,
        string maker, string reason, DateTimeOffset proposedAtUtc, SecondPersonState state, string? checker, string? decisionReason, DateTimeOffset? decidedAtUtc)
    {
        SodRuleContent content;
        try
        {
            content = SodRuleContent.Create(key, name, first, second);
        }
        catch (PolicyDocumentRejectedException ex)
        {
            throw new PolicyChangeRefusedException(PolicyChangeRefusal.InvalidRecord, ex);
        }

        if (id == Guid.Empty || ruleId == Guid.Empty || !Enum.IsDefined(kind) || content.FirstEntitlementId != first
            || !string.Equals(content.ComputeContentHash(), contentHash, StringComparison.Ordinal))
        {
            throw new PolicyChangeRefusedException(PolicyChangeRefusal.InvalidRecord);
        }

        return new SodChangeRequest(id, kind, ruleId, content, contentHash, PolicyChanges.Restore(maker, reason, proposedAtUtc, state, checker, decisionReason, decidedAtUtc));
    }

    public void RequireDecider(string checker) => PolicyChanges.Shared(() => _decision.RequireDecider(checker));

    /// <summary>
    /// Approves a create request and returns the new rule, written by the caller. The caller has checked the reviewed hash,
    /// that the key and pair are free and that both entitlements still exist.
    /// </summary>
    public SodRule ApproveCreate(string checker, string? reason, DateTimeOffset now)
    {
        if (Kind != PolicyChangeKind.Publish)
        {
            throw new PolicyChangeRefusedException(PolicyChangeRefusal.InvalidRecord);
        }

        Approve(checker, reason, now);
        return SodRule.Activate(this);
    }

    /// <summary>Approves a retire request and retires the rule it names, which must still be active with the same content.</summary>
    public void ApproveRetire(string checker, string? reason, SodRule rule, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(rule);
        if (Kind != PolicyChangeKind.Retire || rule.Id != RuleId)
        {
            throw new PolicyChangeRefusedException(PolicyChangeRefusal.InvalidRecord);
        }

        RequireDecider(checker);
        if (rule.State != SodRuleState.Active)
        {
            throw new PolicyChangeRefusedException(PolicyChangeRefusal.NotActive);
        }

        if (!string.Equals(rule.ContentHash, ContentHash, StringComparison.Ordinal))
        {
            throw new PolicyChangeRefusedException(PolicyChangeRefusal.DraftChanged);
        }

        Approve(checker, reason, now);
        rule.Retire(Id);
    }

    public void Reject(string checker, string? reason, DateTimeOffset now)
    {
        RequireDecider(checker);
        PolicyChanges.Shared(() => _decision.Reject(checker, reason, now));
    }

    public void Withdraw(string actor, string? reason, DateTimeOffset now) => PolicyChanges.Shared(() => _decision.Withdraw(actor, reason, now));

    private void Approve(string checker, string? reason, DateTimeOffset now)
    {
        RequireDecider(checker);
        PolicyChanges.Shared(() => SecondPersonDecision.RequireOptionalReason(reason));
        PolicyChanges.Shared(() => _decision.Approve(checker, reason, now));
    }
}
