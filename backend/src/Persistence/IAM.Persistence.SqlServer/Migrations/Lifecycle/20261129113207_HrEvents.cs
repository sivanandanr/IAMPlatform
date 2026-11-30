using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IAM.Persistence.SqlServer.Migrations.Lifecycle
{
    /// <summary>The HR event log (DL-111): shape and decision checks, decided once and never deleted, and the module outbox guard (DL-076).</summary>
    public partial class HrEvents : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "lifecycle");

            migrationBuilder.CreateTable(
                name: "HrEvent",
                schema: "lifecycle",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Source = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false, collation: "Latin1_General_100_BIN2"),
                    SourceEventId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false, collation: "Latin1_General_100_BIN2"),
                    Kind = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false, collation: "Latin1_General_100_BIN2"),
                    EmployeeId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true, collation: "Latin1_General_100_BIN2"),
                    EffectiveAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: true),
                    ContentHash = table.Column<string>(type: "nchar(64)", fixedLength: true, maxLength: 64, nullable: false, collation: "Latin1_General_100_BIN2"),
                    State = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false, collation: "Latin1_General_100_BIN2"),
                    Code = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: true, collation: "Latin1_General_100_BIN2"),
                    PersonId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CorrelationId = table.Column<string>(type: "nchar(32)", fixedLength: true, maxLength: 32, nullable: false, collation: "Latin1_General_100_BIN2"),
                    ReceivedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: false),
                    DecidedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: true),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: false),
                    CreatedBy = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    ModifiedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: false),
                    ModifiedBy = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HrEvent", x => x.Id);
                    table.CheckConstraint("CK_HrEvent_Code_Code", "DATALENGTH([Code]) > 0 AND DATALENGTH([Code]) = DATALENGTH(LTRIM(RTRIM([Code])))");
                    table.CheckConstraint("CK_HrEvent_ContentHash_Code", "DATALENGTH([ContentHash]) > 0 AND DATALENGTH([ContentHash]) = DATALENGTH(LTRIM(RTRIM([ContentHash])))");
                    table.CheckConstraint("CK_HrEvent_CorrelationId_Code", "DATALENGTH([CorrelationId]) > 0 AND DATALENGTH([CorrelationId]) = DATALENGTH(LTRIM(RTRIM([CorrelationId])))");
                    table.CheckConstraint("CK_HrEvent_EmployeeId_Code", "DATALENGTH([EmployeeId]) > 0 AND DATALENGTH([EmployeeId]) = DATALENGTH(LTRIM(RTRIM([EmployeeId])))");
                    table.CheckConstraint("CK_HrEvent_Kind_Code", "DATALENGTH([Kind]) > 0 AND DATALENGTH([Kind]) = DATALENGTH(LTRIM(RTRIM([Kind])))");
                    table.CheckConstraint("CK_HrEvent_Source_Code", "DATALENGTH([Source]) > 0 AND DATALENGTH([Source]) = DATALENGTH(LTRIM(RTRIM([Source])))");
                    table.CheckConstraint("CK_HrEvent_SourceEventId_Code", "DATALENGTH([SourceEventId]) > 0 AND DATALENGTH([SourceEventId]) = DATALENGTH(LTRIM(RTRIM([SourceEventId])))");
                    table.CheckConstraint("CK_HrEvent_State_Code", "DATALENGTH([State]) > 0 AND DATALENGTH([State]) = DATALENGTH(LTRIM(RTRIM([State])))");
                });

            migrationBuilder.CreateTable(
                name: "OutboxMessage",
                schema: "lifecycle",
                columns: table => new
                {
                    MessageId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Type = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false, collation: "Latin1_General_100_BIN2"),
                    SchemaVersion = table.Column<int>(type: "int", nullable: false),
                    Source = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false, collation: "Latin1_General_100_BIN2"),
                    CorrelationId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false, collation: "Latin1_General_100_BIN2"),
                    CausationId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true, collation: "Latin1_General_100_BIN2"),
                    IdempotencyKey = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false, collation: "Latin1_General_100_BIN2"),
                    OccurredAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: false),
                    Payload = table.Column<string>(type: "nvarchar(max)", maxLength: 65536, nullable: false),
                    Attempts = table.Column<int>(type: "int", nullable: false),
                    NextAttemptAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: true),
                    DispatchedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: true),
                    LastError = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true, collation: "Latin1_General_100_BIN2"),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: false),
                    CreatedBy = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    ModifiedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: false),
                    ModifiedBy = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OutboxMessage", x => x.MessageId);
                    table.CheckConstraint("CK_OutboxMessage_CausationId_Code", "DATALENGTH([CausationId]) > 0 AND DATALENGTH([CausationId]) = DATALENGTH(LTRIM(RTRIM([CausationId])))");
                    table.CheckConstraint("CK_OutboxMessage_CorrelationId_Code", "DATALENGTH([CorrelationId]) > 0 AND DATALENGTH([CorrelationId]) = DATALENGTH(LTRIM(RTRIM([CorrelationId])))");
                    table.CheckConstraint("CK_OutboxMessage_IdempotencyKey_Code", "DATALENGTH([IdempotencyKey]) > 0 AND DATALENGTH([IdempotencyKey]) = DATALENGTH(LTRIM(RTRIM([IdempotencyKey])))");
                    table.CheckConstraint("CK_OutboxMessage_LastError_Code", "DATALENGTH([LastError]) > 0 AND DATALENGTH([LastError]) = DATALENGTH(LTRIM(RTRIM([LastError])))");
                    table.CheckConstraint("CK_OutboxMessage_Source_Code", "DATALENGTH([Source]) > 0 AND DATALENGTH([Source]) = DATALENGTH(LTRIM(RTRIM([Source])))");
                    table.CheckConstraint("CK_OutboxMessage_Type_Code", "DATALENGTH([Type]) > 0 AND DATALENGTH([Type]) = DATALENGTH(LTRIM(RTRIM([Type])))");
                });

            migrationBuilder.CreateIndex(
                name: "IX_HrEvent_Source_SourceEventId",
                schema: "lifecycle",
                table: "HrEvent",
                columns: new[] { "Source", "SourceEventId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_HrEvent_State_ReceivedAtUtc",
                schema: "lifecycle",
                table: "HrEvent",
                columns: new[] { "State", "ReceivedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_OutboxMessage_DispatchedAtUtc_OccurredAtUtc",
                schema: "lifecycle",
                table: "OutboxMessage",
                columns: new[] { "DispatchedAtUtc", "OccurredAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_OutboxMessage_IdempotencyKey",
                schema: "lifecycle",
                table: "OutboxMessage",
                column: "IdempotencyKey",
                unique: true);

            // Hand-written (DL-111): checks EF Core can't express, and the guards.
            migrationBuilder.Sql(@"ALTER TABLE [lifecycle].[HrEvent] ADD CONSTRAINT [CK_HrEvent_Shape] CHECK ([Source] LIKE '[a-z]%' AND [Source] NOT LIKE '%[^a-z0-9_]%' AND [SourceEventId] LIKE '[A-Za-z0-9]%' AND [SourceEventId] NOT LIKE '%[^-A-Za-z0-9._:]%' AND [Kind] NOT LIKE '%[^A-Za-z]%' AND ([EmployeeId] IS NULL OR [EmployeeId] NOT LIKE '%[^-A-Za-z0-9_]%') AND LEN([ContentHash]) = 64 AND [ContentHash] NOT LIKE '%[^0-9a-f]%' AND LEN([CorrelationId]) = 32 AND [CorrelationId] NOT LIKE '%[^0-9a-f]%' AND ([Code] IS NULL OR [Code] NOT LIKE '%[^A-Za-z]%'));");
            migrationBuilder.Sql(@"ALTER TABLE [lifecycle].[HrEvent] ADD CONSTRAINT [CK_HrEvent_Decision] CHECK (([State] = N'Received' AND [Code] IS NULL AND [PersonId] IS NULL AND [DecidedAtUtc] IS NULL) OR ([State] = N'Recorded' AND [Code] IS NULL AND [PersonId] IS NOT NULL AND [DecidedAtUtc] IS NOT NULL) OR ([State] = N'Superseded' AND [Code] IS NULL AND [PersonId] IS NOT NULL AND [DecidedAtUtc] IS NOT NULL) OR ([State] = N'Rejected' AND [Code] IS NOT NULL AND [PersonId] IS NULL AND [DecidedAtUtc] IS NOT NULL));");
            migrationBuilder.Sql(@"CREATE TRIGGER [lifecycle].[TR_HrEvent_DecidedOnce] ON [lifecycle].[HrEvent]
AFTER INSERT, UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    IF NOT EXISTS (SELECT 1 FROM deleted) AND EXISTS (SELECT 1 FROM inserted WHERE [State] <> N'Received')
        THROW 51617, 'An HR event is received before it is decided (DL-111).', 1;
    IF EXISTS (SELECT 1 FROM deleted) AND NOT EXISTS (SELECT 1 FROM inserted)
        THROW 51610, 'lifecycle.HrEvent rows are never deleted (DL-111).', 1;
    IF EXISTS (SELECT 1 FROM deleted WHERE [State] <> N'Received')
        THROW 51611, 'A decided HR event never changes (DL-111).', 1;
    -- Updates only: on an insert UPDATE() is true for every column.
    IF EXISTS (SELECT 1 FROM deleted) AND (UPDATE([Id]) OR EXISTS (SELECT 1 FROM inserted i JOIN deleted d ON d.[Id] = i.[Id]
            WHERE i.[Source] <> d.[Source] OR i.[SourceEventId] <> d.[SourceEventId] OR i.[Kind] <> d.[Kind]
               OR i.[EmployeeId] <> d.[EmployeeId] OR (i.[EmployeeId] IS NULL AND d.[EmployeeId] IS NOT NULL) OR (i.[EmployeeId] IS NOT NULL AND d.[EmployeeId] IS NULL)
               OR i.[EffectiveAtUtc] <> d.[EffectiveAtUtc] OR (i.[EffectiveAtUtc] IS NULL AND d.[EffectiveAtUtc] IS NOT NULL) OR (i.[EffectiveAtUtc] IS NOT NULL AND d.[EffectiveAtUtc] IS NULL)
               OR i.[ContentHash] <> d.[ContentHash] OR i.[CorrelationId] <> d.[CorrelationId] OR i.[ReceivedAtUtc] <> d.[ReceivedAtUtc]
               OR i.[CreatedAtUtc] <> d.[CreatedAtUtc] OR CAST(i.[CreatedBy] AS varbinary(400)) <> CAST(d.[CreatedBy] AS varbinary(400))))
        THROW 51612, 'Only an HR event''s decision is ever written (DL-111).', 1;
END;");
            migrationBuilder.Sql(@"ALTER TABLE [lifecycle].[OutboxMessage] ADD CONSTRAINT [CK_OutboxMessage_Numbers] CHECK ([SchemaVersion] BETWEEN 1 AND 1000 AND [Attempts] >= 0 AND LEN([Payload]) > 1);");
            migrationBuilder.Sql(@"CREATE TRIGGER [lifecycle].[TR_OutboxMessage_Guarded] ON [lifecycle].[OutboxMessage]
AFTER UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (SELECT 1 FROM deleted) AND NOT EXISTS (SELECT 1 FROM inserted)
        THROW 51613, 'lifecycle.OutboxMessage rows cannot be deleted (DL-076).', 1;
    IF UPDATE([MessageId]) OR EXISTS (SELECT 1 FROM inserted i JOIN deleted d ON d.[MessageId] = i.[MessageId]
            WHERE i.[Type] <> d.[Type] OR i.[SchemaVersion] <> d.[SchemaVersion] OR i.[Source] <> d.[Source]
               OR i.[CorrelationId] <> d.[CorrelationId] OR ISNULL(i.[CausationId], N'') <> ISNULL(d.[CausationId], N'')
               OR i.[IdempotencyKey] <> d.[IdempotencyKey] OR i.[OccurredAtUtc] <> d.[OccurredAtUtc]
               OR CAST(i.[Payload] AS varbinary(max)) <> CAST(d.[Payload] AS varbinary(max))
               OR i.[CreatedAtUtc] <> d.[CreatedAtUtc] OR CAST(i.[CreatedBy] AS varbinary(400)) <> CAST(d.[CreatedBy] AS varbinary(400)))
        THROW 51614, 'An outbox message''s content is immutable (DL-076).', 1;
    IF EXISTS (SELECT 1 FROM inserted i JOIN deleted d ON d.[MessageId] = i.[MessageId]
            WHERE d.[DispatchedAtUtc] IS NOT NULL AND (i.[DispatchedAtUtc] IS NULL OR i.[DispatchedAtUtc] <> d.[DispatchedAtUtc]))
        THROW 51615, 'A dispatched outbox message stays dispatched (DL-076).', 1;
    IF EXISTS (SELECT 1 FROM inserted i JOIN deleted d ON d.[MessageId] = i.[MessageId] WHERE i.[Attempts] < d.[Attempts])
        THROW 51616, 'Outbox delivery attempts never go down (DL-076).', 1;
END;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Forward-only (DL-020): Down is for an empty development database; with data, recover by restore and a compensating
            // forward migration.
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS [lifecycle].[TR_OutboxMessage_Guarded];");
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS [lifecycle].[TR_HrEvent_DecidedOnce];");

            migrationBuilder.DropTable(
                name: "HrEvent",
                schema: "lifecycle");

            migrationBuilder.DropTable(
                name: "OutboxMessage",
                schema: "lifecycle");
        }
    }
}
