using System.Diagnostics;
using IAM.BuildingBlocks.Abstractions.SecondPerson;
using IAM.BuildingBlocks.Persistence;
using IAM.BuildingBlocks.Security;
using IAM.Modules.Administration.Contracts;
using IAM.Modules.Audit.Contracts;
using IAM.Modules.Catalog.Contracts;
using IAM.Modules.Policy.Application.Changes;
using IAM.Modules.Policy.Contracts;
using IAM.Modules.Policy.Domain.Birthright;
using IAM.Modules.Policy.Domain.Changes;
using IAM.Modules.Policy.Domain.Sod;
using IAM.Modules.Policy.Infrastructure.Birthright;
using IAM.Modules.Policy.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace IAM.Modules.Policy.Infrastructure.Sod;

/// <summary>
/// SoD rule administration (DL-112, IAM-FR-018 minimal form). A rule is written only when a second person approves the request
/// that carries it, and retired only by another approved request. Each change and its audit event are saved in one transaction;
/// every refusal is audited as denied with its code.
/// </summary>
public sealed class SodRuleService(
    PolicyDbContext db,
    IAuditWriter audit,
    TimeProvider clock,
    IIamDatabaseProvider databaseProvider,
    IAuditActorAccessor actorAccessor,
    IPermissionEvaluator permissions,
    IEntitlementDirectory entitlements) : ISodRuleAdministration
{
    private const string ProposedState = nameof(SecondPersonState.Proposed);

    public async Task<IReadOnlyList<SodRuleView>> ListAsync(CancellationToken cancellationToken)
    {
        await RequireAsync(AccessActions.SodRead, cancellationToken).ConfigureAwait(false);
        var rules = await db.SodRules.AsNoTracking().OrderBy(r => r.Key).Take(ISodRuleAdministration.MaxListed).ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. rules.Select(View)];
    }

    public async Task<SodRuleView?> FindAsync(Guid ruleId, CancellationToken cancellationToken)
    {
        await RequireAsync(AccessActions.SodRead, cancellationToken).ConfigureAwait(false);
        var rule = await db.SodRules.AsNoTracking().SingleOrDefaultAsync(r => r.Id == ruleId, cancellationToken).ConfigureAwait(false);
        return rule is null ? null : View(rule);
    }

    public async Task<SodChangeRequestView> ProposeCreateAsync(string key, string name, Guid firstEntitlementId, Guid secondEntitlementId, string reason, CancellationToken cancellationToken)
    {
        var actor = Actor();
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        SodChangeRequest proposed;
        try
        {
            await RequireAsync(AccessActions.SodManage, cancellationToken).ConfigureAwait(false);
            var content = SodRuleContent.Create(key, name, firstEntitlementId, secondEntitlementId);
            await RequireFreeAsync(content, cancellationToken).ConfigureAwait(false);
            if (await db.SodRequests.AnyAsync(r => r.State == ProposedState && (r.Key == content.Key || (r.FirstEntitlementId == content.FirstEntitlementId && r.SecondEntitlementId == content.SecondEntitlementId)), cancellationToken).ConfigureAwait(false))
            {
                throw new PolicyChangeRefusedException(PolicyChangeRefusal.AlreadyPending);
            }

            await RequireEntitlementsAsync(content, cancellationToken).ConfigureAwait(false);
            proposed = SodChangeRequest.ProposeCreate(Guid.CreateVersion7(), Guid.CreateVersion7(), content, actor, reason, Now());
        }
        catch (PolicyChangeRefusedException refusal)
        {
            await RefuseAsync(tx, null, "propose", refusal, null, cancellationToken).ConfigureAwait(false);
            throw;
        }

        return await AddAsync(tx, proposed, cancellationToken).ConfigureAwait(false);
    }

    public async Task<SodChangeRequestView> ProposeRetirementAsync(Guid ruleId, string reason, CancellationToken cancellationToken)
    {
        var actor = Actor();
        var rule = await db.SodRules.AsNoTracking().SingleOrDefaultAsync(r => r.Id == ruleId, cancellationToken).ConfigureAwait(false) ?? throw new PolicyChangeNotFoundException();
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        SodChangeRequest proposed;
        try
        {
            await RequireAsync(AccessActions.SodManage, cancellationToken).ConfigureAwait(false);
            if (await db.SodRequests.AnyAsync(r => r.State == ProposedState && r.RuleId == ruleId, cancellationToken).ConfigureAwait(false))
            {
                throw new PolicyChangeRefusedException(PolicyChangeRefusal.AlreadyPending);
            }

            proposed = SodChangeRequest.ProposeRetire(Guid.CreateVersion7(), rule, actor, reason, Now());
        }
        catch (PolicyChangeRefusedException refusal)
        {
            await RefuseAsync(tx, ruleId, "propose_retirement", refusal, null, cancellationToken).ConfigureAwait(false);
            throw;
        }

        return await AddAsync(tx, proposed, cancellationToken).ConfigureAwait(false);
    }

    public async Task<SodChangeRequestView?> ReviewAsync(Guid requestId, CancellationToken cancellationToken)
    {
        await RequireAsync(AccessActions.SodRead, cancellationToken).ConfigureAwait(false);
        var row = await db.SodRequests.AsNoTracking().SingleOrDefaultAsync(r => r.Id == requestId, cancellationToken).ConfigureAwait(false);
        return row is null ? null : View(Restore(row));
    }

    public async Task<SodApprovalView> ApproveAsync(Guid requestId, string reviewedContentHash, string? reason, CancellationToken cancellationToken)
    {
        var actor = Actor();
        var row = await LoadRequestAsync(requestId, cancellationToken).ConfigureAwait(false);
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        SodChangeRequest request;
        SodRule rule;
        bool created;
        try
        {
            request = Restore(row);
            request.RequireDecider(actor);
            await RequireAsync(AccessActions.SodApprove, cancellationToken).ConfigureAwait(false);
            await RequirePersonAsync(request.Maker, AccessActions.SodManage, PolicyChangeRefusal.MakerNoLongerAllowed, cancellationToken).ConfigureAwait(false);
            if (!string.Equals(reviewedContentHash, request.ContentHash, StringComparison.Ordinal))
            {
                throw new PolicyChangeRefusedException(PolicyChangeRefusal.DraftChanged);
            }

            created = request.Kind == PolicyChangeKind.Publish;
            if (created)
            {
                await RequireFreeAsync(request.Content, cancellationToken).ConfigureAwait(false);
                await RequireEntitlementsAsync(request.Content, cancellationToken).ConfigureAwait(false);
                rule = request.ApproveCreate(actor, reason, Now());
            }
            else
            {
                rule = await db.SodRules.SingleOrDefaultAsync(r => r.Id == request.RuleId, cancellationToken).ConfigureAwait(false)
                    ?? throw new PolicyChangeRefusedException(PolicyChangeRefusal.InvalidRecord);
                request.ApproveRetire(actor, reason, rule, Now());
            }
        }
        catch (PolicyChangeRefusedException refusal)
        {
            await RefuseAsync(tx, row.RuleId, "approve", refusal, requestId, cancellationToken).ConfigureAwait(false);
            throw;
        }

        // The request is saved approved before the rule changes: the database lets a rule be written or retired only by an
        // approved request that names it.
        Apply(row, request);
        if (created)
        {
            await SaveAsync(cancellationToken).ConfigureAwait(false);
            db.SodRules.Add(rule);
            await SaveAsync(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await db.SaveVersionsInOrderAsync(rule, SaveAsync, cancellationToken).ConfigureAwait(false);
        }

        var affected = created ? await AffectedPoliciesAsync(rule.Content, cancellationToken).ConfigureAwait(false) : [];
        await audit.AppendAsync(
            tx.GetDbTransaction(),
            Event(PolicyChangeAuditActions.SodApproved, rule.Id, AuditOutcome.Succeeded, request.DecisionReason,
                [.. RequestFields(request), Field("affectedPolicies", affected.Count == 0 ? "none" : string.Join(',', affected))]),
            cancellationToken).ConfigureAwait(false);
        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new SodApprovalView(View(request), affected);
    }

    public Task<SodChangeRequestView> RejectAsync(Guid requestId, string reason, CancellationToken cancellationToken) =>
        DecideAsync(requestId, "reject", PolicyChangeAuditActions.SodRejected, async (request, actor) =>
        {
            request.RequireDecider(actor);
            await RequireAsync(AccessActions.SodApprove, cancellationToken).ConfigureAwait(false);
            request.Reject(actor, reason, Now());
        }, cancellationToken);

    public Task<SodChangeRequestView> WithdrawAsync(Guid requestId, string? reason, CancellationToken cancellationToken) =>
        DecideAsync(requestId, "withdraw", PolicyChangeAuditActions.SodWithdrawn, async (request, actor) =>
        {
            await RequireAsync(AccessActions.SodManage, cancellationToken).ConfigureAwait(false);
            request.Withdraw(actor, reason, Now());
        }, cancellationToken);

    /// <summary>Keys of active birthright policies that grant both entitlements of the rule.</summary>
    private async Task<IReadOnlyList<string>> AffectedPoliciesAsync(SodRuleContent content, CancellationToken cancellationToken)
    {
        var active = await db.BirthrightVersions.AsNoTracking()
            .Where(v => v.State == BirthrightVersionState.Active)
            .Join(db.BirthrightPolicies.AsNoTracking(), v => v.PolicyId, p => p.Id, (v, p) => new { p.Key, Version = v })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var keys = new List<string>();
        foreach (var item in active.OrderBy(a => a.Key, StringComparer.Ordinal))
        {
            IReadOnlyList<BirthrightGrant> grants;
            try
            {
                grants = item.Version.ToDocument().Grants;
            }
            catch (PolicyChangeRefusedException)
            {
                // A damaged policy is held by the directory anyway; it can't grant anything to affect.
                continue;
            }

            var ids = grants.Select(g => g.EntitlementId).ToHashSet();
            if (ids.Contains(content.FirstEntitlementId) && ids.Contains(content.SecondEntitlementId))
            {
                keys.Add(item.Key);
            }
        }

        return keys;
    }

    private async Task RequireFreeAsync(SodRuleContent content, CancellationToken cancellationToken)
    {
        if (await db.SodRules.AnyAsync(r => r.Key == content.Key, cancellationToken).ConfigureAwait(false))
        {
            throw new PolicyChangeRefusedException(PolicyChangeRefusal.KeyTaken);
        }

        if (await db.SodRules.AnyAsync(r => r.State == SodRuleState.Active && r.FirstEntitlementId == content.FirstEntitlementId && r.SecondEntitlementId == content.SecondEntitlementId, cancellationToken).ConfigureAwait(false))
        {
            throw new PolicyChangeRefusedException(PolicyChangeRefusal.PairTaken);
        }
    }

    private async Task RequireEntitlementsAsync(SodRuleContent content, CancellationToken cancellationToken)
    {
        foreach (var id in new[] { content.FirstEntitlementId, content.SecondEntitlementId })
        {
            if (await entitlements.FindRequestableAsync(id, cancellationToken).ConfigureAwait(false) is null)
            {
                throw new PolicyChangeRefusedException(PolicyChangeRefusal.EntitlementUnavailable);
            }
        }
    }

    private async Task<SodChangeRequestView> AddAsync(IDbContextTransaction tx, SodChangeRequest proposed, CancellationToken cancellationToken)
    {
        db.SodRequests.Add(new SodChangeRequestRow
        {
            Id = proposed.Id,
            Kind = proposed.Kind.ToString(),
            RuleId = proposed.RuleId,
            Key = proposed.Content.Key,
            Name = proposed.Content.Name,
            FirstEntitlementId = proposed.Content.FirstEntitlementId,
            SecondEntitlementId = proposed.Content.SecondEntitlementId,
            ContentHash = proposed.ContentHash,
            Maker = proposed.Maker,
            Reason = proposed.Reason,
            ProposedAtUtc = proposed.ProposedAtUtc,
            State = proposed.State.ToString(),
        });
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        await audit.AppendAsync(tx.GetDbTransaction(), Event(PolicyChangeAuditActions.SodProposed, proposed.RuleId, AuditOutcome.Succeeded, proposed.Reason, [.. RequestFields(proposed)]), cancellationToken).ConfigureAwait(false);
        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        return View(proposed);
    }

    private async Task<SodChangeRequestView> DecideAsync(Guid requestId, string step, string action, Func<SodChangeRequest, string, Task> decide, CancellationToken cancellationToken)
    {
        var actor = Actor();
        var row = await LoadRequestAsync(requestId, cancellationToken).ConfigureAwait(false);
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        SodChangeRequest request;
        try
        {
            request = Restore(row);
            await decide(request, actor).ConfigureAwait(false);
        }
        catch (PolicyChangeRefusedException refusal)
        {
            await RefuseAsync(tx, row.RuleId, step, refusal, requestId, cancellationToken).ConfigureAwait(false);
            throw;
        }

        Apply(row, request);
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        await audit.AppendAsync(tx.GetDbTransaction(), Event(action, row.RuleId, AuditOutcome.Succeeded, request.DecisionReason, [.. RequestFields(request)]), cancellationToken).ConfigureAwait(false);
        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        return View(request);
    }

    private static SodChangeRequest Restore(SodChangeRequestRow row) => SodChangeRequest.Restore(
        row.Id, row.Kind switch { nameof(PolicyChangeKind.Publish) => PolicyChangeKind.Publish, nameof(PolicyChangeKind.Retire) => PolicyChangeKind.Retire, _ => 0 },
        row.RuleId, row.Key, row.Name, row.FirstEntitlementId, row.SecondEntitlementId, row.ContentHash, row.Maker, row.Reason, row.ProposedAtUtc,
        PolicyChanges.ParseState(row.State), row.Checker, row.DecisionReason, row.DecidedAtUtc);

    private static void Apply(SodChangeRequestRow row, SodChangeRequest request)
    {
        row.State = request.State.ToString();
        row.Checker = request.Checker;
        row.DecisionReason = request.DecisionReason;
        row.DecidedAtUtc = request.DecidedAtUtc;
    }

    private DateTimeOffset Now() => UtcMicrosecondConverter.TruncateToMicroseconds(clock.GetUtcNow());

    private Task RequireAsync(string action, CancellationToken cancellationToken) => RequirePersonAsync(Actor(), action, PolicyChangeRefusal.NotAllowed, cancellationToken);

    private async Task RequirePersonAsync(string person, string action, PolicyChangeRefusal refusal, CancellationToken cancellationToken)
    {
        if (!await permissions.CanAsync(person, action, cancellationToken).ConfigureAwait(false))
        {
            throw new PolicyChangeRefusedException(refusal);
        }
    }

    private string Actor() =>
        actorAccessor.CurrentActor is { Length: > 0 } actor ? actor : throw new PolicyChangeRefusedException(PolicyChangeRefusal.NotAllowed);

    private async Task<SodChangeRequestRow> LoadRequestAsync(Guid id, CancellationToken cancellationToken) =>
        await db.SodRequests.SingleOrDefaultAsync(r => r.Id == id, cancellationToken).ConfigureAwait(false) ?? throw new PolicyChangeNotFoundException();

    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException || databaseProvider.IsUniqueViolation(ex) || databaseProvider.IsConcurrencyFailure(ex))
        {
            throw new PolicyChangeConflictException("The SoD rule or its request was changed by someone else; reload it and try again.", ex);
        }
    }

    private async Task RefuseAsync(IDbContextTransaction tx, Guid? ruleId, string step, PolicyChangeRefusedException refusal, Guid? requestId, CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        List<AuditPayloadField> payload = [Field("step", step), Field("refusal", (refusal.Refusal ?? PolicyChangeRefusal.InvalidRecord).ToString())];
        if (requestId is { } id)
        {
            payload.Add(Field("requestId", id.ToString()));
        }

        await audit.AppendAsync(tx.GetDbTransaction(), Event(PolicyChangeAuditActions.SodRefused, ruleId, AuditOutcome.Denied, null, [.. payload]), cancellationToken).ConfigureAwait(false);
        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private static List<AuditPayloadField> RequestFields(SodChangeRequest request) =>
    [
        Field("requestId", request.Id.ToString()),
        Field("kind", request.Kind.ToString()),
        Field("key", request.Content.Key),
        Field("name", request.Content.Name),
        Field("firstEntitlementId", request.Content.FirstEntitlementId.ToString()),
        Field("secondEntitlementId", request.Content.SecondEntitlementId.ToString()),
        Field("contentHash", request.ContentHash),
        Field("maker", request.Maker),
        Field("state", request.State.ToString()),
    ];

    private AuditEventRecord Event(string action, Guid? targetId, AuditOutcome outcome, string? reason, AuditPayloadField[] payload) => new()
    {
        Action = action,
        TargetType = PolicyChangeAuditActions.SodTarget,
        TargetId = targetId?.ToString(),
        Outcome = outcome,
        OccurredAtUtc = Now(),
        CorrelationId = Activity.Current?.TraceId.ToHexString() ?? Guid.NewGuid().ToString("N"),
        Reason = reason,
        Payload = payload,
    };

    private static AuditPayloadField Field(string name, string value) => new(name, value, AuditFieldClass.Plain);

    private static SodRuleView View(SodRule r) => new(r.Id, r.Key, r.Name, r.FirstEntitlementId, r.SecondEntitlementId, r.ContentHash, r.State.ToString());

    private static SodChangeRequestView View(SodChangeRequest r) => new(
        r.Id, r.Kind == PolicyChangeKind.Publish ? "Create" : "Retire", r.RuleId, r.Content.Key, r.Content.Name, r.Content.FirstEntitlementId, r.Content.SecondEntitlementId,
        r.ContentHash, r.Maker, r.Reason, r.ProposedAtUtc, r.State.ToString(), r.Checker, r.DecisionReason, r.DecidedAtUtc);
}

/// <summary>The active SoD rules for other modules (DL-112): pairs both of whose entitlements are in the given set.</summary>
public sealed class SodRuleDirectory(PolicyDbContext db) : ISodRules
{
    public async Task<IReadOnlyList<SodConflict>> FindConflictsAsync(IReadOnlyCollection<Guid> entitlementIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entitlementIds);
        if (entitlementIds.Count > ISodRules.MaxEntitlements)
        {
            throw new ArgumentException($"At most {ISodRules.MaxEntitlements} entitlements can be checked at once.", nameof(entitlementIds));
        }

        var rules = await SodConflictQuery.ActiveAsync(db, entitlementIds, cancellationToken).ConfigureAwait(false);
        return [.. rules.Select(r => new SodConflict(r.Id, r.Key, r.ContentHash, r.FirstEntitlementId, r.SecondEntitlementId))];
    }
}
