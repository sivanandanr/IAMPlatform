namespace IAM.Modules.Policy.Contracts;

/// <summary>One default grant of a published birthright policy, pinned to the entitlement version it was approved with.</summary>
public sealed record BirthrightPolicyGrant(Guid EntitlementId, int EntitlementVersion, string EntitlementContentHash);

/// <summary>
/// A published birthright policy version as other modules see it (DL-112): its ids and hashes are the evidence a grant cites
/// (IAM-FR-001G). <see cref="Hold"/> is null when the policy can be used; otherwise it says why it can't (its condition no
/// longer compiles to the hash it was approved with, or its record is damaged), and nothing may be granted under it.
/// </summary>
public sealed record EffectiveBirthrightPolicy(
    Guid PolicyId,
    string Key,
    Guid VersionId,
    int VersionNumber,
    string ContentHash,
    string CompiledHash,
    string LifecycleEvent,
    DateTimeOffset? EffectiveFromUtc,
    DateTimeOffset? EffectiveToUtc,
    IReadOnlyList<BirthrightPolicyGrant> Grants,
    string? Hold)
{
    public const string HoldAttributesChanged = "HoldAttributesChanged";
    public const string HoldDamaged = "HoldDamaged";

    public override string ToString() => $"{nameof(EffectiveBirthrightPolicy)} {Key} v{VersionNumber}";
}

/// <summary>
/// Read-only view of published birthright policies for the joiner impact plan (stage 10 slice 3). Only active versions whose
/// effective period contains the given time are returned; drafts, superseded and retired versions never are. It doesn't say who
/// is eligible: evaluating the condition against a person is slice 3's job.
/// </summary>
public interface IBirthrightPolicies
{
    Task<IReadOnlyList<EffectiveBirthrightPolicy>> ListEffectiveAsync(string lifecycleEvent, DateTimeOffset asOfUtc, CancellationToken cancellationToken);
}

/// <summary>An active SoD rule two of the given entitlements break, with its id and hash as evidence.</summary>
public sealed record SodConflict(Guid RuleId, string RuleKey, string ContentHash, Guid FirstEntitlementId, Guid SecondEntitlementId);

/// <summary>Read-only check of the active SoD rules (DL-112, minimal form: pairs of entitlements).</summary>
public interface ISodRules
{
    /// <summary>The most entitlements one check may name.</summary>
    const int MaxEntitlements = 1000;

    /// <summary>Every active rule both of whose entitlements are in <paramref name="entitlementIds"/>.</summary>
    Task<IReadOnlyList<SodConflict>> FindConflictsAsync(IReadOnlyCollection<Guid> entitlementIds, CancellationToken cancellationToken);
}
