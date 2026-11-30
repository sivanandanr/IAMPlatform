using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IAM.Persistence.SqlServer.Migrations.Identity
{
    /// <summary>People from the HR source (DL-111): shape checks, a person key that never changes and only later events, an append-only history, and an append-only record of every HR event Identity answered.</summary>
    public partial class People : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Person",
                schema: "identity",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Source = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false, collation: "Latin1_General_100_BIN2"),
                    EmployeeId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false, collation: "Latin1_General_100_BIN2"),
                    StartDate = table.Column<DateOnly>(type: "date", nullable: false),
                    LastEffectiveAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: false),
                    LastSourceEventId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false, collation: "Latin1_General_100_BIN2"),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: false),
                    CreatedBy = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    ModifiedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: false),
                    ModifiedBy = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Person", x => x.Id);
                    table.CheckConstraint("CK_Person_EmployeeId_Code", "DATALENGTH([EmployeeId]) > 0 AND DATALENGTH([EmployeeId]) = DATALENGTH(LTRIM(RTRIM([EmployeeId])))");
                    table.CheckConstraint("CK_Person_LastSourceEventId_Code", "DATALENGTH([LastSourceEventId]) > 0 AND DATALENGTH([LastSourceEventId]) = DATALENGTH(LTRIM(RTRIM([LastSourceEventId])))");
                    table.CheckConstraint("CK_Person_Source_Code", "DATALENGTH([Source]) > 0 AND DATALENGTH([Source]) = DATALENGTH(LTRIM(RTRIM([Source])))");
                });

            migrationBuilder.CreateTable(
                name: "PersonAttributeHistory",
                schema: "identity",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PersonId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AttributeDefinitionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AttributeVersionId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Value = table.Column<string>(type: "nvarchar(400)", maxLength: 400, nullable: true),
                    SourceEventId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false, collation: "Latin1_General_100_BIN2"),
                    EffectiveAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: false),
                    RecordedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PersonAttributeHistory", x => x.Id);
                    table.CheckConstraint("CK_PersonAttributeHistory_SourceEventId_Code", "DATALENGTH([SourceEventId]) > 0 AND DATALENGTH([SourceEventId]) = DATALENGTH(LTRIM(RTRIM([SourceEventId])))");
                    table.ForeignKey(
                        name: "FK_PersonAttributeHistory_AttributeDefinitionVersion_AttributeVersionId",
                        column: x => x.AttributeVersionId,
                        principalSchema: "identity",
                        principalTable: "AttributeDefinitionVersion",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PersonAttributeHistory_AttributeDefinition_AttributeDefinitionId",
                        column: x => x.AttributeDefinitionId,
                        principalSchema: "identity",
                        principalTable: "AttributeDefinition",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PersonAttributeHistory_Person_PersonId",
                        column: x => x.PersonId,
                        principalSchema: "identity",
                        principalTable: "Person",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PersonAttributeValue",
                schema: "identity",
                columns: table => new
                {
                    PersonId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AttributeDefinitionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AttributeVersionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Value = table.Column<string>(type: "nvarchar(400)", maxLength: 400, nullable: false),
                    SourceEventId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false, collation: "Latin1_General_100_BIN2"),
                    SynchronizedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: false),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: false),
                    CreatedBy = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    ModifiedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: false),
                    ModifiedBy = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PersonAttributeValue", x => new { x.PersonId, x.AttributeDefinitionId });
                    table.CheckConstraint("CK_PersonAttributeValue_SourceEventId_Code", "DATALENGTH([SourceEventId]) > 0 AND DATALENGTH([SourceEventId]) = DATALENGTH(LTRIM(RTRIM([SourceEventId])))");
                    table.ForeignKey(
                        name: "FK_PersonAttributeValue_AttributeDefinitionVersion_AttributeVersionId",
                        column: x => x.AttributeVersionId,
                        principalSchema: "identity",
                        principalTable: "AttributeDefinitionVersion",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PersonAttributeValue_AttributeDefinition_AttributeDefinitionId",
                        column: x => x.AttributeDefinitionId,
                        principalSchema: "identity",
                        principalTable: "AttributeDefinition",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PersonAttributeValue_Person_PersonId",
                        column: x => x.PersonId,
                        principalSchema: "identity",
                        principalTable: "Person",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PersonEvent",
                schema: "identity",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Source = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false, collation: "Latin1_General_100_BIN2"),
                    SourceEventId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false, collation: "Latin1_General_100_BIN2"),
                    PersonId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ContentHash = table.Column<string>(type: "nchar(64)", fixedLength: true, maxLength: 64, nullable: false, collation: "Latin1_General_100_BIN2"),
                    Outcome = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false, collation: "Latin1_General_100_BIN2"),
                    AnsweredAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PersonEvent", x => x.Id);
                    table.CheckConstraint("CK_PersonEvent_ContentHash_Code", "DATALENGTH([ContentHash]) > 0 AND DATALENGTH([ContentHash]) = DATALENGTH(LTRIM(RTRIM([ContentHash])))");
                    table.CheckConstraint("CK_PersonEvent_Outcome_Code", "DATALENGTH([Outcome]) > 0 AND DATALENGTH([Outcome]) = DATALENGTH(LTRIM(RTRIM([Outcome])))");
                    table.CheckConstraint("CK_PersonEvent_Source_Code", "DATALENGTH([Source]) > 0 AND DATALENGTH([Source]) = DATALENGTH(LTRIM(RTRIM([Source])))");
                    table.CheckConstraint("CK_PersonEvent_SourceEventId_Code", "DATALENGTH([SourceEventId]) > 0 AND DATALENGTH([SourceEventId]) = DATALENGTH(LTRIM(RTRIM([SourceEventId])))");
                    table.ForeignKey(
                        name: "FK_PersonEvent_Person_PersonId",
                        column: x => x.PersonId,
                        principalSchema: "identity",
                        principalTable: "Person",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Person_Source_EmployeeId",
                schema: "identity",
                table: "Person",
                columns: new[] { "Source", "EmployeeId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PersonAttributeHistory_AttributeDefinitionId",
                schema: "identity",
                table: "PersonAttributeHistory",
                column: "AttributeDefinitionId");

            migrationBuilder.CreateIndex(
                name: "IX_PersonAttributeHistory_AttributeVersionId",
                schema: "identity",
                table: "PersonAttributeHistory",
                column: "AttributeVersionId");

            migrationBuilder.CreateIndex(
                name: "IX_PersonAttributeHistory_PersonId_AttributeDefinitionId_RecordedAtUtc",
                schema: "identity",
                table: "PersonAttributeHistory",
                columns: new[] { "PersonId", "AttributeDefinitionId", "RecordedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_PersonAttributeValue_AttributeDefinitionId",
                schema: "identity",
                table: "PersonAttributeValue",
                column: "AttributeDefinitionId");

            migrationBuilder.CreateIndex(
                name: "IX_PersonAttributeValue_AttributeVersionId",
                schema: "identity",
                table: "PersonAttributeValue",
                column: "AttributeVersionId");

            migrationBuilder.CreateIndex(
                name: "IX_PersonEvent_PersonId",
                schema: "identity",
                table: "PersonEvent",
                column: "PersonId");

            migrationBuilder.CreateIndex(
                name: "IX_PersonEvent_Source_SourceEventId",
                schema: "identity",
                table: "PersonEvent",
                columns: new[] { "Source", "SourceEventId" },
                unique: true);

            // Hand-written (DL-111): checks EF Core can't express, and the guards.
            migrationBuilder.Sql(@"ALTER TABLE [identity].[Person] ADD CONSTRAINT [CK_Person_Shape] CHECK ([Source] LIKE '[a-z]%' AND [Source] NOT LIKE '%[^a-z0-9_]%' AND [EmployeeId] NOT LIKE '%[^-A-Za-z0-9_]%' AND [LastSourceEventId] LIKE '[A-Za-z0-9]%' AND [LastSourceEventId] NOT LIKE '%[^-A-Za-z0-9._:]%');");
            migrationBuilder.Sql(@"ALTER TABLE [identity].[PersonAttributeValue] ADD CONSTRAINT [CK_PersonAttributeValue_Shape] CHECK (LEN(LTRIM(RTRIM([Value]))) > 0 AND [SourceEventId] LIKE '[A-Za-z0-9]%' AND [SourceEventId] NOT LIKE '%[^-A-Za-z0-9._:]%');");
            migrationBuilder.Sql(@"ALTER TABLE [identity].[PersonAttributeHistory] ADD CONSTRAINT [CK_PersonAttributeHistory_Shape] CHECK ((([Value] IS NULL AND [AttributeVersionId] IS NULL) OR ([Value] IS NOT NULL AND LEN(LTRIM(RTRIM([Value]))) > 0 AND [AttributeVersionId] IS NOT NULL)) AND [SourceEventId] LIKE '[A-Za-z0-9]%' AND [SourceEventId] NOT LIKE '%[^-A-Za-z0-9._:]%');");
            migrationBuilder.Sql(@"ALTER TABLE [identity].[PersonEvent] ADD CONSTRAINT [CK_PersonEvent_Shape] CHECK ([Source] LIKE '[a-z]%' AND [Source] NOT LIKE '%[^a-z0-9_]%' AND [SourceEventId] LIKE '[A-Za-z0-9]%' AND [SourceEventId] NOT LIKE '%[^-A-Za-z0-9._:]%' AND LEN([ContentHash]) = 64 AND [ContentHash] NOT LIKE '%[^0-9a-f]%' AND [Outcome] IN (N'Recorded', N'Superseded'));");
            migrationBuilder.Sql(@"CREATE TRIGGER [identity].[TR_Person_KeyImmutable] ON [identity].[Person]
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
            migrationBuilder.Sql(@"CREATE TRIGGER [identity].[TR_PersonAttributeHistory_AppendOnly] ON [identity].[PersonAttributeHistory]
AFTER UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    THROW 51603, 'identity.PersonAttributeHistory is append-only (DL-111).', 1;
END;");
            migrationBuilder.Sql(@"CREATE TRIGGER [identity].[TR_PersonEvent_AppendOnly] ON [identity].[PersonEvent]
AFTER UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    THROW 51604, 'identity.PersonEvent is append-only: an answered HR event is never changed (DL-111).', 1;
END;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Forward-only (DL-020): Down is for an empty development database; with data, recover by restore and a compensating
            // forward migration.
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS [identity].[TR_PersonEvent_AppendOnly];");
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS [identity].[TR_PersonAttributeHistory_AppendOnly];");
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS [identity].[TR_Person_KeyImmutable];");

            migrationBuilder.DropTable(
                name: "PersonAttributeHistory",
                schema: "identity");

            migrationBuilder.DropTable(
                name: "PersonAttributeValue",
                schema: "identity");

            migrationBuilder.DropTable(
                name: "PersonEvent",
                schema: "identity");

            migrationBuilder.DropTable(
                name: "Person",
                schema: "identity");
        }
    }
}
