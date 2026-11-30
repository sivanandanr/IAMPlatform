using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IAM.Persistence.SqlServer.Migrations.Lifecycle
{
    /// <inheritdoc />
    public partial class JoinerPlans : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "InboxMessage",
                schema: "lifecycle",
                columns: table => new
                {
                    ConsumerName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false, collation: "Latin1_General_100_BIN2"),
                    MessageId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Type = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false, collation: "Latin1_General_100_BIN2"),
                    Source = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false, collation: "Latin1_General_100_BIN2"),
                    IdempotencyKey = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false, collation: "Latin1_General_100_BIN2"),
                    ReceivedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InboxMessage", x => new { x.ConsumerName, x.MessageId });
                    table.CheckConstraint("CK_InboxMessage_ConsumerName_Code", "DATALENGTH([ConsumerName]) > 0 AND DATALENGTH([ConsumerName]) = DATALENGTH(LTRIM(RTRIM([ConsumerName])))");
                    table.CheckConstraint("CK_InboxMessage_IdempotencyKey_Code", "DATALENGTH([IdempotencyKey]) > 0 AND DATALENGTH([IdempotencyKey]) = DATALENGTH(LTRIM(RTRIM([IdempotencyKey])))");
                    table.CheckConstraint("CK_InboxMessage_Source_Code", "DATALENGTH([Source]) > 0 AND DATALENGTH([Source]) = DATALENGTH(LTRIM(RTRIM([Source])))");
                    table.CheckConstraint("CK_InboxMessage_Type_Code", "DATALENGTH([Type]) > 0 AND DATALENGTH([Type]) = DATALENGTH(LTRIM(RTRIM([Type])))");
                });

            migrationBuilder.CreateTable(
                name: "JoinerPlan",
                schema: "lifecycle",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    HrEventId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PersonId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Source = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false, collation: "Latin1_General_100_BIN2"),
                    SourceEventId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false, collation: "Latin1_General_100_BIN2"),
                    CorrelationId = table.Column<string>(type: "nchar(32)", fixedLength: true, maxLength: 32, nullable: false, collation: "Latin1_General_100_BIN2"),
                    Outcome = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false, collation: "Latin1_General_100_BIN2"),
                    StartDate = table.Column<DateOnly>(type: "date", nullable: false),
                    LeadTimeDays = table.Column<int>(type: "int", nullable: false),
                    PlannedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_JoinerPlan", x => x.Id);
                    table.CheckConstraint("CK_JoinerPlan_CorrelationId_Code", "DATALENGTH([CorrelationId]) > 0 AND DATALENGTH([CorrelationId]) = DATALENGTH(LTRIM(RTRIM([CorrelationId])))");
                    table.CheckConstraint("CK_JoinerPlan_Outcome_Code", "DATALENGTH([Outcome]) > 0 AND DATALENGTH([Outcome]) = DATALENGTH(LTRIM(RTRIM([Outcome])))");
                    table.CheckConstraint("CK_JoinerPlan_Source_Code", "DATALENGTH([Source]) > 0 AND DATALENGTH([Source]) = DATALENGTH(LTRIM(RTRIM([Source])))");
                    table.CheckConstraint("CK_JoinerPlan_SourceEventId_Code", "DATALENGTH([SourceEventId]) > 0 AND DATALENGTH([SourceEventId]) = DATALENGTH(LTRIM(RTRIM([SourceEventId])))");
                    table.ForeignKey(
                        name: "FK_JoinerPlan_HrEvent_HrEventId",
                        column: x => x.HrEventId,
                        principalSchema: "lifecycle",
                        principalTable: "HrEvent",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "JoinerPlanItem",
                schema: "lifecycle",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PlanId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PolicyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PolicyKey = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false, collation: "Latin1_General_100_BIN2"),
                    PolicyVersionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PolicyVersionNumber = table.Column<int>(type: "int", nullable: false),
                    PolicyContentHash = table.Column<string>(type: "nchar(64)", fixedLength: true, maxLength: 64, nullable: false, collation: "Latin1_General_100_BIN2"),
                    PolicyCompiledHash = table.Column<string>(type: "nchar(64)", fixedLength: true, maxLength: 64, nullable: false, collation: "Latin1_General_100_BIN2"),
                    EntitlementId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    EntitlementVersion = table.Column<int>(type: "int", nullable: true),
                    EntitlementContentHash = table.Column<string>(type: "nchar(64)", fixedLength: true, maxLength: 64, nullable: true, collation: "Latin1_General_100_BIN2"),
                    Classification = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false, collation: "Latin1_General_100_BIN2"),
                    Reason = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: true, collation: "Latin1_General_100_BIN2"),
                    SodRuleId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    SodRuleContentHash = table.Column<string>(type: "nchar(64)", fixedLength: true, maxLength: 64, nullable: true, collation: "Latin1_General_100_BIN2"),
                    ProvisionFrom = table.Column<DateOnly>(type: "date", nullable: true),
                    Evidence = table.Column<string>(type: "nvarchar(max)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_JoinerPlanItem", x => x.Id);
                    table.CheckConstraint("CK_JoinerPlanItem_Classification_Code", "DATALENGTH([Classification]) > 0 AND DATALENGTH([Classification]) = DATALENGTH(LTRIM(RTRIM([Classification])))");
                    table.CheckConstraint("CK_JoinerPlanItem_EntitlementContentHash_Code", "DATALENGTH([EntitlementContentHash]) > 0 AND DATALENGTH([EntitlementContentHash]) = DATALENGTH(LTRIM(RTRIM([EntitlementContentHash])))");
                    table.CheckConstraint("CK_JoinerPlanItem_PolicyCompiledHash_Code", "DATALENGTH([PolicyCompiledHash]) > 0 AND DATALENGTH([PolicyCompiledHash]) = DATALENGTH(LTRIM(RTRIM([PolicyCompiledHash])))");
                    table.CheckConstraint("CK_JoinerPlanItem_PolicyContentHash_Code", "DATALENGTH([PolicyContentHash]) > 0 AND DATALENGTH([PolicyContentHash]) = DATALENGTH(LTRIM(RTRIM([PolicyContentHash])))");
                    table.CheckConstraint("CK_JoinerPlanItem_PolicyKey_Code", "DATALENGTH([PolicyKey]) > 0 AND DATALENGTH([PolicyKey]) = DATALENGTH(LTRIM(RTRIM([PolicyKey])))");
                    table.CheckConstraint("CK_JoinerPlanItem_Reason_Code", "DATALENGTH([Reason]) > 0 AND DATALENGTH([Reason]) = DATALENGTH(LTRIM(RTRIM([Reason])))");
                    table.CheckConstraint("CK_JoinerPlanItem_SodRuleContentHash_Code", "DATALENGTH([SodRuleContentHash]) > 0 AND DATALENGTH([SodRuleContentHash]) = DATALENGTH(LTRIM(RTRIM([SodRuleContentHash])))");
                    table.ForeignKey(
                        name: "FK_JoinerPlanItem_JoinerPlan_PlanId",
                        column: x => x.PlanId,
                        principalSchema: "lifecycle",
                        principalTable: "JoinerPlan",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_InboxMessage_ConsumerName_Source_IdempotencyKey",
                schema: "lifecycle",
                table: "InboxMessage",
                columns: new[] { "ConsumerName", "Source", "IdempotencyKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_JoinerPlan_HrEventId",
                schema: "lifecycle",
                table: "JoinerPlan",
                column: "HrEventId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_JoinerPlan_PersonId",
                schema: "lifecycle",
                table: "JoinerPlan",
                column: "PersonId");

            migrationBuilder.CreateIndex(
                name: "IX_JoinerPlanItem_Classification_ProvisionFrom",
                schema: "lifecycle",
                table: "JoinerPlanItem",
                columns: new[] { "Classification", "ProvisionFrom" });

            migrationBuilder.CreateIndex(
                name: "IX_JoinerPlanItem_PlanId",
                schema: "lifecycle",
                table: "JoinerPlanItem",
                column: "PlanId");

            // Hand-written guards (DL-114): plans, items and the inbox are append-only.
            migrationBuilder.Sql(@"ALTER TABLE [lifecycle].[JoinerPlan] ADD CONSTRAINT [CK_JoinerPlan_Shape] CHECK ([Outcome] IN (N'Planned', N'PersonAnonymised') AND [LeadTimeDays] BETWEEN 0 AND 30
    AND LEN([CorrelationId]) = 32 AND [CorrelationId] COLLATE Latin1_General_100_BIN2 NOT LIKE '%[^0-9a-f]%');");
            migrationBuilder.Sql(@"ALTER TABLE [lifecycle].[JoinerPlanItem] ADD CONSTRAINT [CK_JoinerPlanItem_Shape] CHECK (
    [Classification] IN (N'BIRTHRIGHT_AUTO', N'REQUEST_APPROVAL', N'EXCEPTION_APPROVAL', N'BLOCKED', N'NOT_ELIGIBLE')
    AND ([Reason] IS NULL OR [Reason] IN (N'MissingOrStaleData', N'ConditionNotMet', N'PolicyHeld', N'EvaluationHeld', N'EntitlementUnavailable', N'EntitlementChanged', N'EntitlementPrivileged', N'EntitlementHighRisk', N'SodConflict'))
    AND (([Classification] = N'BIRTHRIGHT_AUTO' AND [Reason] IS NULL AND [ProvisionFrom] IS NOT NULL)
      OR ([Classification] <> N'BIRTHRIGHT_AUTO' AND [Reason] IS NOT NULL AND [ProvisionFrom] IS NULL))
    AND (([Reason] = N'PolicyHeld' AND [EntitlementId] IS NULL AND [EntitlementVersion] IS NULL AND [EntitlementContentHash] IS NULL)
      OR (ISNULL([Reason], N'') <> N'PolicyHeld' AND [EntitlementId] IS NOT NULL AND [EntitlementVersion] >= 1 AND LEN([EntitlementContentHash]) = 64 AND [EntitlementContentHash] COLLATE Latin1_General_100_BIN2 NOT LIKE '%[^0-9a-f]%'))
    AND (([Reason] = N'SodConflict' AND [Classification] = N'EXCEPTION_APPROVAL' AND [SodRuleId] IS NOT NULL AND LEN([SodRuleContentHash]) = 64 AND [SodRuleContentHash] COLLATE Latin1_General_100_BIN2 NOT LIKE '%[^0-9a-f]%')
      OR (ISNULL([Reason], N'') <> N'SodConflict' AND [SodRuleId] IS NULL AND [SodRuleContentHash] IS NULL))
    AND [PolicyVersionNumber] >= 1 AND LEN([PolicyContentHash]) = 64 AND [PolicyContentHash] COLLATE Latin1_General_100_BIN2 NOT LIKE '%[^0-9a-f]%' AND LEN([PolicyCompiledHash]) = 64 AND [PolicyCompiledHash] COLLATE Latin1_General_100_BIN2 NOT LIKE '%[^0-9a-f]%'
    AND LEN([Evidence]) BETWEEN 1 AND 32768);");
            migrationBuilder.Sql(@"ALTER TABLE [lifecycle].[InboxMessage] ADD CONSTRAINT [CK_InboxMessage_Consumer] CHECK ([ConsumerName] = N'lifecycle.joiner_plans');");
            migrationBuilder.Sql(@"CREATE TRIGGER [lifecycle].[TR_JoinerPlan_AppendOnly] ON [lifecycle].[JoinerPlan]
AFTER UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    THROW 51619, 'lifecycle.JoinerPlan is append-only (DL-114).', 1;
END;");
            migrationBuilder.Sql(@"CREATE TRIGGER [lifecycle].[TR_JoinerPlanItem_AppendOnly] ON [lifecycle].[JoinerPlanItem]
AFTER UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    THROW 51620, 'lifecycle.JoinerPlanItem is append-only (DL-114).', 1;
END;");
            migrationBuilder.Sql(@"CREATE TRIGGER [lifecycle].[TR_InboxMessage_AppendOnly] ON [lifecycle].[InboxMessage]
AFTER UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    THROW 51621, 'lifecycle.InboxMessage is append-only (DL-114).', 1;
END;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Drops the guards; only valid on a database that holds no plan worth keeping (DL-020).
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS [lifecycle].[TR_InboxMessage_AppendOnly];");
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS [lifecycle].[TR_JoinerPlanItem_AppendOnly];");
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS [lifecycle].[TR_JoinerPlan_AppendOnly];");
            migrationBuilder.DropTable(
                name: "InboxMessage",
                schema: "lifecycle");

            migrationBuilder.DropTable(
                name: "JoinerPlanItem",
                schema: "lifecycle");

            migrationBuilder.DropTable(
                name: "JoinerPlan",
                schema: "lifecycle");
        }
    }
}
