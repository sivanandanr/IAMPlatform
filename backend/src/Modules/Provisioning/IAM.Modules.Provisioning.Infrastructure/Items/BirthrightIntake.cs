using System.Globalization;
using IAM.BuildingBlocks.Persistence;
using IAM.Modules.Audit.Contracts;
using IAM.Modules.Lifecycle.Contracts;
using IAM.Modules.Provisioning.Domain.Items;
using IAM.Modules.Provisioning.Infrastructure.Persistence;
using IAM.Modules.Request.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace IAM.Modules.Provisioning.Infrastructure.Items;

/// <summary>
/// The birthright intake settings (DL-115): <c>Provisioning:Birthright:IntervalSeconds</c> (5 to 3,600, default 60), <c>BatchSize</c>
/// (1 to 1,000, default 100: the most items one pass takes) and <c>CatchUpDays</c> (0 to 365, default 30: how far back a provision date
/// may be and still be taken, so a pass reads a bounded window).
/// </summary>
public sealed record BirthrightIntakeSettings(TimeSpan Interval, int BatchSize, int CatchUpDays)
{
    public const string Section = "Provisioning:Birthright";

    /// <summary>The most pages of due grants one pass reads.</summary>
    public const int MaxPages = 20;

    public static BirthrightIntakeSettings Create(int? intervalSeconds, int? batchSize, int? catchUpDays)
    {
        var interval = intervalSeconds ?? 60;
        var batch = batchSize ?? 100;
        var days = catchUpDays ?? 30;
        return interval is < 5 or > 3600 || batch is < 1 or > 1000 || days is < 0 or > 365
            ? throw new InvalidOperationException($"{Section}:IntervalSeconds must be 5 to 3600, BatchSize 1 to 1000 and CatchUpDays 0 to 365 (DL-115).")
            : new BirthrightIntakeSettings(TimeSpan.FromSeconds(interval), batch, days);
    }
}

/// <summary>
/// A birthright item's evidence (DL-115, IAM-FR-001G, FR-BR-105): the joiner plan item it came from, the plan, HR event and person,
/// the policy version and hashes, the entitlement version and hash, and the re-check's evidence (never a value). One row per birthright
/// item, written with it; never changed or deleted.
/// </summary>
public sealed class BirthrightBasisRow
{
    public required Guid ItemId { get; init; }

    public required Guid PlanId { get; init; }

    public required Guid HrEventId { get; init; }

    public required Guid PersonId { get; init; }

    public required Guid PolicyId { get; init; }

    public required Guid PolicyVersionId { get; init; }

    public required int PolicyVersionNumber { get; init; }

    public required string PolicyContentHash { get; init; }

    public required string PolicyCompiledHash { get; init; }

    public required int EntitlementVersion { get; init; }

    public required string EntitlementContentHash { get; init; }

    public required DateOnly ProvisionFrom { get; init; }

    public required string Evidence { get; init; }

    public required DateTimeOffset RecordedAtUtc { get; init; }
}

