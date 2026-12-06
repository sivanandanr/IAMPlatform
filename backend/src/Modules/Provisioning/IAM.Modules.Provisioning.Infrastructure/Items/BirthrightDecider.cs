using IAM.Modules.Account.Contracts;
using IAM.Modules.Catalog.Contracts;
using IAM.Modules.Identity.Contracts;
using IAM.Modules.Lifecycle.Contracts;
using IAM.Modules.Policy.Contracts;
using IAM.Modules.Provisioning.Contracts;
using IAM.Modules.Provisioning.Domain.Items;

namespace IAM.Modules.Provisioning.Infrastructure.Items;

/// <summary>A birthright item's decision (DL-115): the plan or block, the plan item it came from (null if gone), and the re-check's evidence.</summary>
public sealed record BirthrightDecision(ProvisioningPlan Plan, JoinerPlanGrant? Grant, string Evidence);

/// <summary>
/// Decides what a joiner's BIRTHRIGHT_AUTO plan item becomes (DL-115, ADR-0030 part 4), the same way when it is taken and again before
/// each run, as approvals are re-verified today:
/// <list type="number">
/// <item>The plan item must still be there and automatic, and due.</item>
/// <item>The person must still exist for that source and not be anonymised (DL-113).</item>
/// <item>Classified again now from the person's current values, the same grant must still be BIRTHRIGHT_AUTO under the same policy
/// version and hashes (stale data, a new SoD rule, a changed entitlement or a retired policy all stop it).</item>
/// <item>The entitlement version, the connector, the group container, and the account rules hold as for an approved item.</item>
/// <item>No active SoD rule is broken with what the person holds or is getting, under either owner (DL-116).</item>
/// </list>
/// The account is the person's live Primary account in the application if there is one; otherwise a new Primary account named by the
/// application's naming rule from the person's current HR data. Its owner is the sign-in id a second person linked the person to
/// (DL-116), so requested access later finds the same account; a person with no link is owned by the HR person (<c>person:&lt;id&gt;</c>).
/// An account made before the link keeps its owner, and an item keeps the owner it was taken with, since a link only ever appears and
/// never changes. It grants nothing itself.
/// </summary>
public sealed class BirthrightDecider(
    IJoinerPlanItems plans,
    IPersonDirectory people,
    IBirthrightEvaluator evaluator,
    IEntitlementDirectory entitlements,
    IAccountDirectory accounts,
    IAccountProvisioning accountRules,
    IAccountNaming naming,
    ConnectorBindings bindings,
    IPersonLinks links,
    IAccessConflicts conflicts,
    IAccountReviewGate reviews,
    IPersonLinkIntegrity linkIntegrity)
{
    public const string OwnerPrefix = "person:";
    public const string PrimaryAccount = "Primary";

    /// <summary>Who owns the account of a joiner who isn't linked to a sign-in id (DL-115, DL-116).</summary>
    public static string Owner(Guid personId) => OwnerPrefix + personId.ToString("D");

    /// <summary>
    /// The plan or block for the plan item, or null when it isn't due yet. <paramref name="heldOwner"/> is the owner a stored item was
    /// taken with (null when taking it): it is kept as long as it is still one of the person's owners.
    /// </summary>
    public async Task<BirthrightDecision?> DecideAsync(Guid planItemId, DateTimeOffset now, CancellationToken cancellationToken, string? heldOwner = null)
    {
        var grant = await plans.FindAsync(planItemId, cancellationToken).ConfigureAwait(false);
        if (grant is null)
        {
            return new(Block(planItemId, BlockReason.PlanChanged, null, now), null, "{}");
        }

        if (DateOnly.FromDateTime(now.UtcDateTime) < grant.ProvisionFrom)
        {
            return null;
        }

        BirthrightDecision Blocked(BlockReason reason, ItemDetails? details = null, string evidence = "{}", string? problem = null)
        {
            var item = ProvisioningItem.Block(planItemId, null, reason, problem, details, now, ProvisioningBasis.Birthright);
            item.Correlate(grant.CorrelationId);
            return new(new(item, []), grant, evidence);
        }

        var person = await people.FindAsync(grant.PersonId, cancellationToken).ConfigureAwait(false);
        if (person is null || !string.Equals(person.Source, grant.Source, StringComparison.Ordinal))
        {
            return Blocked(BlockReason.PlanChanged);
        }

        if (person.Anonymised)
        {
            return Blocked(BlockReason.PersonAnonymised);
        }

        // Classified again now, from current values only (DL-113): the grant must still be automatic under the same policy version.
        var facts = person.Values.Where(v => v.Current).Select(v => new JoinerFact(v.AttributeId, v.Value, v.SynchronizedAtUtc)).ToList();
        var decisions = await evaluator.EvaluateJoinerAsync(facts, now, cancellationToken).ConfigureAwait(false);
        // The same policy granting the same entitlement: a decision for another entitlement of that policy never stands in for it.
        var match = decisions.FirstOrDefault(d => d.PolicyId == grant.PolicyId && d.EntitlementId == grant.EntitlementId);
        if (match is null || match.PolicyVersionId != grant.PolicyVersionId
            || !string.Equals(match.PolicyContentHash, grant.PolicyContentHash, StringComparison.Ordinal)
            || !string.Equals(match.PolicyCompiledHash, grant.PolicyCompiledHash, StringComparison.Ordinal))
        {
            return Blocked(BlockReason.PolicyChanged);
        }

        if (match.Classification != BirthrightClassifications.BirthrightAuto)
        {
            return Blocked(BlockReason.NoLongerAutomatic, null, match.EvidenceJson);
        }

        var entitlement = await entitlements.FindRequestableAsync(grant.EntitlementId, cancellationToken).ConfigureAwait(false);
        if (entitlement is null || entitlement.VersionNumber != grant.EntitlementVersion || !string.Equals(entitlement.ContentHash, grant.EntitlementContentHash, StringComparison.Ordinal))
        {
            return Blocked(BlockReason.EntitlementChanged, null, match.EvidenceJson);
        }

        // The linked sign-in id first, then the HR person (DL-116): a live Primary account under either is the account.
        List<string> owners = [Owner(person.PersonId)];

        // DL-120: the person's link in force, whatever its sign-in id, must agree with its audit records, and its sign-in id must be one
        // the link can name (DL-120 h): an approved link that can't be read is never taken for no link, which could make a second account.
        if (await links.FindLinkOfPersonAsync(person.PersonId, cancellationToken).ConfigureAwait(false) is { } linkId)
        {
            var problem = await linkIntegrity.ProblemAsync(linkId, cancellationToken).ConfigureAwait(false);
            if (problem is null && await links.FindSignInAsync(person.PersonId, cancellationToken).ConfigureAwait(false) is { } signIn
                && await links.FindLinkIdAsync(signIn, cancellationToken).ConfigureAwait(false) == linkId)
            {
                owners.Insert(0, signIn);
            }
            else
            {
                return Blocked(BlockReason.LinkUnverified, null, match.EvidenceJson, problem ?? "SignInUnreadable");
            }
        }

        // DL-118: an item taken for a sign-in id that is no longer the person's (its link was ended) is blocked for a person, never moved
        // quietly to another owner, which could create a second account.
        if (heldOwner is not null && !owners.Contains(heldOwner, StringComparer.Ordinal))
        {
            return Blocked(BlockReason.LinkEnded, null, match.EvidenceJson);
        }

        AccountRecord? existing = null;
        foreach (var candidate in owners)
        {
            existing = (await accounts.ForOwnerAsync(entitlement.ApplicationId, candidate, cancellationToken).ConfigureAwait(false))
                .Where(a => a.Type == PrimaryAccount && a.Status == "Active" && !string.IsNullOrEmpty(a.TargetId))
                .OrderBy(a => a.Id)
                .FirstOrDefault();
            if (existing is not null)
            {
                break;
            }
        }

        // DL-119: an account made under a link that has since ended gets nothing more until two people clear it; and while an account of
        // a sign-in id this person was once linked to still waits for that review, no new account is made for them, so they never hold
        // two Primary accounts. Once cleared, that account is its owner's and this person gets one of their own.
        if (existing is not null && await reviews.NeedsReviewAsync(existing.Id, cancellationToken).ConfigureAwait(false))
        {
            return Blocked(BlockReason.AccountNeedsReview, null, match.EvidenceJson);
        }

        if (existing is null && await reviews.PersonAccountWaitsAsync(entitlement.ApplicationId, person.PersonId, cancellationToken).ConfigureAwait(false))
        {
            return Blocked(BlockReason.AccountNeedsReview, null, match.EvidenceJson);
        }

        var owner = existing?.Owner ?? (heldOwner is not null && owners.Contains(heldOwner, StringComparer.Ordinal) ? heldOwner : owners[0]);
        var details = new ItemDetails(owner, entitlement.ApplicationId, entitlement.EntitlementId, entitlement.VersionId, null, null, null);

        // SoD against everything the person holds or is getting under either owner (DL-116, CLAUDE.md rule 1): access requested before
        // the link, or a rule published after it was granted, stops the birthright item; too much to judge stops it too.
        if ((await conflicts.CheckAsync(Owner(person.PersonId), entitlement.EntitlementId, [], planItemId, cancellationToken).ConfigureAwait(false)).Conflicts)
        {
            return Blocked(BlockReason.SodConflict, details, match.EvidenceJson);
        }

        if (bindings.For(entitlement.ApplicationId) is not { } binding)
        {
            return Blocked(BlockReason.ManualWork, details, match.EvidenceJson);
        }

        if (!ProvisioningPlanner.IsInGroupContainer(entitlement.TechnicalName, binding))
        {
            return Blocked(BlockReason.EntitlementOutOfScope, details, match.EvidenceJson);
        }

        if (!entitlement.AllowedAccountTypes.Contains(PrimaryAccount, StringComparer.Ordinal))
        {
            return Blocked(BlockReason.AccountChanged, details, match.EvidenceJson);
        }

        ProvisioningPlan plan;
        if (existing is not null)
        {
            plan = ProvisioningPlanner.ForExistingAccount(planItemId, null, details with { AccountId = existing.Id }, existing.TargetId!, entitlement.TechnicalName, binding, now, ProvisioningBasis.Birthright);
        }
        else
        {
            // The application's naming rule, from the person's current HR data (DL-089); nothing to name it from blocks for a person.
            var attributes = person.Values.Where(v => v.Current).ToDictionary(v => v.Key, v => v.Value, StringComparer.Ordinal);
            var proposal = await naming.ProposeAsync(entitlement.ApplicationId, PrimaryAccount, attributes, cancellationToken).ConfigureAwait(false);
            if (proposal.Name is not { } name)
            {
                return Blocked(BlockReason.AccountNameUnavailable, details with { NewAccountType = PrimaryAccount }, match.EvidenceJson);
            }

            var named = details with { NewAccountType = PrimaryAccount, AccountName = name };
            var refusal = await accountRules.CheckCreatableAsync(
                new CreatedAccount(planItemId, entitlement.ApplicationId, PrimaryAccount, name, ProvisioningPlanner.NewAccountTarget(name, binding), owner), cancellationToken).ConfigureAwait(false);
            if (refusal is not null)
            {
                return Blocked(refusal == "NameInUse" ? BlockReason.NameInUse : BlockReason.AccountTaken, named, match.EvidenceJson);
            }

            plan = ProvisioningPlanner.ForNewAccount(planItemId, null, named, entitlement.TechnicalName, binding, now, ProvisioningBasis.Birthright);
        }

        plan.Item.Correlate(grant.CorrelationId);
        return new(plan, grant, match.EvidenceJson);
    }

    /// <summary>The new account's name the birthright basis stands behind now, or null (the runner's undo trusts only that, DL-101).</summary>
    public async Task<string?> RecordedAccountNameAsync(Guid itemId, DateTimeOffset now, CancellationToken cancellationToken, string? heldOwner = null) =>
        await DecideAsync(itemId, now, cancellationToken, heldOwner).ConfigureAwait(false) is { Plan.Item: { State: ProvisioningState.Planned, NewAccountType: not null, AccountName: { } name } } ? name : null;

    private static ProvisioningPlan Block(Guid itemId, BlockReason reason, ItemDetails? details, DateTimeOffset now) =>
        new(ProvisioningItem.Block(itemId, null, reason, null, details, now, ProvisioningBasis.Birthright), []);
}
