using IAM.BuildingBlocks.Persistence;
using IAM.Modules.Identity.Domain.Attributes;
using IAM.Modules.Identity.Domain.People;
using Microsoft.EntityFrameworkCore;

namespace IAM.Modules.Identity.Infrastructure.Persistence;

/// <summary>
/// Identity module DbContext, schema <c>identity</c> (ADR-0017). S1-08 adds the shared attribute catalog
/// (ADR-0015, DL-005): <c>AttributeDefinition</c>, <c>AttributeDefinitionVersion</c> and
/// <c>AttributeDefinitionVersionOperator</c>; stage 2 adds <c>AttributePublishRequest</c> (DL-007, DL-064). Attribute values
/// and identity snapshots arrive later. Stage 10 slice 1 adds people from the HR source (DL-111).
/// </summary>
public sealed class IdentityDbContext(DbContextOptions<IdentityDbContext> options) : IamDbContext(options)
{
    public const string SchemaName = "identity";

    public override string Schema => SchemaName;

    public DbSet<AttributeDefinition> AttributeDefinitions => Set<AttributeDefinition>();

    public DbSet<AttributeDefinitionVersion> AttributeDefinitionVersions => Set<AttributeDefinitionVersion>();

    public DbSet<AttributePublishRequestRow> AttributePublishRequests => Set<AttributePublishRequestRow>();

    public DbSet<Person> People => Set<Person>();

    public DbSet<PersonAttributeValue> PersonAttributeValues => Set<PersonAttributeValue>();

    public DbSet<PersonAttributeHistory> PersonAttributeHistory => Set<PersonAttributeHistory>();

    public DbSet<PersonEvent> PersonEvents => Set<PersonEvent>();

    public DbSet<PersonAnonymisationRequestRow> PersonAnonymisationRequests => Set<PersonAnonymisationRequestRow>();

    public DbSet<PersonLinkRequestRow> PersonLinkRequests => Set<PersonLinkRequestRow>();

    public DbSet<PersonLinkEndRequestRow> PersonLinkEndRequests => Set<PersonLinkEndRequestRow>();

    protected override void ConfigureModel(ModelBuilder modelBuilder)
    {
        ConfigurePeople(modelBuilder);

        var definition = modelBuilder.Entity<AttributeDefinition>();
        // Immutability triggers are added by hand in the AttributeCatalog migrations (ADR-0015, IAM-WF-019). Declaring
        // them tells EF Core not to use OUTPUT without INTO on SQL Server, which triggers do not allow.
        definition.ToTable("AttributeDefinition", t => t.HasTrigger("TR_AttributeDefinition_KeyImmutable"));
        definition.HasKey(x => x.Id);
        definition.Property(x => x.Key).IsRequired().IsCode(AttributeRules.KeyMaxLength);
        definition.HasIndex(x => x.Key).IsUnique();
        definition.Ignore(x => x.CurrentDraft);
        definition.Ignore(x => x.CurrentPublished);
        definition.HasMany(x => x.Versions)
            .WithOne()
            .HasForeignKey(x => x.AttributeDefinitionId)
            .OnDelete(DeleteBehavior.Restrict);
        definition.Navigation(x => x.Versions).UsePropertyAccessMode(PropertyAccessMode.Field);

        var version = modelBuilder.Entity<AttributeDefinitionVersion>();
        version.ToTable("AttributeDefinitionVersion", t => t.HasTrigger("TR_AttributeDefinitionVersion_Immutable"));
        version.HasKey(x => x.Id);
        version.HasIndex(x => new { x.AttributeDefinitionId, x.VersionNumber }).IsUnique();
        version.Property(x => x.State).HasConversion<string>().IsRequired().IsCode(16);
        version.Property(x => x.DisplayName).IsRequired().HasMaxLength(AttributeRules.DisplayNameMaxLength);
        version.Property(x => x.DataType).HasConversion<string>().IsRequired().IsCode(16);
        version.Property(x => x.SubjectScope).HasConversion<string>().IsRequired().IsCode(16);
        version.Property(x => x.SourceSystem).IsRequired().IsCode(AttributeRules.SourceSystemMaxLength);
        version.Property(x => x.Sensitivity).HasConversion<string>().IsRequired().IsCode(16);
        version.Property(x => x.Normalization).HasConversion<string>().IsRequired().IsCode(32);
        version.Property(x => x.ContentHash).IsRequired().IsCode(AttributeRules.HashLength).IsFixedLength();

        // DL-064: a published or retired version names the approved request that published it; the database checks the
        // link and that the request was approved (hand-written in the AttributePublishing migrations).
        version.HasOne<AttributePublishRequestRow>().WithMany().HasForeignKey(x => x.PublishedByRequestId).OnDelete(DeleteBehavior.Restrict);
        version.Ignore(x => x.OperatorList);
        version.HasMany(x => x.Operators)
            .WithOne()
            .HasForeignKey(x => x.AttributeDefinitionVersionId)
            .OnDelete(DeleteBehavior.Cascade); // a draft's removed operators are deleted; triggers protect non-draft versions
        version.Navigation(x => x.Operators).UsePropertyAccessMode(PropertyAccessMode.Field);

        var request = modelBuilder.Entity<AttributePublishRequestRow>();
        request.ToTable("AttributePublishRequest", t => t.HasTrigger("TR_AttributePublishRequest_DecidedImmutable"));
        request.HasKey(x => x.Id);
        request.Property(x => x.ContentHash).IsRequired().IsCode(AttributeRules.HashLength).IsFixedLength();
        request.Property(x => x.Maker).IsRequired().IsCode(AuditColumns.ActorMaxLength);
        request.Property(x => x.Reason).IsRequired().HasMaxLength(1000);
        request.Property(x => x.State).IsRequired().IsCode(16);
        request.Property(x => x.Checker).IsCode(AuditColumns.ActorMaxLength);
        request.Property(x => x.DecisionReason).HasMaxLength(1000);
        request.HasOne<AttributeDefinition>().WithMany().HasForeignKey(x => x.AttributeDefinitionId).OnDelete(DeleteBehavior.Restrict);
        request.HasOne<AttributeDefinitionVersion>().WithMany().HasForeignKey(x => x.AttributeDefinitionVersionId).OnDelete(DeleteBehavior.Restrict);
        request.HasIndex(x => new { x.State, x.ProposedAtUtc });

        var op = modelBuilder.Entity<AttributeDefinitionVersionOperator>();
        op.ToTable("AttributeDefinitionVersionOperator", t => t.HasTrigger("TR_AttributeDefinitionVersionOperator_Immutable"));
        op.HasKey(x => new { x.AttributeDefinitionVersionId, x.Operator });
        op.Property(x => x.Operator).HasConversion<string>().IsRequired().IsCode(32);
    }

