using IAM.BuildingBlocks.Persistence;
using IAM.Modules.Lifecycle.Domain.HrEvents;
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

        modelBuilder.ConfigureOutbox("TR_OutboxMessage_Guarded");
    }
}
