using IAM.Modules.Catalog.Contracts;
using IAM.Modules.Policy.Contracts;
using IAM.Modules.Policy.Domain.Birthright;
using IAM.Modules.Policy.Domain.Changes;
using IAM.Modules.Policy.Domain.Rules;
using IAM.Modules.Policy.Domain.Sod;
using IAM.Modules.Policy.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace IAM.Modules.Policy.Infrastructure.Birthright;

/// <summary>
/// Classifies a joiner's birthright grants (DL-114, IAM-FR-001B and 001E, FR-BR-101 and 102). For every active Joiner policy effective
/// at the given time: a policy whose stored version doesn't read, or whose condition no longer compiles to the hash it was approved
/// with, is <c>BLOCKED</c> as a whole (<c>PolicyHeld</c>); otherwise its condition is evaluated against the person's current facts
/// with the rules engine (missing or stale data holds); each grant of an eligible person is checked against today's catalog (still
/// the approved entitlement version, not privileged, Low or Medium risk); and grants that would break an active SoD rule together are
/// <c>EXCEPTION_APPROVAL</c>. Only what passes everything is <c>BIRTHRIGHT_AUTO</c>. Evidence never carries a value.
/// </summary>
public sealed class BirthrightEvaluator(PolicyDbContext db, BirthrightCompiler compiler, IEntitlementDirectory entitlements) : IBirthrightEvaluator
{
    public async Task<IReadOnlyList<BirthrightGrantDecision>> EvaluateJoinerAsync(IReadOnlyList<JoinerFact> facts, DateTimeOffset asOfUtc, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var active = await db.BirthrightVersions.AsNoTracking()
            .Where(v => v.State == BirthrightVersionState.Active)
            .Join(db.BirthrightPolicies.AsNoTracking(), v => v.PolicyId, p => p.Id, (v, p) => new { p.Key, Version = v })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var snapshot = Snapshot(facts);
        var cache = new Dictionary<Guid, RequestableEntitlement?>();
        var decisions = new List<BirthrightGrantDecision>();
        foreach (var item in active.OrderBy(a => a.Key, StringComparer.Ordinal))
        {
            var policy = new PolicyRef(item.Version.PolicyId, item.Key, item.Version.Id, item.Version.VersionNumber, item.Version.ContentHash, item.Version.CompiledHash);
            BirthrightDocument document;
            try
            {
                document = item.Version.ToDocument();
            }
            catch (PolicyChangeRefusedException)
            {
                decisions.Add(Held(policy));
                continue;
            }

            if (document.LifecycleEvent != BirthrightLifecycleEvent.Joiner
                || (document.EffectiveFromUtc is { } from && asOfUtc < from)
                || (document.EffectiveToUtc is { } to && asOfUtc >= to))
            {
                continue;
            }

            CompiledBirthright compiled;
            try
            {
                var check = await compiler.CompileAsync(BirthrightCompiler.HashVersion, document, cancellationToken).ConfigureAwait(false);
                if (!string.Equals(check.Policy.ContentHash, item.Version.CompiledHash, StringComparison.Ordinal))
                {
                    decisions.Add(Held(policy));
                    continue;
                }

                compiled = await compiler.CompileAsync(item.Version.Id, document, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is PolicyChangeRefusedException or PolicyDocumentRejectedException)
            {
                decisions.Add(Held(policy));
                continue;
            }

            decisions.AddRange(await ClassifyAsync(policy, compiled, snapshot, asOfUtc, cache, cancellationToken).ConfigureAwait(false));
        }

        return await ApplySodAsync(decisions, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Classifies one compiled policy's grants for one person (also the draft preview's step): the condition, then each grant against
    /// today's catalog. SoD is applied afterwards across everything planned together.
    /// </summary>
    internal async Task<IReadOnlyList<BirthrightGrantDecision>> ClassifyAsync(
        PolicyRef policy, CompiledBirthright compiled, AttributeSnapshot snapshot, DateTimeOffset asOfUtc, Dictionary<Guid, RequestableEntitlement?> cache, CancellationToken cancellationToken)
    {
        var result = PolicyEvaluator.Evaluate(compiled.Policy, snapshot, asOfUtc);
        var evidence = WithoutValues(result.Evidence).ToCanonicalJson();
        var (outcomeClass, outcomeReason) = result.Outcome switch
        {
            RuleOutcome.Matched => ((string?)null, (string?)null),
            RuleOutcome.HoldMissingOrStaleData => (BirthrightClassifications.Blocked, BirthrightReasons.MissingOrStaleData),
            RuleOutcome.HoldNoMatch => (BirthrightClassifications.NotEligible, BirthrightReasons.ConditionNotMet),
            _ => (BirthrightClassifications.Blocked, BirthrightReasons.EvaluationHeld),
        };

        var decisions = new List<BirthrightGrantDecision>(compiled.Grants.Count);
        foreach (var grant in compiled.Grants)
        {
            var (classification, reason) = outcomeClass is not null
                ? (outcomeClass, outcomeReason)
                : await CheckGrantAsync(grant, cache, cancellationToken).ConfigureAwait(false);
            decisions.Add(new BirthrightGrantDecision(
                policy.PolicyId, policy.Key, policy.VersionId, policy.VersionNumber, policy.ContentHash, policy.CompiledHash,
                grant.EntitlementId, grant.EntitlementVersion, grant.EntitlementContentHash, classification, reason, null, null, evidence));
        }

        return decisions;
    }

    /// <summary>Grants that would break an active SoD rule together become EXCEPTION_APPROVAL, naming the rule.</summary>
    internal async Task<IReadOnlyList<BirthrightGrantDecision>> ApplySodAsync(IReadOnlyList<BirthrightGrantDecision> decisions, CancellationToken cancellationToken)
    {
        var auto = decisions.Where(d => d.Classification == BirthrightClassifications.BirthrightAuto && d.EntitlementId is not null).Select(d => d.EntitlementId!.Value).Distinct().ToList();
        if (auto.Count < 2)
        {
            return decisions;
        }

        var rules = await db.SodRules.AsNoTracking()
            .Where(r => r.State == SodRuleState.Active && auto.Contains(r.FirstEntitlementId) && auto.Contains(r.SecondEntitlementId))
            .OrderBy(r => r.Key)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        if (rules.Count == 0)
        {
            return decisions;
        }

        return [.. decisions.Select(d =>
        {
            if (d.Classification != BirthrightClassifications.BirthrightAuto || d.EntitlementId is not { } id
                || rules.FirstOrDefault(r => r.FirstEntitlementId == id || r.SecondEntitlementId == id) is not { } rule)
            {
                return d;
            }

            return d with { Classification = BirthrightClassifications.ExceptionApproval, Reason = BirthrightReasons.SodConflict, SodRuleId = rule.Id, SodRuleContentHash = rule.ContentHash };
        })];
    }

    internal static AttributeSnapshot Snapshot(IReadOnlyList<JoinerFact> facts) =>
        new(facts.Select(f => new SnapshotEntry(RuleSubject.Beneficiary, f.AttributeId, f.Value, f.SynchronizedAtUtc)));

    /// <summary>The rules engine's evidence without any value: attribute ids, versions, hashes, truth and state only.</summary>
    internal static EvaluationEvidence WithoutValues(EvaluationEvidence evidence) => evidence with
    {
        Rules = [.. evidence.Rules.Select(r => r with { Conditions = [.. r.Conditions.Select(c => c with { Value = null })] })],
    };

    private async Task<(string Classification, string? Reason)> CheckGrantAsync(BirthrightGrant grant, Dictionary<Guid, RequestableEntitlement?> cache, CancellationToken cancellationToken)
    {
        if (!cache.TryGetValue(grant.EntitlementId, out var current))
        {
            current = await entitlements.FindRequestableAsync(grant.EntitlementId, cancellationToken).ConfigureAwait(false);
            cache[grant.EntitlementId] = current;
        }

        if (current is null)
        {
            return (BirthrightClassifications.Blocked, BirthrightReasons.EntitlementUnavailable);
        }

        if (current.VersionNumber != grant.EntitlementVersion || !string.Equals(current.ContentHash, grant.EntitlementContentHash, StringComparison.Ordinal))
        {
            return (BirthrightClassifications.Blocked, BirthrightReasons.EntitlementChanged);
        }

        if (current.Privileged)
        {
            return (BirthrightClassifications.Blocked, BirthrightReasons.EntitlementPrivileged);
        }

        // Only Low and Medium: an unknown risk name counts as high, never as low (IAM-FR-019).
        return current.Risk is "Low" or "Medium"
            ? (BirthrightClassifications.BirthrightAuto, null)
            : (BirthrightClassifications.Blocked, BirthrightReasons.EntitlementHighRisk);
    }

    private static BirthrightGrantDecision Held(PolicyRef policy) => new(
        policy.PolicyId, policy.Key, policy.VersionId, policy.VersionNumber, policy.ContentHash, policy.CompiledHash,
        null, null, null, BirthrightClassifications.Blocked, BirthrightReasons.PolicyHeld, null, null, "{}");

    internal sealed record PolicyRef(Guid PolicyId, string Key, Guid VersionId, int VersionNumber, string ContentHash, string CompiledHash);
}
