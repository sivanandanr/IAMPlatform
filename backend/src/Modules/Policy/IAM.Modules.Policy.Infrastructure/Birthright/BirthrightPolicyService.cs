using System.Diagnostics;
using System.Globalization;
using IAM.BuildingBlocks.Abstractions.SecondPerson;
using IAM.BuildingBlocks.Persistence;
using IAM.BuildingBlocks.Security;
using IAM.Modules.Administration.Contracts;
using IAM.Modules.Audit.Contracts;
using IAM.Modules.Policy.Application.Changes;
using IAM.Modules.Policy.Domain.Birthright;
using IAM.Modules.Policy.Domain.Changes;
using IAM.Modules.Policy.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace IAM.Modules.Policy.Infrastructure.Birthright;

/// <summary>
/// Birthright policy administration (DL-112). Each change and its audit event are saved in one transaction (ADR-0018); every
/// refused write, including a missing permission, is audited as denied with its code. The condition is compiled and the grants
/// checked against today's catalog and SoD rules on every save, proposal and approval.
/// </summary>
public sealed class BirthrightPolicyService(
    PolicyDbContext db,
    IAuditWriter audit,
    TimeProvider clock,
    IIamDatabaseProvider databaseProvider,
    IAuditActorAccessor actorAccessor,
    IPermissionEvaluator permissions,
    BirthrightCompiler compiler,
    BirthrightChecks checks) : IBirthrightPolicyAdministration
{
    private const string ProposedState = nameof(SecondPersonState.Proposed);

    public async Task<IReadOnlyList<BirthrightPolicySummary>> ListAsync(CancellationToken cancellationToken)
    {
        await RequireAsync(AccessActions.BirthrightRead, cancellationToken).ConfigureAwait(false);
        var policies = await db.BirthrightPolicies.AsNoTracking()
            .Include(p => p.Versions.Where(v => v.State == BirthrightVersionState.Draft || v.State == BirthrightVersionState.Active || v.State == BirthrightVersionState.Retired))
            .OrderBy(p => p.Key)
            .Take(IBirthrightPolicyAdministration.MaxListed)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return [.. policies.Select(p => new BirthrightPolicySummary(
            p.Id, p.Key, p.CurrentActive?.VersionNumber, p.CurrentDraft?.VersionNumber, p.CurrentActive is null && p.Versions.Any(v => v.State == BirthrightVersionState.Retired)))];
    }

    public async Task<BirthrightPolicyView?> FindAsync(Guid policyId, CancellationToken cancellationToken)
    {
        await RequireAsync(AccessActions.BirthrightRead, cancellationToken).ConfigureAwait(false);
        var policy = await LoadAsync(policyId, cancellationToken).ConfigureAwait(false);
        return policy is null ? null : View(policy);
    }

    public async Task<BirthrightPolicyView> CreateAsync(string key, string document, CancellationToken cancellationToken)
    {
        var actor = Actor();
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        BirthrightPolicy policy;
        try
        {
            await RequireAsync(AccessActions.BirthrightManage, cancellationToken).ConfigureAwait(false);
            var parsed = BirthrightDocuments.Parse(document);
            var compiled = await compiler.CompileAsync(BirthrightCompiler.HashVersion, parsed, cancellationToken).ConfigureAwait(false);
            await checks.RequireValidAsync(parsed, cancellationToken).ConfigureAwait(false);
            if (await db.BirthrightPolicies.AnyAsync(p => p.Key == key, cancellationToken).ConfigureAwait(false))
            {
                throw new PolicyChangeRefusedException(PolicyChangeRefusal.KeyTaken);
            }

            policy = BirthrightPolicy.Create(key, parsed, compiled.Policy.ContentHash, actor);
        }
        catch (PolicyChangeRefusedException refusal)
        {
            await RefuseAsync(tx, null, "create", refusal, null, cancellationToken).ConfigureAwait(false);
            throw;
        }

        db.BirthrightPolicies.Add(policy);
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        await audit.AppendAsync(tx.GetDbTransaction(), VersionRecord(PolicyChangeAuditActions.BirthrightDraftSet, policy, policy.CurrentDraft!, null, null), cancellationToken).ConfigureAwait(false);
        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        return View(policy);
    }

    public async Task<BirthrightPolicyView> SetDraftAsync(Guid policyId, long? expectedConcurrencyVersion, string document, CancellationToken cancellationToken)
    {
        var actor = Actor();
        var policy = await LoadAsync(policyId, cancellationToken).ConfigureAwait(false) ?? throw new PolicyChangeNotFoundException();
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        bool changed;
        try
        {
            await RequireAsync(AccessActions.BirthrightManage, cancellationToken).ConfigureAwait(false);
            if (db.Entry(policy).Property<long>(AuditColumns.Version).CurrentValue != expectedConcurrencyVersion)
            {
                throw new PolicyChangeConflictException();
            }

            await RequireNothingPendingAsync(policy.Id, cancellationToken).ConfigureAwait(false);
            var parsed = BirthrightDocuments.Parse(document);
            var compiled = await compiler.CompileAsync(BirthrightCompiler.HashVersion, parsed, cancellationToken).ConfigureAwait(false);
            await checks.RequireValidAsync(parsed, cancellationToken).ConfigureAwait(false);
            var highest = await db.BirthrightVersions.Where(v => v.PolicyId == policy.Id).MaxAsync(v => v.VersionNumber, cancellationToken).ConfigureAwait(false);
            changed = policy.SetDraft(parsed, compiled.Policy.ContentHash, highest, actor);
            Touch(policy);
        }
        catch (PolicyChangeRefusedException refusal)
        {
            await RefuseAsync(tx, policy.Id, "set_draft", refusal, null, cancellationToken).ConfigureAwait(false);
            throw;
        }

        if (changed)
        {
            await SaveAsync(cancellationToken).ConfigureAwait(false);
            await audit.AppendAsync(tx.GetDbTransaction(), VersionRecord(PolicyChangeAuditActions.BirthrightDraftSet, policy, policy.CurrentDraft!, null, null), cancellationToken).ConfigureAwait(false);
            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        return View(policy);
    }

    public Task<BirthrightChangeRequestView> ProposeAsync(Guid policyId, string reason, CancellationToken cancellationToken) =>
        ProposeAsync(policyId, "propose", async (policy, actor) =>
        {
            var draft = policy.CurrentDraft ?? throw new PolicyChangeRefusedException(PolicyChangeRefusal.NoDraft);
            var document = draft.ToDocument();
            var compiled = await compiler.CompileAsync(BirthrightCompiler.HashVersion, document, cancellationToken).ConfigureAwait(false);
            if (!string.Equals(compiled.Policy.ContentHash, draft.CompiledHash, StringComparison.Ordinal))
            {
                throw new PolicyChangeRefusedException(PolicyChangeRefusal.AttributesChanged);
            }

            await checks.RequireValidAsync(document, cancellationToken).ConfigureAwait(false);
            return (BirthrightChangeRequest.ProposePublish(Guid.CreateVersion7(), policy, actor, reason, Now()), draft);
        }, cancellationToken);

    public Task<BirthrightChangeRequestView> ProposeRetirementAsync(Guid policyId, string reason, CancellationToken cancellationToken) =>
        ProposeAsync(policyId, "propose_retirement", (policy, actor) =>
        {
            var active = policy.CurrentActive ?? throw new PolicyChangeRefusedException(PolicyChangeRefusal.NotActive);
            return Task.FromResult((BirthrightChangeRequest.ProposeRetire(Guid.CreateVersion7(), policy, actor, reason, Now()), active));
        }, cancellationToken);

    public async Task<BirthrightChangeReview?> ReviewAsync(Guid requestId, CancellationToken cancellationToken)
    {
        await RequireAsync(AccessActions.BirthrightRead, cancellationToken).ConfigureAwait(false);
        var row = await db.BirthrightRequests.AsNoTracking().SingleOrDefaultAsync(r => r.Id == requestId, cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            return null;
        }

        var policy = await LoadAsync(row.PolicyId, cancellationToken).ConfigureAwait(false) ?? throw new PolicyChangeRefusedException(PolicyChangeRefusal.InvalidRecord);
        var request = Restore(row);
        var named = request.Kind == PolicyChangeKind.Publish ? policy.CurrentDraft : policy.CurrentActive;
        var current = named is not null && named.Id == row.VersionId && string.Equals(named.ContentHash, row.ContentHash, StringComparison.Ordinal);
        return new BirthrightChangeReview(View(request), current ? View(named!) : null);
    }

    public async Task<BirthrightChangeRequestView> ApproveAsync(Guid requestId, string reviewedContentHash, string? reason, CancellationToken cancellationToken)
    {
        var actor = Actor();
        var row = await LoadRequestAsync(requestId, cancellationToken).ConfigureAwait(false);
        var policy = await LoadAsync(row.PolicyId, cancellationToken).ConfigureAwait(false) ?? throw new PolicyChangeRefusedException(PolicyChangeRefusal.InvalidRecord);
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        BirthrightChangeRequest request;
        BirthrightPolicyVersion version;
        try
        {
            request = Restore(row);
            request.RequireDecider(actor);
            await RequireAsync(AccessActions.BirthrightApprove, cancellationToken).ConfigureAwait(false);
            await RequirePersonAsync(request.Maker, AccessActions.BirthrightManage, PolicyChangeRefusal.MakerNoLongerAllowed, cancellationToken).ConfigureAwait(false);
            version = (request.Kind == PolicyChangeKind.Publish ? policy.CurrentDraft : policy.CurrentActive)
                ?? throw new PolicyChangeRefusedException(request.Kind == PolicyChangeKind.Publish ? PolicyChangeRefusal.NoDraft : PolicyChangeRefusal.NotActive);
            if (string.Equals(db.Entry(version).Property<string>(AuditColumns.CreatedBy).CurrentValue, actor, StringComparison.Ordinal))
            {
                throw new PolicyChangeRefusedException(PolicyChangeRefusal.MakerCannotDecide);
            }

            if (!string.Equals(reviewedContentHash, request.ContentHash, StringComparison.Ordinal))
            {
                throw new PolicyChangeRefusedException(PolicyChangeRefusal.DraftChanged);
            }

            string? compiledNow = null;
            if (request.Kind == PolicyChangeKind.Publish)
            {
                // Checked again against today's catalog and SoD rules: an attribute or entitlement changed since the proposal,
                // an entitlement now privileged or high risk, or a new conflict, can't be published.
                var document = version.ToDocument();
                compiledNow = (await compiler.CompileAsync(BirthrightCompiler.HashVersion, document, cancellationToken).ConfigureAwait(false)).Policy.ContentHash;
                await checks.RequireValidAsync(document, cancellationToken).ConfigureAwait(false);
            }

            request.Approve(actor, reason, policy, compiledNow, Now());
        }
        catch (PolicyChangeRefusedException refusal)
        {
            await RefuseAsync(tx, policy.Id, "approve", refusal, requestId, cancellationToken).ConfigureAwait(false);
            throw;
        }
        catch (PolicyDocumentRejectedException rejected)
        {
            // A condition the rules engine no longer accepts (an attribute's operators changed): refused, never approved.
            var refusal = new PolicyChangeRefusedException(PolicyChangeRefusal.AttributesChanged, rejected);
            await RefuseAsync(tx, policy.Id, "approve", refusal, requestId, cancellationToken).ConfigureAwait(false);
            throw refusal;
        }

        Apply(row, request);
        await db.SaveVersionsInOrderAsync(version, SaveAsync, cancellationToken).ConfigureAwait(false);
        await audit.AppendAsync(tx.GetDbTransaction(), VersionRecord(PolicyChangeAuditActions.BirthrightApproved, policy, version, request, request.DecisionReason), cancellationToken).ConfigureAwait(false);
        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        return View(request);
    }

    public Task<BirthrightChangeRequestView> RejectAsync(Guid requestId, string reason, CancellationToken cancellationToken) =>
        DecideAsync(requestId, "reject", PolicyChangeAuditActions.BirthrightRejected, async (request, actor) =>
        {
            request.RequireDecider(actor);
            await RequireAsync(AccessActions.BirthrightApprove, cancellationToken).ConfigureAwait(false);
            request.Reject(actor, reason, Now());
        }, cancellationToken);

    public Task<BirthrightChangeRequestView> WithdrawAsync(Guid requestId, string? reason, CancellationToken cancellationToken) =>
        DecideAsync(requestId, "withdraw", PolicyChangeAuditActions.BirthrightWithdrawn, async (request, actor) =>
        {
            await RequireAsync(AccessActions.BirthrightManage, cancellationToken).ConfigureAwait(false);
            request.Withdraw(actor, reason, Now());
        }, cancellationToken);

    private async Task<BirthrightChangeRequestView> ProposeAsync(
        Guid policyId, string step, Func<BirthrightPolicy, string, Task<(BirthrightChangeRequest Request, BirthrightPolicyVersion Version)>> propose, CancellationToken cancellationToken)
    {
        var actor = Actor();
        var policy = await LoadAsync(policyId, cancellationToken).ConfigureAwait(false) ?? throw new PolicyChangeNotFoundException();
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        BirthrightChangeRequest proposed;
        BirthrightPolicyVersion version;
        try
        {
            await RequireAsync(AccessActions.BirthrightManage, cancellationToken).ConfigureAwait(false);
            await RequireNothingPendingAsync(policy.Id, cancellationToken).ConfigureAwait(false);
            (proposed, version) = await propose(policy, actor).ConfigureAwait(false);
        }
        catch (PolicyChangeRefusedException refusal)
        {
            await RefuseAsync(tx, policy.Id, step, refusal, null, cancellationToken).ConfigureAwait(false);
            throw;
        }

        db.BirthrightRequests.Add(new BirthrightChangeRequestRow
        {
            Id = proposed.Id,
            PolicyId = proposed.PolicyId,
            Kind = proposed.Kind.ToString(),
            VersionId = proposed.VersionId,
            VersionNumber = proposed.VersionNumber,
            ContentHash = proposed.ContentHash,
            CompiledHash = proposed.CompiledHash,
            Maker = proposed.Maker,
            Reason = proposed.Reason,
            ProposedAtUtc = proposed.ProposedAtUtc,
            State = proposed.State.ToString(),
        });
        Touch(policy);
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        await audit.AppendAsync(tx.GetDbTransaction(), VersionRecord(PolicyChangeAuditActions.BirthrightProposed, policy, version, proposed, proposed.Reason), cancellationToken).ConfigureAwait(false);
        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        return View(proposed);
    }

    private async Task<BirthrightChangeRequestView> DecideAsync(Guid requestId, string step, string action, Func<BirthrightChangeRequest, string, Task> decide, CancellationToken cancellationToken)
    {
        var actor = Actor();
        var row = await LoadRequestAsync(requestId, cancellationToken).ConfigureAwait(false);
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        BirthrightChangeRequest request;
        try
        {
            request = Restore(row);
            await decide(request, actor).ConfigureAwait(false);
        }
        catch (PolicyChangeRefusedException refusal)
        {
            await RefuseAsync(tx, row.PolicyId, step, refusal, requestId, cancellationToken).ConfigureAwait(false);
            throw;
        }

        Apply(row, request);
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        await audit.AppendAsync(
            tx.GetDbTransaction(),
            Event(action, row.PolicyId, AuditOutcome.Succeeded, request.DecisionReason,
                Field("requestId", request.Id.ToString()), Field("kind", request.Kind.ToString()), Field("versionNumber", request.VersionNumber.ToString(CultureInfo.InvariantCulture)),
                Field("contentHash", request.ContentHash), Field("maker", request.Maker), Field("state", request.State.ToString())),
            cancellationToken).ConfigureAwait(false);
        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        return View(request);
    }

    private async Task RequireNothingPendingAsync(Guid policyId, CancellationToken cancellationToken)
    {
        if (await db.BirthrightRequests.AnyAsync(r => r.PolicyId == policyId && r.State == ProposedState, cancellationToken).ConfigureAwait(false))
        {
            throw new PolicyChangeRefusedException(PolicyChangeRefusal.AlreadyPending);
        }
    }

    private static BirthrightChangeRequest Restore(BirthrightChangeRequestRow row) => BirthrightChangeRequest.Restore(
        row.Id, row.PolicyId, row.Kind switch { nameof(PolicyChangeKind.Publish) => PolicyChangeKind.Publish, nameof(PolicyChangeKind.Retire) => PolicyChangeKind.Retire, _ => 0 },
        row.VersionId, row.VersionNumber, row.ContentHash, row.CompiledHash, row.Maker, row.Reason, row.ProposedAtUtc,
        PolicyChanges.ParseState(row.State), row.Checker, row.DecisionReason, row.DecidedAtUtc);

    private static void Apply(BirthrightChangeRequestRow row, BirthrightChangeRequest request)
    {
        row.State = request.State.ToString();
        row.Checker = request.Checker;
        row.DecisionReason = request.DecisionReason;
        row.DecidedAtUtc = request.DecidedAtUtc;
    }

    private DateTimeOffset Now() => UtcMicrosecondConverter.TruncateToMicroseconds(clock.GetUtcNow());

    /// <summary>Bumps the policy row's version: it serialises edits and proposals.</summary>
    private void Touch(BirthrightPolicy policy) => db.Entry(policy).Property(p => p.Key).IsModified = true;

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

    private async Task<BirthrightChangeRequestRow> LoadRequestAsync(Guid id, CancellationToken cancellationToken) =>
        await db.BirthrightRequests.SingleOrDefaultAsync(r => r.Id == id, cancellationToken).ConfigureAwait(false) ?? throw new PolicyChangeNotFoundException();

    private Task<BirthrightPolicy?> LoadAsync(Guid policyId, CancellationToken cancellationToken) =>
        db.BirthrightPolicies.Include(p => p.Versions.Where(v => v.State != BirthrightVersionState.Superseded))
            .SingleOrDefaultAsync(p => p.Id == policyId, cancellationToken);

    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException || databaseProvider.IsUniqueViolation(ex) || databaseProvider.IsConcurrencyFailure(ex))
        {
            throw new PolicyChangeConflictException("The birthright policy or its request was changed by someone else; reload it and try again.", ex);
        }
    }

    private async Task RefuseAsync(IDbContextTransaction tx, Guid? policyId, string step, PolicyChangeRefusedException refusal, Guid? requestId, CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        List<AuditPayloadField> payload = [Field("step", step), Field("refusal", (refusal.Refusal ?? PolicyChangeRefusal.InvalidRecord).ToString())];
        if (requestId is { } id)
        {
            payload.Add(Field("requestId", id.ToString()));
        }

        await audit.AppendAsync(tx.GetDbTransaction(), Event(PolicyChangeAuditActions.BirthrightRefused, policyId, AuditOutcome.Denied, null, [.. payload]), cancellationToken).ConfigureAwait(false);
        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The whole stored document is audited with each change: the trail alone shows every version's content (IAM-FR-001G).</summary>
    private AuditEventRecord VersionRecord(string action, BirthrightPolicy policy, BirthrightPolicyVersion version, BirthrightChangeRequest? request, string? reason)
    {
        List<AuditPayloadField> payload =
        [
            Field("key", policy.Key),
            Field("versionNumber", version.VersionNumber.ToString(CultureInfo.InvariantCulture)),
            Field("contentHash", version.ContentHash),
            Field("compiledHash", version.CompiledHash),
            Field("editedBy", version.EditedBy),
            Field("document", version.Document),
        ];
        if (request is not null)
        {
            payload.Add(Field("requestId", request.Id.ToString()));
            payload.Add(Field("kind", request.Kind.ToString()));
            payload.Add(Field("maker", request.Maker));
            payload.Add(Field("state", request.State.ToString()));
        }

        return Event(action, policy.Id, AuditOutcome.Succeeded, reason, [.. payload]);
    }

    private AuditEventRecord Event(string action, Guid? targetId, AuditOutcome outcome, string? reason, params AuditPayloadField[] payload) => new()
    {
        Action = action,
        TargetType = PolicyChangeAuditActions.BirthrightTarget,
        TargetId = targetId?.ToString(),
        Outcome = outcome,
        OccurredAtUtc = Now(),
        CorrelationId = Activity.Current?.TraceId.ToHexString() ?? Guid.NewGuid().ToString("N"),
        Reason = reason,
        Payload = payload,
    };

    private static AuditPayloadField Field(string name, string value) => new(name, value, AuditFieldClass.Plain);

    private static BirthrightChangeRequestView View(BirthrightChangeRequest r) => new(
        r.Id, r.PolicyId, r.Kind.ToString(), r.VersionNumber, r.ContentHash, r.CompiledHash, r.Maker, r.Reason, r.ProposedAtUtc, r.State.ToString(), r.Checker, r.DecisionReason, r.DecidedAtUtc);

    private BirthrightPolicyView View(BirthrightPolicy policy) => new(
        policy.Id,
        policy.Key,
        policy.CurrentActive is { } active ? View(active) : null,
        policy.CurrentDraft is { } draft ? View(draft) : null,
        policy.CurrentActive is null && policy.Versions.Where(v => v.State == BirthrightVersionState.Retired).MaxBy(v => v.VersionNumber) is { } retired ? View(retired) : null,
        db.Entry(policy).Property<long>(AuditColumns.Version).CurrentValue);

    private BirthrightVersionView View(BirthrightPolicyVersion version) => new(
        version.Id, version.VersionNumber, version.State.ToString(), version.Document, version.ContentHash, version.CompiledHash, version.EditedBy,
        db.Entry(version).Property<long>(AuditColumns.Version).CurrentValue);
}
