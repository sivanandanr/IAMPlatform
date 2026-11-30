using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IAM.Persistence.SqlServer.Migrations.Lifecycle
{
    /// <inheritdoc />
    public partial class HrHashKeys : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ContentKeyId",
                schema: "lifecycle",
                table: "HrEvent",
                type: "nvarchar(32)",
                maxLength: 32,
                nullable: true,
                collation: "Latin1_General_100_BIN2");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ErasedAtUtc",
                schema: "lifecycle",
                table: "HrEvent",
                type: "datetimeoffset(6)",
                precision: 6,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "AnonymisedEmployee",
                schema: "lifecycle",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Source = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false, collation: "Latin1_General_100_BIN2"),
                    Marker = table.Column<string>(type: "nchar(64)", fixedLength: true, maxLength: 64, nullable: false, collation: "Latin1_General_100_BIN2"),
                    KeyId = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false, collation: "Latin1_General_100_BIN2"),
                    PersonId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ErasedEvents = table.Column<int>(type: "int", nullable: false),
                    ErasedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AnonymisedEmployee", x => x.Id);
                    table.CheckConstraint("CK_AnonymisedEmployee_KeyId_Code", "DATALENGTH([KeyId]) > 0 AND DATALENGTH([KeyId]) = DATALENGTH(LTRIM(RTRIM([KeyId])))");
                    table.CheckConstraint("CK_AnonymisedEmployee_Marker_Code", "DATALENGTH([Marker]) > 0 AND DATALENGTH([Marker]) = DATALENGTH(LTRIM(RTRIM([Marker])))");
                    table.CheckConstraint("CK_AnonymisedEmployee_Source_Code", "DATALENGTH([Source]) > 0 AND DATALENGTH([Source]) = DATALENGTH(LTRIM(RTRIM([Source])))");
                });

            migrationBuilder.CreateIndex(
                name: "IX_HrEvent_PersonId",
                schema: "lifecycle",
                table: "HrEvent",
                column: "PersonId");

            migrationBuilder.CreateIndex(
                name: "IX_HrEvent_Source_EmployeeId",
                schema: "lifecycle",
                table: "HrEvent",
                columns: new[] { "Source", "EmployeeId" });

            migrationBuilder.AddCheckConstraint(
                name: "CK_HrEvent_ContentKeyId_Code",
                schema: "lifecycle",
                table: "HrEvent",
                sql: "DATALENGTH([ContentKeyId]) > 0 AND DATALENGTH([ContentKeyId]) = DATALENGTH(LTRIM(RTRIM([ContentKeyId])))");

            migrationBuilder.CreateIndex(
                name: "IX_AnonymisedEmployee_PersonId",
                schema: "lifecycle",
                table: "AnonymisedEmployee",
                column: "PersonId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AnonymisedEmployee_Source_Marker",
                schema: "lifecycle",
                table: "AnonymisedEmployee",
                columns: new[] { "Source", "Marker" },
                unique: true);

            // Hand-written guards (DL-113).
            migrationBuilder.Sql(@"ALTER TABLE [lifecycle].[HrEvent] ADD CONSTRAINT [CK_HrEvent_Keys] CHECK (([ContentKeyId] IS NULL OR [ContentKeyId] COLLATE Latin1_General_100_BIN2 NOT LIKE '%[^-a-z0-9]%') AND ([ErasedAtUtc] IS NULL OR [EmployeeId] IS NULL));");
            migrationBuilder.Sql(@"ALTER TABLE [lifecycle].[AnonymisedEmployee] ADD CONSTRAINT [CK_AnonymisedEmployee_Shape] CHECK ([Source] LIKE '[a-z]%' AND [Source] NOT LIKE '%[^a-z0-9_]%' AND LEN([Marker]) = 64 AND [Marker] COLLATE Latin1_General_100_BIN2 NOT LIKE '%[^0-9a-f]%' AND [KeyId] COLLATE Latin1_General_100_BIN2 NOT LIKE '%[^-a-z0-9]%' AND [ErasedEvents] >= 0);");
            migrationBuilder.Sql(@"CREATE TRIGGER [lifecycle].[TR_AnonymisedEmployee_AppendOnly] ON [lifecycle].[AnonymisedEmployee]
AFTER UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    THROW 51618, 'lifecycle.AnonymisedEmployee is append-only (DL-113).', 1;
END;");
            migrationBuilder.Sql(@"ALTER TRIGGER [lifecycle].[TR_HrEvent_DecidedOnce] ON [lifecycle].[HrEvent]
AFTER INSERT, UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    IF NOT EXISTS (SELECT 1 FROM deleted) AND EXISTS (SELECT 1 FROM inserted WHERE [State] <> N'Received' OR [ErasedAtUtc] IS NOT NULL)
        THROW 51617, 'An HR event is received before it is decided (DL-111).', 1;
    IF EXISTS (SELECT 1 FROM deleted) AND NOT EXISTS (SELECT 1 FROM inserted)
        THROW 51610, 'lifecycle.HrEvent rows are never deleted (DL-111).', 1;
    -- A decided event never changes, except that the employee id of an anonymised person is erased (DL-113).
    IF EXISTS (SELECT 1 FROM inserted i JOIN deleted d ON d.[Id] = i.[Id]
            WHERE d.[State] <> N'Received' AND NOT (d.[ErasedAtUtc] IS NULL AND i.[ErasedAtUtc] IS NOT NULL AND i.[State] = d.[State] AND ISNULL(i.[Code], N'') = ISNULL(d.[Code], N'')
                AND (i.[PersonId] = d.[PersonId] OR (i.[PersonId] IS NULL AND d.[PersonId] IS NULL))
                AND (i.[DecidedAtUtc] = d.[DecidedAtUtc] OR (i.[DecidedAtUtc] IS NULL AND d.[DecidedAtUtc] IS NULL))))
        THROW 51611, 'A decided HR event never changes (DL-111).', 1;
    -- Updates only: on an insert UPDATE() is true for every column.
    IF EXISTS (SELECT 1 FROM deleted) AND (UPDATE([Id]) OR EXISTS (SELECT 1 FROM inserted i JOIN deleted d ON d.[Id] = i.[Id]
            WHERE i.[Source] <> d.[Source] OR i.[SourceEventId] <> d.[SourceEventId] OR i.[Kind] <> d.[Kind]
               OR i.[EffectiveAtUtc] <> d.[EffectiveAtUtc] OR (i.[EffectiveAtUtc] IS NULL AND d.[EffectiveAtUtc] IS NOT NULL) OR (i.[EffectiveAtUtc] IS NOT NULL AND d.[EffectiveAtUtc] IS NULL)
               OR i.[ContentHash] <> d.[ContentHash] OR i.[CorrelationId] <> d.[CorrelationId] OR i.[ReceivedAtUtc] <> d.[ReceivedAtUtc]
               OR i.[ContentKeyId] <> d.[ContentKeyId] OR (i.[ContentKeyId] IS NULL AND d.[ContentKeyId] IS NOT NULL) OR (i.[ContentKeyId] IS NOT NULL AND d.[ContentKeyId] IS NULL)
               OR i.[CreatedAtUtc] <> d.[CreatedAtUtc] OR CAST(i.[CreatedBy] AS varbinary(400)) <> CAST(d.[CreatedBy] AS varbinary(400))
               OR (d.[ErasedAtUtc] IS NOT NULL AND (i.[ErasedAtUtc] IS NULL OR i.[ErasedAtUtc] <> d.[ErasedAtUtc] OR i.[EmployeeId] IS NOT NULL))
               OR (d.[ErasedAtUtc] IS NULL AND i.[ErasedAtUtc] IS NOT NULL AND i.[EmployeeId] IS NOT NULL)
               OR (d.[ErasedAtUtc] IS NULL AND i.[ErasedAtUtc] IS NULL AND (i.[EmployeeId] <> d.[EmployeeId] OR (i.[EmployeeId] IS NULL AND d.[EmployeeId] IS NOT NULL) OR (i.[EmployeeId] IS NOT NULL AND d.[EmployeeId] IS NULL)))))
        THROW 51612, 'Only an HR event''s decision, or the erasure of its employee id, is ever written (DL-111, DL-113).', 1;
END;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Restores the DL-111 guards; only valid on a database that holds no anonymised person (DL-020).
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS [lifecycle].[TR_AnonymisedEmployee_AppendOnly];");
            migrationBuilder.Sql(@"ALTER TABLE [lifecycle].[HrEvent] DROP CONSTRAINT [CK_HrEvent_Keys];");
            migrationBuilder.DropTable(
                name: "AnonymisedEmployee",
                schema: "lifecycle");

            migrationBuilder.DropIndex(
                name: "IX_HrEvent_PersonId",
                schema: "lifecycle",
                table: "HrEvent");

            migrationBuilder.DropIndex(
                name: "IX_HrEvent_Source_EmployeeId",
                schema: "lifecycle",
                table: "HrEvent");

            migrationBuilder.DropCheckConstraint(
                name: "CK_HrEvent_ContentKeyId_Code",
                schema: "lifecycle",
                table: "HrEvent");

            migrationBuilder.DropColumn(
                name: "ContentKeyId",
                schema: "lifecycle",
                table: "HrEvent");

            migrationBuilder.DropColumn(
                name: "ErasedAtUtc",
                schema: "lifecycle",
                table: "HrEvent");
        }
    }
}
