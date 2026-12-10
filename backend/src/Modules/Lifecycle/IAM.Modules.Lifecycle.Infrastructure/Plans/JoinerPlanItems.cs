using IAM.Modules.Lifecycle.Contracts;
using IAM.Modules.Lifecycle.Domain.Plans;
using IAM.Modules.Lifecycle.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace IAM.Modules.Lifecycle.Infrastructure.Plans;

/// <summary>The BIRTHRIGHT_AUTO grants of joiner plans, for provisioning (DL-115). Read-only.</summary>
public sealed class JoinerPlanItems(LifecycleDbContext db) : IJoinerPlanItems
{
    public async Task<JoinerPlanGrant?> FindAsync(Guid planItemId, CancellationToken cancellationToken) =>
        (await Query().Where(x => x.Item.Id == planItemId).ToListAsync(cancellationToken).ConfigureAwait(false)).Select(Map).SingleOrDefault();

    public async Task<IReadOnlyList<JoinerPlanGrant>> ListDueAsync(DateOnly firstDate, DateOnly lastDate, int skip, int limit, CancellationToken cancellationToken)
    {
        var take = Math.Clamp(limit, 0, IJoinerPlanItems.MaxPage);
        return [.. (await Query().Where(x => x.Item.ProvisionFrom >= firstDate && x.Item.ProvisionFrom <= lastDate)
            .OrderBy(x => x.Item.ProvisionFrom).ThenBy(x => x.Item.Id).Skip(Math.Max(skip, 0)).Take(take)
            .ToListAsync(cancellationToken).ConfigureAwait(false)).Select(Map)];
    }

    public async Task<IReadOnlyList<JoinerPlanGrant>> ListForPersonAsync(Guid personId, CancellationToken cancellationToken) =>
        [.. (await (
            from item in db.JoinerPlanItems.AsNoTracking()
            join plan in db.JoinerPlans.AsNoTracking() on item.PlanId equals plan.Id
            where plan.PersonId == personId
                && item.Classification == JoinerPlanRules.BirthrightAuto && item.EntitlementId != null && item.ProvisionFrom != null && plan.Outcome == JoinerPlanRules.Planned
            orderby item.Id
            select new { item, plan })
            .Take(IJoinerPlanItems.MaxPage + 1)
            .ToListAsync(cancellationToken).ConfigureAwait(false)).Select(x => Map(new Row { Item = x.item, Plan = x.plan }))];

    private IQueryable<Row> Query() =>
        from item in db.JoinerPlanItems.AsNoTracking()
        join plan in db.JoinerPlans.AsNoTracking() on item.PlanId equals plan.Id
        where item.Classification == JoinerPlanRules.BirthrightAuto && item.EntitlementId != null && item.ProvisionFrom != null && plan.Outcome == JoinerPlanRules.Planned
        select new Row { Item = item, Plan = plan };

    private static JoinerPlanGrant Map(Row row) => new(
        row.Item.Id, row.Plan.Id, row.Plan.HrEventId, row.Plan.PersonId, row.Plan.Source, row.Plan.CorrelationId,
        row.Item.PolicyId, row.Item.PolicyKey, row.Item.PolicyVersionId, row.Item.PolicyVersionNumber, row.Item.PolicyContentHash, row.Item.PolicyCompiledHash,
        row.Item.EntitlementId!.Value, row.Item.EntitlementVersion!.Value, row.Item.EntitlementContentHash!, row.Item.Classification, row.Item.ProvisionFrom!.Value);

    /// <summary>
    /// An item with its plan. Built with an initializer, never a constructor: EF Core can filter and order on the members of an
    /// initialized object, but not of one made by a constructor, which failed every query composed on <see cref="Query"/> (DL-128).
    /// </summary>
    private sealed class Row
    {
        public required JoinerPlanItem Item { get; init; }

        public required JoinerPlan Plan { get; init; }
    }
}