    /// <summary>
    /// People from the HR source (DL-111). The key (source, employee id) never changes and the history is append-only: hand-written
    /// triggers in the People migrations refuse it.
    /// </summary>
    private static void ConfigurePeople(ModelBuilder modelBuilder)
    {
        var person = modelBuilder.Entity<Person>();
        person.ToTable("Person", t => t.HasTrigger("TR_Person_KeyImmutable"));
        person.HasKey(x => x.Id);
        person.Property(x => x.Source).IsRequired().IsCode(PersonRules.SourceMaxLength);
        person.Property(x => x.EmployeeId).IsRequired().IsCode(PersonRules.EmployeeIdMaxLength);
        person.Property(x => x.LastSourceEventId).IsRequired().IsCode(PersonRules.EventIdMaxLength);
        person.HasIndex(x => new { x.Source, x.EmployeeId }).IsUnique();
        person.Ignore(x => x.IsAnonymised);
        person.HasOne<PersonAnonymisationRequestRow>().WithMany().HasForeignKey(x => x.AnonymisedByRequestId).OnDelete(DeleteBehavior.Restrict);

        var value = modelBuilder.Entity<PersonAttributeValue>();
        value.ToTable("PersonAttributeValue");
        value.HasKey(x => new { x.PersonId, x.AttributeDefinitionId });
        value.Property(x => x.Value).IsRequired().HasMaxLength(PersonRules.ValueMaxLength);
        value.Property(x => x.SourceEventId).IsRequired().IsCode(PersonRules.EventIdMaxLength);
        value.HasOne<Person>().WithMany().HasForeignKey(x => x.PersonId).OnDelete(DeleteBehavior.Restrict);
        value.HasOne<AttributeDefinition>().WithMany().HasForeignKey(x => x.AttributeDefinitionId).OnDelete(DeleteBehavior.Restrict);
        value.HasOne<AttributeDefinitionVersion>().WithMany().HasForeignKey(x => x.AttributeVersionId).OnDelete(DeleteBehavior.Restrict);

        var history = modelBuilder.Entity<PersonAttributeHistory>();
        history.ToTable("PersonAttributeHistory", t => t.HasTrigger("TR_PersonAttributeHistory_AppendOnly"));
        history.IsAppendOnly();
        history.HasKey(x => x.Id);
        history.Property(x => x.Value).HasMaxLength(PersonRules.ValueMaxLength);
        history.Property(x => x.SourceEventId).IsRequired().IsCode(PersonRules.EventIdMaxLength);
        history.HasOne<Person>().WithMany().HasForeignKey(x => x.PersonId).OnDelete(DeleteBehavior.Restrict);
        history.HasOne<AttributeDefinition>().WithMany().HasForeignKey(x => x.AttributeDefinitionId).OnDelete(DeleteBehavior.Restrict);
        history.HasOne<AttributeDefinitionVersion>().WithMany().HasForeignKey(x => x.AttributeVersionId).OnDelete(DeleteBehavior.Restrict);
        history.HasIndex(x => new { x.PersonId, x.AttributeDefinitionId, x.RecordedAtUtc });
        history.HasOne<PersonAnonymisationRequestRow>().WithMany().HasForeignKey(x => x.AnonymisedByRequestId).OnDelete(DeleteBehavior.Restrict);

        // DL-113: a request to anonymise a person, decided by a second person; decided rows never change.
        var anonymisation = modelBuilder.Entity<PersonAnonymisationRequestRow>();
        anonymisation.ToTable("PersonAnonymisationRequest", t =>
        {
            t.HasTrigger("TR_PersonAnonymisationRequest_DecidedImmutable");
            t.HasTrigger("TR_PersonAnonymisationRequest_Insert");
        });
        anonymisation.HasKey(x => x.Id);
        anonymisation.Property(x => x.Maker).IsRequired().IsCode(AuditColumns.ActorMaxLength);
        anonymisation.Property(x => x.Reason).IsRequired().HasMaxLength(1000);
        anonymisation.Property(x => x.State).IsRequired().IsCode(16);
        anonymisation.Property(x => x.Checker).IsCode(AuditColumns.ActorMaxLength);
        anonymisation.Property(x => x.DecisionReason).HasMaxLength(1000);
        anonymisation.HasOne<Person>().WithMany().HasForeignKey(x => x.PersonId).OnDelete(DeleteBehavior.Restrict);
        anonymisation.HasIndex(x => new { x.State, x.ProposedAtUtc });

        // Each HR event Identity answered (DL-111 re-review): one row per source and event id, never changed.
        var answered = modelBuilder.Entity<PersonEvent>();
        answered.ToTable("PersonEvent", t => t.HasTrigger("TR_PersonEvent_AppendOnly"));
        answered.IsAppendOnly();
        answered.HasKey(x => x.Id);
        answered.Property(x => x.Source).IsRequired().IsCode(PersonRules.SourceMaxLength);
        answered.Property(x => x.SourceEventId).IsRequired().IsCode(PersonRules.EventIdMaxLength);
        answered.Property(x => x.ContentHash).IsRequired().IsCode(64).IsFixedLength();
        answered.Property(x => x.Outcome).IsRequired().IsCode(16);
        answered.HasOne<Person>().WithMany().HasForeignKey(x => x.PersonId).OnDelete(DeleteBehavior.Restrict);
        answered.HasIndex(x => new { x.Source, x.SourceEventId }).IsUnique();

        // DL-116: a request to link a person to a sign-in id, decided by a second person. An approved request is the link: one per
        // person and one per sign-in id (filtered unique indexes in the migration), never changed or deleted.
        var link = modelBuilder.Entity<PersonLinkRequestRow>();
        link.ToTable("PersonLinkRequest", t =>
        {
            t.HasTrigger("TR_PersonLinkRequest_DecidedImmutable");
            t.HasTrigger("TR_PersonLinkRequest_Evidence");
        });
        link.HasKey(x => x.Id);
        link.Property(x => x.SignInId).IsRequired().IsCode(AuditColumns.ActorMaxLength);
        link.Property(x => x.Maker).IsRequired().IsCode(AuditColumns.ActorMaxLength);
        link.Property(x => x.Reason).IsRequired().HasMaxLength(1000);
        link.Property(x => x.EvidenceNote).HasMaxLength(PersonLinkEvidence.MaxLength);
        link.Property(x => x.State).IsRequired().IsCode(16);
        link.Property(x => x.Checker).IsCode(AuditColumns.ActorMaxLength);
        link.Property(x => x.DecisionReason).HasMaxLength(1000);
        link.HasOne<Person>().WithMany().HasForeignKey(x => x.PersonId).OnDelete(DeleteBehavior.Restrict);
        link.HasIndex(x => new { x.PersonId, x.State });
        link.HasIndex(x => new { x.SignInId, x.State });

        // DL-118: a request to end a link, decided by a second person; approved, it marks its link ended (once, never again).
        var end = modelBuilder.Entity<PersonLinkEndRequestRow>();
        end.ToTable("PersonLinkEndRequest", t => t.HasTrigger("TR_PersonLinkEndRequest_DecidedImmutable"));
        end.HasKey(x => x.Id);
        end.Property(x => x.SignInId).IsRequired().IsCode(AuditColumns.ActorMaxLength);
        end.Property(x => x.Maker).IsRequired().IsCode(AuditColumns.ActorMaxLength);
        end.Property(x => x.Reason).IsRequired().HasMaxLength(1000);
        end.Property(x => x.State).IsRequired().IsCode(16);
        end.Property(x => x.Checker).IsCode(AuditColumns.ActorMaxLength);
        end.Property(x => x.DecisionReason).HasMaxLength(1000);
        end.HasOne<PersonLinkRequestRow>().WithMany().HasForeignKey(x => x.LinkId).OnDelete(DeleteBehavior.Restrict);
        end.HasOne<Person>().WithMany().HasForeignKey(x => x.PersonId).OnDelete(DeleteBehavior.Restrict);
        end.HasIndex(x => new { x.LinkId, x.State });
    }
}

