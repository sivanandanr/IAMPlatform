using System.Diagnostics;
using System.Globalization;
using IAM.BuildingBlocks.Persistence;
using IAM.BuildingBlocks.Security;
using IAM.Modules.Administration.Contracts;
using IAM.Modules.Audit.Contracts;
using IAM.Modules.Catalog.Contracts;
using IAM.Modules.Identity.Contracts;
using IAM.Modules.Policy.Application.Changes;
using IAM.Modules.Policy.Contracts;
using IAM.Modules.Policy.Domain.Birthright;
using IAM.Modules.Policy.Domain.Changes;
using IAM.Modules.Policy.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace IAM.Modules.Policy.Infrastructure.Birthright;

/// <summary>
/// Previews a birthright policy's draft before it is approved (DL-114, IAM-FR-001G): the draft is evaluated against recorded people who
/// aren't anonymised (at most <see cref="IPersonDirectory.MaxListed"/>), exactly as a joiner plan would classify its grants, and only
/// counts by classification and reason come back. Never a person's id, employee id or value. Audited.
/// </summary>
public sealed class BirthrightPreviewService(
    PolicyDbContext db,
    BirthrightCompiler compiler,
    BirthrightEvaluator evaluator,
    IPersonDirectory people,
    IPermissionEvaluator permissions,
    IAuditActorAccessor actorAccessor,
    IAuditWriter audit,
    TimeProvider clock) : IBirthrightPreview
{
    public const string PreviewedAction = "policy.birthright.previewed";

    public async Task<BirthrightPreviewView> PreviewAsync(Guid policyId, CancellationToken cancellationToken)
    {
        var actor = actorAccessor.CurrentActor is { Length: > 0 } a ? a : throw new PolicyChangeRefusedException(PolicyChangeRefusal.NotAllowed);
        if (!await permissions.CanAsync(actor, AccessActions.BirthrightRead, cancellationToken).ConfigureAwait(false))
        {
            throw new PolicyChangeRefusedException(PolicyChangeRefusal.NotAllowed);
        }

        var policy = await db.BirthrightPolicies.AsNoTracking().Include(p => p.Versions.Where(v => v.State == BirthrightVersionState.Draft))
            .SingleOrDefaultAsync(p => p.Id == policyId, cancellationToken).ConfigureAwait(false) ?? throw new PolicyChangeNotFoundException();
        var draft = policy.CurrentDraft ?? throw new PolicyChangeRefusedException(PolicyChangeRefusal.NoDraft);
        var compiled = await compiler.CompileAsync(draft.Id, draft.ToDocument(), cancellationToken).ConfigureAwait(false);
        var reference = new BirthrightEvaluator.PolicyRef(policy.Id, policy.Key, draft.Id, draft.VersionNumber, draft.ContentHash, draft.CompiledHash);

        var now = UtcMicrosecondConverter.TruncateToMicroseconds(clock.GetUtcNow());
        var population = await people.ListAsync(IPersonDirectory.MaxListed, cancellationToken).ConfigureAwait(false);
        var cache = new Dictionary<Guid, RequestableEntitlement?>();
        var counts = new Dictionary<(string Classification, string? Reason), int>();
        foreach (var person in population)
        {
            var facts = person.Values.Where(v => v.Current).Select(v => new JoinerFact(v.AttributeId, v.Value, v.SynchronizedAtUtc)).ToList();
            var decisions = await evaluator.ClassifyAsync(reference, compiled, BirthrightEvaluator.Snapshot(facts), now, cache, cancellationToken).ConfigureAwait(false);
            foreach (var decision in await evaluator.ApplySodAsync(decisions, cancellationToken).ConfigureAwait(false))
            {
                counts[(decision.Classification, decision.Reason)] = counts.GetValueOrDefault((decision.Classification, decision.Reason)) + 1;
            }
        }

        var view = new BirthrightPreviewView(
            policy.Id, draft.VersionNumber, draft.ContentHash, population.Count, population.Count >= IPersonDirectory.MaxListed,
            [.. counts.OrderBy(c => c.Key.Classification, StringComparer.Ordinal).ThenBy(c => c.Key.Reason, StringComparer.Ordinal)
                .Select(c => new BirthrightPreviewCount(c.Key.Classification, c.Key.Reason, c.Value))]);

        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await audit.AppendAsync(tx.GetDbTransaction(), new AuditEventRecord
        {
            Action = PreviewedAction,
            TargetType = PolicyChangeAuditActions.BirthrightTarget,
            TargetId = policy.Id.ToString(),
            Outcome = AuditOutcome.Succeeded,
            OccurredAtUtc = now,
            CorrelationId = Activity.Current?.TraceId.ToHexString() ?? Guid.NewGuid().ToString("N"),
            Payload =
            [
                new("versionNumber", draft.VersionNumber.ToString(CultureInfo.InvariantCulture), AuditFieldClass.Plain),
                new("contentHash", draft.ContentHash, AuditFieldClass.Plain),
                new("people", population.Count.ToString(CultureInfo.InvariantCulture), AuditFieldClass.Plain),
                new("counts", string.Join(',', view.Counts.Select(c => $"{c.Classification}/{c.Reason ?? "none"}={c.Count}")), AuditFieldClass.Plain),
            ],
        }, cancellationToken).ConfigureAwait(false);
        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        return view;
    }
}
