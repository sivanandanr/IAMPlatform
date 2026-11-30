using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IAM.Persistence.SqlServer.Migrations.Identity
{
    /// <inheritdoc />
    public partial class PersonHardening : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "AnonymisedByRequestId",
                schema: "identity",
                table: "PersonAttributeHistory",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "AnonymisedByRequestId",
                schema: "identity",
                table: "Person",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "PersonAnonymisationRequest",
                schema: "identity",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PersonId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Maker = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false, collation: "Latin1_General_100_BIN2"),
                    Reason = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    ProposedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: false),
                    State = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false, collation: "Latin1_General_100_BIN2"),
                    LegalHoldCleared = table.Column<bool>(type: "bit", nullable: false),
                    Checker = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true, collation: "Latin1_General_100_BIN2"),
                    DecisionReason = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    DecidedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: true),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: false),
                    CreatedBy = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    ModifiedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: false),
                    ModifiedBy = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PersonAnonymisationRequest", x => x.Id);
                    table.CheckConstraint("CK_PersonAnonymisationRequest_Checker_Code", "DATALENGTH([Checker]) > 0 AND DATALENGTH([Checker]) = DATALENGTH(LTRIM(RTRIM([Checker])))");
                    table.CheckConstraint("CK_PersonAnonymisationRequest_Maker_Code", "DATALENGTH([Maker]) > 0 AND DATALENGTH([Maker]) = DATALENGTH(LTRIM(RTRIM([Maker])))");
                    table.CheckConstraint("CK_PersonAnonymisationRequest_State_Code", "DATALENGTH([State]) > 0 AND DATALENGTH([State]) = DATALENGTH(LTRIM(RTRIM([State])))");
                    table.ForeignKey(
                        name: "FK_PersonAnonymisationRequest_Person_PersonId",
                        column: x => x.PersonId,
                        principalSchema: "identity",
                        principalTable: "Person",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PersonAttributeHistory_AnonymisedByRequestId",
                schema: "identity",
                table: "PersonAttributeHistory",
                column: "AnonymisedByRequestId");

            migrationBuilder.CreateIndex(
                name: "IX_Person_AnonymisedByRequestId",
                schema: "identity",
                table: "Person",
                column: "AnonymisedByRequestId");

            migrationBuilder.CreateIndex(
                name: "IX_PersonAnonymisationRequest_PersonId",
                schema: "identity",
                table: "PersonAnonymisationRequest",
                column: "PersonId");

            migrationBuilder.CreateIndex(
                name: "IX_PersonAnonymisationRequest_State_ProposedAtUtc",
                schema: "identity",
                table: "PersonAnonymisationRequest",
                columns: new[] { "State", "ProposedAtUtc" });

            migrationBuilder.AddForeignKey(
                name: "FK_Person_PersonAnonymisationRequest_AnonymisedByRequestId",
                schema: "identity",
                table: "Person",
                column: "AnonymisedByRequestId",
                principalSchema: "identity",
                principalTable: "PersonAnonymisationRequest",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_PersonAttributeHistory_PersonAnonymisationRequest_AnonymisedByRequestId",
                schema: "identity",
                table: "PersonAttributeHistory",
                column: "AnonymisedByRequestId",
                principalSchema: "identity",
                principalTable: "PersonAnonymisationRequest",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            // Hand-written guards (DL-113).
            migrationBuilder.Sql(@"ALTER TABLE [identity].[Person] DROP CONSTRAINT [CK_Person_Shape];");
            migrationBuilder.Sql(@"ALTER TABLE [identity].[Person] ADD CONSTRAINT [CK_Person_Shape] CHECK ([Source] LIKE '[a-z]%' AND [Source] NOT LIKE '%[^a-z0-9_]%' AND [LastSourceEventId] LIKE '[A-Za-z0-9]%' AND [LastSourceEventId] NOT LIKE '%[^-A-Za-z0-9._:]%'
    AND (([AnonymisedByRequestId] IS NULL AND [EmployeeId] NOT LIKE '%[^-A-Za-z0-9_]%')
      OR ([AnonymisedByRequestId] IS NOT NULL AND LEN([EmployeeId]) = 37 AND [EmployeeId] LIKE 'anon:%' AND SUBSTRING([EmployeeId], 6, 32) COLLATE Latin1_General_100_BIN2 NOT LIKE '%[^0-9a-f]%')));");
            migrationBuilder.Sql(@"ALTER TABLE [identity].[PersonAttributeHistory] DROP CONSTRAINT [CK_PersonAttributeHistory_Shape];");
            migrationBuilder.Sql(@"ALTER TABLE [identity].[PersonAttributeHistory] ADD CONSTRAINT [CK_PersonAttributeHistory_Shape] CHECK ([SourceEventId] LIKE '[A-Za-z0-9]%' AND [SourceEventId] NOT LIKE '%[^-A-Za-z0-9._:]%'
    AND (([AnonymisedByRequestId] IS NULL AND (([Value] IS NULL AND [AttributeVersionId] IS NULL) OR ([Value] IS NOT NULL AND LEN(LTRIM(RTRIM([Value]))) > 0 AND [AttributeVersionId] IS NOT NULL)))
      OR ([AnonymisedByRequestId] IS NOT NULL AND [Value] IS NULL)));");
            migrationBuilder.Sql(@"ALTER TABLE [identity].[PersonAnonymisationRequest] ADD CONSTRAINT [CK_PersonAnonymisationRequest_State] CHECK (
    ([State] = N'Proposed' AND [Checker] IS NULL AND [DecisionReason] IS NULL AND [DecidedAtUtc] IS NULL AND [LegalHoldCleared] = 0)
    OR ([State] = N'Withdrawn' AND [Checker] IS NOT NULL AND [Checker] = [Maker] AND [DecidedAtUtc] IS NOT NULL AND [LegalHoldCleared] = 0)
    OR ([State] = N'Rejected' AND [Checker] IS NOT NULL AND [Checker] <> [Maker] AND [DecisionReason] IS NOT NULL AND [DecidedAtUtc] IS NOT NULL AND [LegalHoldCleared] = 0)
    OR ([State] = N'Approved' AND [Checker] IS NOT NULL AND [Checker] <> [Maker] AND [DecidedAtUtc] IS NOT NULL AND [LegalHoldCleared] = 1));");
            migrationBuilder.Sql(@"CREATE UNIQUE INDEX [UX_PersonAnonymisationRequest_OnePending] ON [identity].[PersonAnonymisationRequest] ([PersonId]) WHERE [State] = N'Proposed';");
            migrationBuilder.Sql(@"CREATE TRIGGER [identity].[TR_PersonAnonymisationRequest_DecidedImmutable] ON [identity].[PersonAnonymisationRequest]
AFTER UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    IF NOT EXISTS (SELECT 1 FROM inserted) AND EXISTS (SELECT 1 FROM deleted)
        THROW 51605, 'identity.PersonAnonymisationRequest rows are never deleted (DL-113).', 1;
    IF UPDATE([Id]) OR UPDATE([PersonId]) OR UPDATE([Maker]) OR UPDATE([Reason]) OR UPDATE([ProposedAtUtc])
        THROW 51606, 'identity.PersonAnonymisationRequest proposal fields are immutable (DL-113).', 1;
    IF EXISTS (SELECT 1 FROM deleted WHERE [State] <> N'Proposed')
        THROW 51607, 'Decided identity.PersonAnonymisationRequest rows are immutable (DL-113).', 1;
END;");
            migrationBuilder.Sql(@"ALTER TRIGGER [identity].[TR_Person_KeyImmutable] ON [identity].[Person]
AFTER UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (SELECT 1 FROM deleted) AND NOT EXISTS (SELECT 1 FROM inserted)
        THROW 51600, 'identity.Person rows are never deleted (DL-111).', 1;
    IF UPDATE([Id]) OR EXISTS (SELECT 1 FROM inserted i JOIN deleted d ON d.[Id] = i.[Id]
            WHERE i.[Source] <> d.[Source]
               OR i.[CreatedAtUtc] <> d.[CreatedAtUtc] OR CAST(i.[CreatedBy] AS varbinary(400)) <> CAST(d.[CreatedBy] AS varbinary(400)))
        THROW 51601, 'A person''s source and employee id never change (DL-111).', 1;
    IF EXISTS (SELECT 1 FROM inserted i JOIN deleted d ON d.[Id] = i.[Id]
            WHERE d.[AnonymisedByRequestId] IS NOT NULL AND (i.[AnonymisedByRequestId] IS NULL OR i.[AnonymisedByRequestId] <> d.[AnonymisedByRequestId]
               OR i.[EmployeeId] <> d.[EmployeeId] OR i.[StartDate] <> d.[StartDate] OR i.[LastEffectiveAtUtc] <> d.[LastEffectiveAtUtc] OR i.[LastSourceEventId] <> d.[LastSourceEventId]))
        THROW 51608, 'An anonymised person never changes (DL-113).', 1;
    IF EXISTS (SELECT 1 FROM inserted i JOIN deleted d ON d.[Id] = i.[Id]
            WHERE d.[AnonymisedByRequestId] IS NULL AND i.[AnonymisedByRequestId] IS NOT NULL AND (i.[EmployeeId] = d.[EmployeeId] OR NOT EXISTS (
            SELECT 1 FROM [identity].[PersonAnonymisationRequest] r WITH (READCOMMITTEDLOCK)
            WHERE r.[Id] = i.[AnonymisedByRequestId] AND r.[PersonId] = i.[Id] AND r.[State] = N'Approved' AND r.[LegalHoldCleared] = 1)))
        THROW 51609, 'A person is anonymised only by an approved request naming them (DL-113).', 1;
    IF EXISTS (SELECT 1 FROM inserted i JOIN deleted d ON d.[Id] = i.[Id]
            WHERE d.[AnonymisedByRequestId] IS NULL AND i.[AnonymisedByRequestId] IS NULL AND i.[EmployeeId] <> d.[EmployeeId])
        THROW 51601, 'A person''s source and employee id never change (DL-111).', 1;
    IF EXISTS (SELECT 1 FROM inserted i JOIN deleted d ON d.[Id] = i.[Id] WHERE i.[LastEffectiveAtUtc] < d.[LastEffectiveAtUtc])
        THROW 51602, 'A person only takes a later event (DL-111).', 1;
END;");
            migrationBuilder.Sql(@"ALTER TRIGGER [identity].[TR_PersonAttributeHistory_AppendOnly] ON [identity].[PersonAttributeHistory]
AFTER UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    -- Append-only, except that an approved anonymisation blanks a row's value once (DL-113): nothing else ever changes.
    IF NOT EXISTS (SELECT 1 FROM inserted)
        THROW 51603, 'identity.PersonAttributeHistory is append-only (DL-111).', 1;
    IF UPDATE([Id]) OR UPDATE([PersonId]) OR UPDATE([AttributeDefinitionId]) OR UPDATE([AttributeVersionId]) OR UPDATE([SourceEventId]) OR UPDATE([EffectiveAtUtc]) OR UPDATE([RecordedAtUtc])
       OR EXISTS (SELECT 1 FROM inserted i JOIN deleted d ON d.[Id] = i.[Id]
            WHERE d.[AnonymisedByRequestId] IS NOT NULL OR i.[AnonymisedByRequestId] IS NULL OR i.[Value] IS NOT NULL OR NOT EXISTS (
            SELECT 1 FROM [identity].[PersonAnonymisationRequest] r WITH (READCOMMITTEDLOCK)
            WHERE r.[Id] = i.[AnonymisedByRequestId] AND r.[PersonId] = i.[PersonId] AND r.[State] = N'Approved' AND r.[LegalHoldCleared] = 1))
        THROW 51603, 'identity.PersonAttributeHistory is append-only; only an approved anonymisation blanks a value (DL-113).', 1;
END;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Restores the DL-111 guards; only valid on a database that holds no anonymised person (DL-020).
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS [identity].[TR_PersonAnonymisationRequest_DecidedImmutable];");
            migrationBuilder.Sql(@"ALTER TRIGGER [identity].[TR_PersonAttributeHistory_AppendOnly] ON [identity].[PersonAttributeHistory]
AFTER UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    THROW 51603, 'identity.PersonAttributeHistory is append-only (DL-111).', 1;
END;");
            migrationBuilder.Sql(@"ALTER TRIGGER [identity].[TR_Person_KeyImmutable] ON [identity].[Person]
AFTER UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (SELECT 1 FROM deleted) AND NOT EXISTS (SELECT 1 FROM inserted)
        THROW 51600, 'identity.Person rows are never deleted (DL-111).', 1;
    IF UPDATE([Id]) OR EXISTS (SELECT 1 FROM inserted i JOIN deleted d ON d.[Id] = i.[Id]
            WHERE i.[Source] <> d.[Source] OR i.[EmployeeId] <> d.[EmployeeId]
               OR i.[CreatedAtUtc] <> d.[CreatedAtUtc] OR CAST(i.[CreatedBy] AS varbinary(400)) <> CAST(d.[CreatedBy] AS varbinary(400)))
        THROW 51601, 'A person''s source and employee id never change (DL-111).', 1;
    IF EXISTS (SELECT 1 FROM inserted i JOIN deleted d ON d.[Id] = i.[Id] WHERE i.[LastEffectiveAtUtc] < d.[LastEffectiveAtUtc])
        THROW 51602, 'A person only takes a later event (DL-111).', 1;
END;");
            migrationBuilder.Sql(@"ALTER TABLE [identity].[PersonAttributeHistory] DROP CONSTRAINT [CK_PersonAttributeHistory_Shape];");
            migrationBuilder.Sql(@"ALTER TABLE [identity].[PersonAttributeHistory] ADD CONSTRAINT [CK_PersonAttributeHistory_Shape] CHECK ((([Value] IS NULL AND [AttributeVersionId] IS NULL) OR ([Value] IS NOT NULL AND LEN(LTRIM(RTRIM([Value]))) > 0 AND [AttributeVersionId] IS NOT NULL)) AND [SourceEventId] LIKE '[A-Za-z0-9]%' AND [SourceEventId] NOT LIKE '%[^-A-Za-z0-9._:]%');");
            migrationBuilder.Sql(@"ALTER TABLE [identity].[Person] DROP CONSTRAINT [CK_Person_Shape];");
            migrationBuilder.Sql(@"ALTER TABLE [identity].[Person] ADD CONSTRAINT [CK_Person_Shape] CHECK ([Source] LIKE '[a-z]%' AND [Source] NOT LIKE '%[^a-z0-9_]%' AND [EmployeeId] NOT LIKE '%[^-A-Za-z0-9_]%' AND [LastSourceEventId] LIKE '[A-Za-z0-9]%' AND [LastSourceEventId] NOT LIKE '%[^-A-Za-z0-9._:]%');");
            migrationBuilder.DropForeignKey(
                name: "FK_Person_PersonAnonymisationRequest_AnonymisedByRequestId",
                schema: "identity",
                table: "Person");

            migrationBuilder.DropForeignKey(
                name: "FK_PersonAttributeHistory_PersonAnonymisationRequest_AnonymisedByRequestId",
                schema: "identity",
                table: "PersonAttributeHistory");

            migrationBuilder.DropTable(
                name: "PersonAnonymisationRequest",
                schema: "identity");

            migrationBuilder.DropIndex(
                name: "IX_PersonAttributeHistory_AnonymisedByRequestId",
                schema: "identity",
                table: "PersonAttributeHistory");

            migrationBuilder.DropIndex(
                name: "IX_Person_AnonymisedByRequestId",
                schema: "identity",
                table: "Person");

            migrationBuilder.DropColumn(
                name: "AnonymisedByRequestId",
                schema: "identity",
                table: "PersonAttributeHistory");

            migrationBuilder.DropColumn(
                name: "AnonymisedByRequestId",
                schema: "identity",
                table: "Person");
        }
    }
}