/// <summary>A stored publish request (DL-064). The domain object is rebuilt from it with <c>AttributePublishRequest.Restore</c>.</summary>
public sealed class AttributePublishRequestRow
{
    public required Guid Id { get; init; }

    public required Guid AttributeDefinitionId { get; init; }

    public required Guid AttributeDefinitionVersionId { get; init; }

    public required int VersionNumber { get; init; }

    public required string ContentHash { get; init; }

    public required string Maker { get; init; }

    public required string Reason { get; init; }

    public required DateTimeOffset ProposedAtUtc { get; init; }

    public required string State { get; set; }

    public string? Checker { get; set; }

    public string? DecisionReason { get; set; }

    public DateTimeOffset? DecidedAtUtc { get; set; }
}

/// <summary>A stored anonymisation request (DL-113), rebuilt with <c>PersonAnonymisationRequest.Restore</c>.</summary>
public sealed class PersonAnonymisationRequestRow
{
    public required Guid Id { get; init; }

    public required Guid PersonId { get; init; }

    public required string Maker { get; init; }

    public required string Reason { get; init; }

    public required DateTimeOffset ProposedAtUtc { get; init; }

    public required string State { get; set; }

    public bool LegalHoldCleared { get; set; }

    public string? Checker { get; set; }

    public string? DecisionReason { get; set; }

