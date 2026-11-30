using System.Globalization;
using IAM.BuildingBlocks.Messaging;
using IAM.BuildingBlocks.Persistence;
using IAM.Modules.Audit.Contracts;
using IAM.Modules.Identity.Contracts;
using IAM.Modules.Lifecycle.Contracts;
using IAM.Modules.Lifecycle.Domain.HrEvents;
using IAM.Modules.Lifecycle.Domain.Plans;
using IAM.Modules.Lifecycle.Infrastructure.Persistence;
using IAM.Modules.Policy.Contracts;
using Microsoft.EntityFrameworkCore.Storage;

namespace IAM.Modules.Lifecycle.Infrastructure.Plans;

/// <summary>
/// The joiner plan settings (DL-114): <c>Lifecycle:JoinerPlan:LeadTimeDays</c>, how many days before the start date birthright grants
/// may be provisioned (0 to 30, default 3).
/// </summary>
public sealed record JoinerPlanSettings(int LeadTimeDays)
{
    public const string Section = "Lifecycle:JoinerPlan";

    public static JoinerPlanSettings Create(int? leadTimeDays)
    {
        var days = leadTimeDays ?? 3;
        return days is < 0 or > 30 ? throw new InvalidOperationException($"{Section}:LeadTimeDays must be 0 to 30 (DL-114).") : new JoinerPlanSettings(days);
    }
}

/// <summary>Audit action codes of joiner plans (DL-114).</summary>
public static class JoinerPlanAuditActions
{
    public const string Created = "lifecycle.joiner_plan.created";
    public const string Target = "lifecycle.joiner_plan";

    public static IReadOnlyList<string> All { get; } = [Created];
}

/// <summary>
/// Plans a recorded joiner's access (DL-114, ADR-0030 part 3) from <c>lifecycle.joiner.recorded</c>, at most once per message: reads the
/// person through Identity's directory, passes only values Identity marks current (DL-113), has the Policy module classify every
/// birthright grant, and saves the plan, its items and its audit record with the inbox row in one transaction. It grants nothing and
/// starts no workflow. A plan for an anonymised person holds no items.
/// </summary>
public sealed class JoinerPlanner(
    LifecycleDbContext db, IPersonDirectory people, IBirthrightEvaluator evaluator, IAuditWriter audit, IIamDatabaseProvider provider, TimeProvider clock, JoinerPlanSettings settings) : IMessageHandler
{
    public string ConsumerName => "lifecycle.joiner_plans";

    public string Source => LifecycleEvents.Source;

    public IReadOnlyList<string> MessageTypes => [JoinerRecorded.MessageType];

    public async Task<MessageOutcome> HandleAsync(MessageEnvelope envelope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        var joiner = MessageEnvelopes.Read<JoinerRecorded>(envelope);
        if (joiner.HrEventId == Guid.Empty || joiner.PersonId == Guid.Empty || !HrEventRules.IsSource(joiner.Source) || !HrEventRules.IsEventId(joiner.SourceEventId)
            || envelope.CorrelationId is not { Length: 32 } || !envelope.CorrelationId.All(char.IsAsciiHexDigitLower))
        {
            throw new InvalidMessageException("A joiner.recorded event needs its event and person ids, source, event id and correlation id.");
        }

        var person = await people.FindAsync(joiner.PersonId, cancellationToken).ConfigureAwait(false);
        if (person is null || !string.Equals(person.Source, joiner.Source, StringComparison.Ordinal))
        {
            throw new InvalidMessageException("The joiner's person doesn't exist in Identity for that source.");
        }

        var now = UtcMicrosecondConverter.TruncateToMicroseconds(clock.GetUtcNow());
        IReadOnlyList<BirthrightGrantDecision> decisions = [];
        if (!person.Anonymised)
        {
            // Only current values (DL-113): a value stored under an older attribute version counts as missing, so a rule needing it holds.
            var facts = person.Values.Where(v => v.Current).Select(v => new JoinerFact(v.AttributeId, v.Value, v.SynchronizedAtUtc)).ToList();
            decisions = await evaluator.EvaluateJoinerAsync(facts, now, cancellationToken).ConfigureAwait(false);
        }

        var plan = JoinerPlan.Create(
            Guid.CreateVersion7(), joiner.HrEventId, joiner.PersonId, joiner.Source, joiner.SourceEventId, envelope.CorrelationId, person.Anonymised, person.StartDate, settings.LeadTimeDays,
            [.. decisions.Select(d => new JoinerPlanItemData(
                d.PolicyId, d.PolicyKey, d.PolicyVersionId, d.PolicyVersionNumber, d.PolicyContentHash, d.PolicyCompiledHash,
                d.EntitlementId, d.EntitlementVersion, d.EntitlementContentHash, d.Classification, d.Reason, d.SodRuleId, d.SodRuleContentHash, d.EvidenceJson))],
            now);

        return await db.ReceiveOnceAsync(
            provider, ConsumerName, envelope, now,
            () => db.JoinerPlans.Add(plan),
            cancellationToken,
            (tx, ct) => audit.AppendAsync(tx.GetDbTransaction(), Record(plan, now), ct)).ConfigureAwait(false);
    }

    private static AuditEventRecord Record(JoinerPlan plan, DateTimeOffset now) => new()
    {
        Action = JoinerPlanAuditActions.Created,
        TargetType = JoinerPlanAuditActions.Target,
        TargetId = plan.Id.ToString(),
        Outcome = AuditOutcome.Succeeded,
        OccurredAtUtc = now,
        CorrelationId = plan.CorrelationId,
        Payload =
        [
            // Ids, codes and counts only: never the employee id or a value.
            Field("hrEventId", plan.HrEventId.ToString()),
            Field("personId", plan.PersonId.ToString()),
            Field("outcome", plan.Outcome),
            Field("leadTimeDays", plan.LeadTimeDays.ToString(CultureInfo.InvariantCulture)),
            .. JoinerPlanRules.Classifications.Select(c => Field(c, plan.Items.Count(i => i.Classification == c).ToString(CultureInfo.InvariantCulture))),
        ],
    };

    private static AuditPayloadField Field(string name, string value) => new(name, value, AuditFieldClass.Plain);
}
