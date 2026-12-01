using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IAM.Persistence.SqlServer.Migrations.Provisioning
{
    /// <inheritdoc />
    public partial class BirthrightProvisioning : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Basis",
                schema: "provisioning",
                table: "ProvisioningItem",
                type: "nvarchar(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "Approval",
                collation: "Latin1_General_100_BIN2");

            migrationBuilder.CreateTable(
                name: "BirthrightBasis",
                schema: "provisioning",
                columns: table => new
                {
                    ItemId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PlanId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    HrEventId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PersonId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PolicyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PolicyVersionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PolicyVersionNumber = table.Column<int>(type: "int", nullable: false),
                    PolicyContentHash = table.Column<string>(type: "nchar(64)", fixedLength: true, maxLength: 64, nullable: false, collation: "Latin1_General_100_BIN2"),
                    PolicyCompiledHash = table.Column<string>(type: "nchar(64)", fixedLength: true, maxLength: 64, nullable: false, collation: "Latin1_General_100_BIN2"),
                    EntitlementVersion = table.Column<int>(type: "int", nullable: false),
                    EntitlementContentHash = table.Column<string>(type: "nchar(64)", fixedLength: true, maxLength: 64, nullable: false, collation: "Latin1_General_100_BIN2"),
                    ProvisionFrom = table.Column<DateOnly>(type: "date", nullable: false),
                    Evidence = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    RecordedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BirthrightBasis", x => x.ItemId);
                    table.CheckConstraint("CK_BirthrightBasis_EntitlementContentHash_Code", "DATALENGTH([EntitlementContentHash]) > 0 AND DATALENGTH([EntitlementContentHash]) = DATALENGTH(LTRIM(RTRIM([EntitlementContentHash])))");
                    table.CheckConstraint("CK_BirthrightBasis_PolicyCompiledHash_Code", "DATALENGTH([PolicyCompiledHash]) > 0 AND DATALENGTH([PolicyCompiledHash]) = DATALENGTH(LTRIM(RTRIM([PolicyCompiledHash])))");
                    table.CheckConstraint("CK_BirthrightBasis_PolicyContentHash_Code", "DATALENGTH([PolicyContentHash]) > 0 AND DATALENGTH([PolicyContentHash]) = DATALENGTH(LTRIM(RTRIM([PolicyContentHash])))");
                    table.ForeignKey(
                        name: "FK_BirthrightBasis_ProvisioningItem_ItemId",
                        column: x => x.ItemId,
                        principalSchema: "provisioning",
                        principalTable: "ProvisioningItem",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_ProvisioningItem_Basis_Code",
                schema: "provisioning",
                table: "ProvisioningItem",
                sql: "DATALENGTH([Basis]) > 0 AND DATALENGTH([Basis]) = DATALENGTH(LTRIM(RTRIM([Basis])))");

            migrationBuilder.CreateIndex(
                name: "IX_BirthrightBasis_PersonId",
                schema: "provisioning",
                table: "BirthrightBasis",
                column: "PersonId");

            // Hand-written guards (DL-115).
            migrationBuilder.Sql(@"ALTER TABLE [provisioning].[ProvisioningItem] DROP CONSTRAINT [CK_ProvisioningItem_Shape];");
            migrationBuilder.Sql(@"ALTER TABLE [provisioning].[ProvisioningItem] ADD CONSTRAINT [CK_ProvisioningItem_Shape] CHECK ([Basis] IN (N'Approval', N'Birthright') AND (
    ([State] = N'Blocked' AND [Problem] IS NOT NULL AND [ConnectorKey] IS NULL AND (
        ([Basis] = N'Approval' AND [Problem] IN (N'Integrity', N'NotAuthorized', N'ItemMissing', N'ItemMismatch', N'EntitlementChanged', N'AccountChanged', N'NoAccountName', N'NameInUse', N'ManualWork', N'AccountTaken', N'EntitlementOutOfScope', N'NameNotApproved') AND (([Problem] = N'Integrity' AND [IntegrityProblem] IS NOT NULL AND [ApprovalActions] IS NULL) OR ([Problem] <> N'Integrity' AND [IntegrityProblem] IS NULL AND [ApprovalActions] IS NOT NULL AND [ApprovalActions] >= 1)))
        OR ([Basis] = N'Birthright' AND [Problem] IN (N'PlanChanged', N'PersonAnonymised', N'NoLongerAutomatic', N'PolicyChanged', N'AccountNameUnavailable', N'EntitlementChanged', N'AccountChanged', N'NameInUse', N'ManualWork', N'AccountTaken', N'EntitlementOutOfScope') AND [IntegrityProblem] IS NULL AND [ApprovalActions] IS NULL)))
    OR ([State] IN (N'Planned', N'Running', N'Succeeded', N'Failed')
        AND (([Basis] = N'Approval' AND [ApprovalActions] IS NOT NULL AND [ApprovalActions] >= 1) OR ([Basis] = N'Birthright' AND [ApprovalActions] IS NULL))
        AND [IntegrityProblem] IS NULL AND [ConnectorKey] IS NOT NULL AND [Beneficiary] IS NOT NULL AND [ApplicationId] IS NOT NULL AND [EntitlementId] IS NOT NULL AND [EntitlementVersionId] IS NOT NULL
        AND (([State] = N'Failed' AND [Problem] IS NOT NULL) OR ([State] <> N'Failed' AND [Problem] IS NULL))
        AND (([AccountId] IS NOT NULL AND [NewAccountType] IS NULL) OR ([AccountId] IS NULL AND [NewAccountType] IS NOT NULL AND [NewAccountType] IN (N'Primary', N'Secondary', N'Service', N'Shared') AND [AccountName] IS NOT NULL)))));");
            migrationBuilder.Sql(@"ALTER TABLE [provisioning].[BirthrightBasis] ADD CONSTRAINT [CK_BirthrightBasis_Shape] CHECK ([PolicyVersionNumber] >= 1 AND [EntitlementVersion] >= 1
    AND LEN([PolicyContentHash]) = 64 AND [PolicyContentHash] COLLATE Latin1_General_100_BIN2 NOT LIKE '%[^0-9a-f]%' AND LEN([PolicyCompiledHash]) = 64 AND [PolicyCompiledHash] COLLATE Latin1_General_100_BIN2 NOT LIKE '%[^0-9a-f]%'
    AND LEN([EntitlementContentHash]) = 64 AND [EntitlementContentHash] COLLATE Latin1_General_100_BIN2 NOT LIKE '%[^0-9a-f]%' AND LEN([Evidence]) BETWEEN 1 AND 32768);");
            migrationBuilder.Sql(@"CREATE TRIGGER [provisioning].[TR_ProvisioningItem_Basis] ON [provisioning].[ProvisioningItem]
AFTER UPDATE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (SELECT 1 FROM inserted i JOIN deleted d ON d.[Id] = i.[Id] WHERE i.[Basis] <> d.[Basis])
        THROW 51543, 'What authorises a provisioning item never changes (DL-115).', 1;
END;");
            migrationBuilder.Sql(@"CREATE TRIGGER [provisioning].[TR_BirthrightBasis_AppendOnly] ON [provisioning].[BirthrightBasis]
AFTER INSERT, UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (SELECT 1 FROM deleted)
        THROW 51544, 'provisioning.BirthrightBasis is append-only (DL-115).', 1;
    IF EXISTS (SELECT 1 FROM inserted b WHERE NOT EXISTS (
            SELECT 1 FROM [provisioning].[ProvisioningItem] i WITH (READCOMMITTEDLOCK) WHERE i.[Id] = b.[ItemId] AND i.[Basis] = N'Birthright'))
        THROW 51545, 'A birthright basis belongs to a birthright item (DL-115).', 1;
END;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Restores the earlier shape; only valid on a database that holds no birthright item (DL-020).
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS [provisioning].[TR_BirthrightBasis_AppendOnly];");
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS [provisioning].[TR_ProvisioningItem_Basis];");
            migrationBuilder.Sql(@"ALTER TABLE [provisioning].[ProvisioningItem] DROP CONSTRAINT [CK_ProvisioningItem_Shape];");
            migrationBuilder.Sql(@"ALTER TABLE [provisioning].[ProvisioningItem] ADD CONSTRAINT [CK_ProvisioningItem_Shape] CHECK (([State] = N'Blocked' AND [Problem] IS NOT NULL AND [Problem] IN (N'Integrity', N'NotAuthorized', N'ItemMissing', N'ItemMismatch', N'EntitlementChanged', N'AccountChanged', N'NoAccountName', N'NameInUse', N'ManualWork', N'AccountTaken', N'EntitlementOutOfScope', N'NameNotApproved') AND [ConnectorKey] IS NULL AND (([Problem] = N'Integrity' AND [IntegrityProblem] IS NOT NULL AND [ApprovalActions] IS NULL) OR ([Problem] <> N'Integrity' AND [IntegrityProblem] IS NULL AND [ApprovalActions] IS NOT NULL AND [ApprovalActions] >= 1))) OR ([State] IN (N'Planned', N'Running', N'Succeeded', N'Failed') AND [ApprovalActions] IS NOT NULL AND [ApprovalActions] >= 1 AND [IntegrityProblem] IS NULL AND [ConnectorKey] IS NOT NULL AND [Beneficiary] IS NOT NULL AND [ApplicationId] IS NOT NULL AND [EntitlementId] IS NOT NULL AND [EntitlementVersionId] IS NOT NULL AND (([State] = N'Failed' AND [Problem] IS NOT NULL) OR ([State] <> N'Failed' AND [Problem] IS NULL)) AND (([AccountId] IS NOT NULL AND [NewAccountType] IS NULL) OR ([AccountId] IS NULL AND [NewAccountType] IS NOT NULL AND [NewAccountType] IN (N'Primary', N'Secondary', N'Service', N'Shared') AND [AccountName] IS NOT NULL))));");
            migrationBuilder.DropTable(
                name: "BirthrightBasis",
                schema: "provisioning");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ProvisioningItem_Basis_Code",
                schema: "provisioning",
                table: "ProvisioningItem");

            migrationBuilder.DropColumn(
                name: "Basis",
                schema: "provisioning",
                table: "ProvisioningItem");
        }
    }
}