    public DateTimeOffset? DecidedAtUtc { get; set; }
}

/// <summary>A stored person link request (DL-116), rebuilt with <c>PersonLinkRequest.Restore</c>. Approved, it is the link.</summary>
public sealed class PersonLinkRequestRow
{
    public required Guid Id { get; init; }

    public required Guid PersonId { get; init; }

    public required string SignInId { get; init; }

    public required string Maker { get; init; }

    public required string Reason { get; init; }

    /// <summary>What the maker checked (DL-120 c): required on new rows, never changed; null only on rows from before DL-120.</summary>
    public string? EvidenceNote { get; init; }

    public required DateTimeOffset ProposedAtUtc { get; init; }

    public required string State { get; set; }

    public string? Checker { get; set; }

    public string? DecisionReason { get; set; }

    public DateTimeOffset? DecidedAtUtc { get; set; }

    /// <summary>The approved end request that ended the link (DL-118); set once, with <see cref="EndedAtUtc"/>.</summary>
    public Guid? EndRequestId { get; set; }

    public DateTimeOffset? EndedAtUtc { get; set; }
}

/// <summary>A stored request to end a person link (DL-118), rebuilt with <c>PersonLinkEndRequest.Restore</c>.</summary>
public sealed class PersonLinkEndRequestRow
{
    public required Guid Id { get; init; }

    public required Guid LinkId { get; init; }

    public required Guid PersonId { get; init; }

    public required string SignInId { get; init; }

    public required string Maker { get; init; }

    public required string Reason { get; init; }

    public required DateTimeOffset ProposedAtUtc { get; init; }

    public required string State { get; set; }

    public string? Checker { get; set; }

    public string? DecisionReason { get; set; }

    public DateTimeOffset? DecidedAtUtc { get; set; }
}