/// <summary>
/// Takes due BIRTHRIGHT_AUTO joiner plan items into provisioning (DL-115): each is decided by <see cref="BirthrightDecider"/> and saved as
/// a planned or blocked provisioning item, with its operations, its birthright basis and its audit record, in one transaction. A plan
/// item already taken is skipped; the runner then runs a planned item exactly as it runs an approved one, deciding it again first.
/// </summary>
public sealed class BirthrightIntake(
    ProvisioningDbContext db, IJoinerPlanItems plans, BirthrightDecider decider, IAuditWriter audit, TimeProvider clock, BirthrightIntakeSettings settings, IIamDatabaseProvider provider)
{
    /// <summary>Takes up to one batch of due grants; returns how many items it saved (planned or blocked).</summary>
    public async Task<int> RunOnceAsync(CancellationToken cancellationToken)
    {
        var now = UtcMicrosecondConverter.TruncateToMicroseconds(clock.GetUtcNow());
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var from = today.AddDays(-settings.CatchUpDays);
        var taken = 0;
        var skip = 0;
        for (var page = 0; page < BirthrightIntakeSettings.MaxPages && taken < settings.BatchSize; page++)
        {
            var due = await plans.ListDueAsync(from, today, skip, IJoinerPlanItems.MaxPage, cancellationToken).ConfigureAwait(false);
            if (due.Count == 0)
            {
                break;
            }

            skip += due.Count;
            var ids = due.Select(g => g.PlanItemId).ToList();
            var known = (await db.Items.AsNoTracking().Where(i => ids.Contains(i.Id)).Select(i => i.Id).ToListAsync(cancellationToken).ConfigureAwait(false)).ToHashSet();
            foreach (var grant in due.Where(g => !known.Contains(g.PlanItemId)))
            {
                if (taken >= settings.BatchSize)
                {
                    break;
                }

                if (await TakeAsync(grant.PlanItemId, now, cancellationToken).ConfigureAwait(false))
                {
                    taken++;
                }
            }
        }

        return taken;
    }

    /// <summary>Decides and saves one plan item; false when it isn't due or another pass took it first.</summary>
    public async Task<bool> TakeAsync(Guid planItemId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        if (await decider.DecideAsync(planItemId, now, cancellationToken).ConfigureAwait(false) is not { Grant: { } grant } decision)
        {
            return false;
        }

        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        db.Items.Add(decision.Plan.Item);
        db.Operations.AddRange(decision.Plan.Operations);
        db.BirthrightBases.Add(new BirthrightBasisRow
        {
            ItemId = planItemId,
            PlanId = grant.PlanId,
            HrEventId = grant.HrEventId,
            PersonId = grant.PersonId,
            PolicyId = grant.PolicyId,
            PolicyVersionId = grant.PolicyVersionId,
            PolicyVersionNumber = grant.PolicyVersionNumber,
            PolicyContentHash = grant.PolicyContentHash,
            PolicyCompiledHash = grant.PolicyCompiledHash,
            EntitlementVersion = grant.EntitlementVersion,
            EntitlementContentHash = grant.EntitlementContentHash,
            ProvisionFrom = grant.ProvisionFrom,
            Evidence = decision.Evidence.Length <= MaxEvidenceLength ? decision.Evidence : "{}",
            RecordedAtUtc = now,
        });
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (provider.IsUniqueViolation(ex))
        {
            // Another pass took it at the same moment.
            return false;
        }

        await AuditAsync(tx, decision, grant, now, cancellationToken).ConfigureAwait(false);
        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>The longest re-check evidence kept (as a joiner plan item's).</summary>
    public const int MaxEvidenceLength = 32 * 1024;

    private async Task AuditAsync(IDbContextTransaction tx, BirthrightDecision decision, JoinerPlanGrant grant, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var item = decision.Plan.Item;
        var blocked = item.State == ProvisioningState.Blocked;
        await audit.AppendAsync(
            tx.GetDbTransaction(),
            new AuditEventRecord
            {
                Action = blocked ? ProvisioningAuditActions.Blocked : ProvisioningAuditActions.Planned,
                TargetType = ProvisioningAuditActions.Target,
                TargetId = item.Id.ToString(),
                Outcome = blocked ? AuditOutcome.Denied : AuditOutcome.Succeeded,
                Reason = blocked ? item.Problem : null,
                OccurredAtUtc = now,
                CorrelationId = item.CorrelationId ?? grant.CorrelationId,
                Payload =
                [
                    // Ids, versions and hashes only: never an employee id or a value (FR-BR-105).
                    Field("basis", nameof(ProvisioningBasis.Birthright)),
                    Field("planId", grant.PlanId.ToString()),
                    Field("hrEventId", grant.HrEventId.ToString()),
                    Field("personId", grant.PersonId.ToString()),
                    Field("policyId", grant.PolicyId.ToString()),
                    Field("policyVersionNumber", grant.PolicyVersionNumber.ToString(CultureInfo.InvariantCulture)),
                    Field("policyContentHash", grant.PolicyContentHash),
                    Field("entitlementVersion", grant.EntitlementVersion.ToString(CultureInfo.InvariantCulture)),
                    Field("connector", item.ConnectorKey ?? "none"),
                    Field("operations", decision.Plan.Operations.Count.ToString(CultureInfo.InvariantCulture)),
                    Field("accountId", item.AccountId?.ToString() ?? "none"),
                    Field("newAccountType", item.NewAccountType ?? "none"),
                    Field("accountNameHash", item.AccountName is { } name ? AccountNameHash.Of(name) : "none"),
                ],
            },
            cancellationToken).ConfigureAwait(false);
    }

    private static AuditPayloadField Field(string name, string value) => new(name, value, AuditFieldClass.Plain);
}
