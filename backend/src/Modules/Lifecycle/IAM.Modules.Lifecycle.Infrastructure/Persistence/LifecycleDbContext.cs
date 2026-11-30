using IAM.BuildingBlocks.Persistence;
using IAM.Modules.Lifecycle.Domain.HrEvents;
using IAM.Modules.Lifecycle.Domain.Plans;
using Microsoft.EntityFrameworkCore;

namespace IAM.Modules.Lifecycle.Infrastructure.Persistence;

/// <summary>
/// Lifecycle module DbContext, schema <c>lifecycle</c> (ADR-0011, ADR-0017). Stage 10 slice 1 adds the HR event log and the module's
/// outbox (DL-111, ADR-0006). An event is decided once and never deleted: hand-written triggers in the HrEvents migrations refuse
/// anything else.
/// </summary>
public sealed class LifecycleDbContext(DbContextOptions<LifecycleDbContext> options) : IamDbContext(options)
{
    public const string SchemaName = "lifecycle";

    public override string Schema => SchemaName;

    public DbSet<HrEvent> HrEvents => Set<HrEvent>();

    public DbSet<OutboxMessageRow> Outbox => Set<OutboxMessageRow>();

    public DbSet<AnonymisedEmployee> AnonymisedEmployees => Set<AnonymisedEmployee>();

    public DbSet<JoinerPlan> JoinerPlans => Set<JoinerPlan>();

    public DbSet<JoinerPlanItem> JoinerPlanItems => Set<JoinerPlanItem>();

    public DbSet<InboxMessageRow> Inbox => Set<InboxMessageRow>();

    protected override void ConfigureModel(ModelBuilder modelBuilder)
    {
        var hrEvent = modelBuilder.Entity<HrEvent>();
        hrEvent.ToTable("HrEvent", t => t.HasTrigger("TR_HrEvent_DecidedOnce"));
        hrEvent.HasKey(x => x.Id);
        hrEvent.Property(x => x.Source).IsRequired().IsCode(HrEventRules.SourceMaxLength);
        hrEvent.Property(x => x.SourceEventId).IsRequired().IsCode(HrEventRules.EventIdMaxLength);
        hrEvent.Property(x => x.Kind).IsRequired().IsCode(HrEventRules.KindMaxLength);
        hrEvent.Property(x => x.EmployeeId).IsCode(HrEventRules.EmployeeIdMaxLength);
        hrEvent.Property(x => x.ContentHash).IsRequired().IsCode(64).IsFixedLength();
        hrEvent.Property(x => x.ContentKeyId).IsCode(HrEventRules.KeyIdMaxLength);
        hrEvent.Property(x => x.State).HasConversion<string>().IsRequired().IsCode(16);
        hrEvent.Property(x => x.Code).IsCode(HrEventRules.CodeMaxLength);
        hrEvent.Property(x => x.CorrelationId).IsRequired().IsCode(32).IsFixedLength();
        hrEvent.HasIndex(x => new { x.Source, x.SourceEventId }).IsUnique();
        hrEvent.HasIndex(x => new { x.State, x.ReceivedAtUtc });
        hrEvent.HasIndex(x => new { x.Source, x.EmployeeId });
        hrEvent.HasIndex(x => x.PersonId);

        // DL-113: who Identity anonymised, as a keyed marker only; one row per person, never changed.
        var anonymised = modelBuilder.Entity<AnonymisedEmployee>();
        anonymised.ToTable("AnonymisedEmployee", t => t.HasTrigger("TR_AnonymisedEmployee_AppendOnly"));
        anonymised.IsAppendOnly();
        anonymised.HasKey(x => x.Id);
        anonymised.Property(x => x.Source).IsRequired().IsCode(HrEventRules.SourceMaxLength);
        anonymised.Property(x => x.Marker).IsRequired().IsCode(64).IsFixedLength();
        anonymised.Property(x => x.KeyId).IsRequired().IsCode(HrEventRules.KeyIdMaxLength);
        anonymised.HasIndex(x => x.PersonId).IsUnique();
        anonymised.HasIndex(x => new { x.Source, x.Marker }).IsUnique();

        // DL-114: joiner plans and their items, written once with the inbox row of the message that caused them; never changed.
        var plan = modelBuilder.Entity<JoinerPlan>();
        plan.ToTable("JoinerPlan", t => t.HasTrigger("TR_JoinerPlan_AppendOnly"));
        plan.IsAppendOnly();
        plan.HasKey(x => x.Id);
        plan.Property(x => x.Source).IsRequired().IsCode(HrEventRules.SourceMaxLength);
        plan.Property(x => x.SourceEventId).IsRequired().IsCode(HrEventRules.EventIdMaxLength);
        plan.Property(x => x.CorrelationId).IsRequired().IsCode(32).IsFixedLength();
        plan.Property(x => x.Outcome).IsRequired().IsCode(32);
        plan.HasIndex(x => x.HrEventId).IsUnique();
        plan.HasIndex(x => x.PersonId);
        plan.HasOne<HrEvent>().WithMany().HasForeignKey(x => x.HrEventId).OnDelete(DeleteBehavior.Restrict);
        plan.HasMany(x => x.Items).WithOne().HasForeignKey(x => x.PlanId).OnDelete(DeleteBehavior.Restrict);
        plan.Navigation(x => x.Items).UsePropertyAccessMode(PropertyAccessMode.Field);

        var item = modelBuilder.Entity<JoinerPlanItem>();
        item.ToTable("JoinerPlanItem", t => t.HasTrigger("TR_JoinerPlanItem_AppendOnly"));
        item.IsAppendOnly();
        item.HasKey(x => x.Id);
        item.Property(x => x.PolicyKey).IsRequired().IsCode(64);
        item.Property(x => x.PolicyContentHash).IsRequired().IsCode(64).IsFixedLength();
        item.Property(x => x.PolicyCompiledHash).IsRequired().IsCode(64).IsFixedLength();
        item.Property(x => x.EntitlementContentHash).IsCode(64).IsFixedLength();
        item.Property(x => x.Classification).IsRequired().IsCode(32);
        item.Property(x => x.Reason).IsCode(32);
        item.Property(x => x.SodRuleContentHash).IsCode(64).IsFixedLength();
        item.Property(x => x.Evidence).IsRequired();
        item.HasIndex(x => new { x.Classification, x.ProvisionFrom });

        modelBuilder.ConfigureOutbox("TR_OutboxMessage_Guarded");
        modelBuilder.ConfigureInbox("TR_InboxMessage_AppendOnly");
    }
}
