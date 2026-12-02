using IAM.Modules.Identity.Contracts;
using IAM.Modules.Lifecycle.Contracts;
using IAM.Modules.Policy.Contracts;
using IAM.Modules.Provisioning.Contracts;
using IAM.Modules.Provisioning.Domain.Items;
using IAM.Modules.Provisioning.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace IAM.Modules.Provisioning.Infrastructure.Items;

/// <summary>
/// The SoD check of requested access (DL-116). What a person holds is read from provisioning items that are planned, running or
/// succeeded (blocked and failed items gave nothing); a person linked to an HR person (DL-116) also counts what their HR person holds
/// (<c>person:&lt;id&gt;</c>) and every BIRTHRIGHT_AUTO grant planned for them. A birthright item asks with the HR person's owner id and
/// counts the linked sign-in id's access the same way. More than the SoD check can take fails closed.
/// </summary>
public sealed class AccessConflicts(ProvisioningDbContext db, IPersonLinks links, IJoinerPlanItems plans, ISodRules sod) : IAccessConflicts
{
    public async Task<AccessConflictCheck> CheckAsync(string beneficiary, Guid entitlementId, IReadOnlyCollection<Guid> alsoPending, Guid? excludingItemId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(beneficiary);
        ArgumentNullException.ThrowIfNull(alsoPending);
        if (alsoPending.Count > IAccessConflicts.MaxAlsoPending)
        {
            return new([], TooMuchToJudge: true);
        }

        // The beneficiary is a sign-in id (a request) or an HR person's own owner id (a birthright item): either way, both owners count.
        List<string> owners = [beneficiary];
        Guid? person;
        if (beneficiary.StartsWith(BirthrightDecider.OwnerPrefix, StringComparison.Ordinal))
        {
            if (!Guid.TryParseExact(beneficiary[BirthrightDecider.OwnerPrefix.Length..], "D", out var owned))
            {
                return new([], TooMuchToJudge: true);
            }

            person = owned;
            if (await links.FindSignInAsync(owned, cancellationToken).ConfigureAwait(false) is { } signIn)
            {
                owners.Add(signIn);
            }
        }
        else
        {
            person = await links.FindPersonAsync(beneficiary, cancellationToken).ConfigureAwait(false);
            if (person is { } personId)
            {
                owners.Add(BirthrightDecider.Owner(personId));
            }
        }

        HashSet<Guid> entitlements = [entitlementId, .. alsoPending];
        var held = await db.Items.AsNoTracking()
            .Where(i => i.Beneficiary != null && owners.Contains(i.Beneficiary) && i.EntitlementId != null
                && (i.State == ProvisioningState.Planned || i.State == ProvisioningState.Running || i.State == ProvisioningState.Succeeded)
                && (excludingItemId == null || i.Id != excludingItemId))
            .Select(i => i.EntitlementId!.Value)
            .Distinct()
            .Take(ISodRules.MaxEntitlements + 1)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        entitlements.UnionWith(held);

        if (person is { } linked)
        {
            var planned = await plans.ListForPersonAsync(linked, cancellationToken).ConfigureAwait(false);
            if (planned.Count > IJoinerPlanItems.MaxPage)
            {
                return new([], TooMuchToJudge: true);
            }

            entitlements.UnionWith(planned.Where(g => g.PlanItemId != excludingItemId).Select(g => g.EntitlementId));
        }

        if (entitlements.Count > ISodRules.MaxEntitlements)
        {
            return new([], TooMuchToJudge: true);
        }

        // Only the rules this entitlement takes part in: a conflict among what is already held is not this request's to answer.
        var conflicts = await sod.FindConflictsAsync(entitlements, cancellationToken).ConfigureAwait(false);
        return new([.. conflicts.Where(c => c.FirstEntitlementId == entitlementId || c.SecondEntitlementId == entitlementId).Select(c => c.RuleId).Distinct().Order()], false);
    }
}
