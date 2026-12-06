using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IAM.Persistence.SqlServer.Migrations.Provisioning
{
    /// <inheritdoc />
    public partial class LinkProblemRecorded : Migration
    {
        /// <summary>
        /// DL-120 i: an item blocked as LinkUnverified before this change has no problem code; it gets the fixed code <c>Unrecorded</c>
        /// so the stricter shape can be added. Blocked items never change otherwise, so the guard is switched off for this one
        /// statement only, inside the migration's transaction. Public so a test runs exactly this statement.
        /// </summary>
        public const string Backfill = @"UPDATE [provisioning].[ProvisioningItem] SET [IntegrityProblem] = N'Unrecorded' WHERE [State] = N'Blocked' AND [Problem] = N'LinkUnverified' AND [IntegrityProblem] IS NULL;";

        /// <summary>Switches the item guard off for the backfill only, inside the migration's transaction (DL-120 i).</summary>
        public const string GuardOff = @"DISABLE TRIGGER [provisioning].[TR_ProvisioningItem_Guarded] ON [provisioning].[ProvisioningItem];";

        /// <summary>Switches the item guard back on; on PostgreSQL it fires always, as every guard does (DL-120 j).</summary>
        public const string GuardOn = @"ENABLE TRIGGER [provisioning].[TR_ProvisioningItem_Guarded] ON [provisioning].[ProvisioningItem];";

        /// <summary>The shape this migration adds (DL-120 h). Public so a test runs exactly this statement.</summary>
        public const string Shape = @"ALTER TABLE [provisioning].[ProvisioningItem] ADD CONSTRAINT [CK_ProvisioningItem_Shape] CHECK ([Basis] IN (N'Approval', N'Birthright') AND (
    ([State] = N'Blocked' AND [Problem] IS NOT NULL AND [ConnectorKey] IS NULL AND (
        ([Basis] = N'Approval' AND [Problem] IN (N'Integrity', N'NotAuthorized', N'ItemMissing', N'ItemMismatch', N'EntitlementChanged', N'AccountChanged', N'NoAccountName', N'NameInUse', N'ManualWork', N'AccountTaken', N'EntitlementOutOfScope', N'NameNotApproved', N'SodConflict', N'LinkEnded', N'AccountNeedsReview', N'LinkUnverified') AND (([Problem] = N'Integrity' AND [IntegrityProblem] IS NOT NULL AND [ApprovalActions] IS NULL) OR ([Problem] = N'LinkUnverified' AND [IntegrityProblem] IS NOT NULL AND [ApprovalActions] IS NOT NULL AND [ApprovalActions] >= 1) OR ([Problem] NOT IN (N'Integrity', N'LinkUnverified') AND [IntegrityProblem] IS NULL AND [ApprovalActions] IS NOT NULL AND [ApprovalActions] >= 1)))
        OR ([Basis] = N'Birthright' AND [Problem] IN (N'PlanChanged', N'PersonAnonymised', N'NoLongerAutomatic', N'PolicyChanged', N'AccountNameUnavailable', N'EntitlementChanged', N'AccountChanged', N'NameInUse', N'ManualWork', N'AccountTaken', N'EntitlementOutOfScope', N'SodConflict', N'LinkEnded', N'AccountNeedsReview', N'LinkUnverified') AND (([Problem] = N'LinkUnverified' AND [IntegrityProblem] IS NOT NULL) OR ([Problem] <> N'LinkUnverified' AND [IntegrityProblem] IS NULL)) AND [ApprovalActions] IS NULL)))
    OR ([State] IN (N'Planned', N'Running', N'Succeeded', N'Failed')
        AND (([Basis] = N'Approval' AND [ApprovalActions] IS NOT NULL AND [ApprovalActions] >= 1) OR ([Basis] = N'Birthright' AND [ApprovalActions] IS NULL))
        AND [IntegrityProblem] IS NULL AND [ConnectorKey] IS NOT NULL AND [Beneficiary] IS NOT NULL AND [ApplicationId] IS NOT NULL AND [EntitlementId] IS NOT NULL AND [EntitlementVersionId] IS NOT NULL
        AND (([State] = N'Failed' AND [Problem] IS NOT NULL) OR ([State] <> N'Failed' AND [Problem] IS NULL))
        AND (([AccountId] IS NOT NULL AND [NewAccountType] IS NULL) OR ([AccountId] IS NULL AND [NewAccountType] IS NOT NULL AND [NewAccountType] IN (N'Primary', N'Secondary', N'Service', N'Shared') AND [AccountName] IS NOT NULL)))));";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // DL-120 h: an item blocked as LinkUnverified keeps the link check's problem code, so a changed record is told apart from an
            // ended link. DL-120 i: items blocked before then get a fixed code first.
            migrationBuilder.Sql(@"ALTER TABLE [provisioning].[ProvisioningItem] DROP CONSTRAINT [CK_ProvisioningItem_Shape];");
            migrationBuilder.Sql(GuardOff);
            migrationBuilder.Sql(Backfill);
            migrationBuilder.Sql(GuardOn);
            migrationBuilder.Sql(Shape);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Restores the DL-120 check; only valid on a database holding no LinkUnverified item with a problem code (DL-020).
            migrationBuilder.Sql(@"ALTER TABLE [provisioning].[ProvisioningItem] DROP CONSTRAINT [CK_ProvisioningItem_Shape];");
            migrationBuilder.Sql(@"ALTER TABLE [provisioning].[ProvisioningItem] ADD CONSTRAINT [CK_ProvisioningItem_Shape] CHECK ([Basis] IN (N'Approval', N'Birthright') AND (
    ([State] = N'Blocked' AND [Problem] IS NOT NULL AND [ConnectorKey] IS NULL AND (
        ([Basis] = N'Approval' AND [Problem] IN (N'Integrity', N'NotAuthorized', N'ItemMissing', N'ItemMismatch', N'EntitlementChanged', N'AccountChanged', N'NoAccountName', N'NameInUse', N'ManualWork', N'AccountTaken', N'EntitlementOutOfScope', N'NameNotApproved', N'SodConflict', N'LinkEnded', N'AccountNeedsReview', N'LinkUnverified') AND (([Problem] = N'Integrity' AND [IntegrityProblem] IS NOT NULL AND [ApprovalActions] IS NULL) OR ([Problem] <> N'Integrity' AND [IntegrityProblem] IS NULL AND [ApprovalActions] IS NOT NULL AND [ApprovalActions] >= 1)))
        OR ([Basis] = N'Birthright' AND [Problem] IN (N'PlanChanged', N'PersonAnonymised', N'NoLongerAutomatic', N'PolicyChanged', N'AccountNameUnavailable', N'EntitlementChanged', N'AccountChanged', N'NameInUse', N'ManualWork', N'AccountTaken', N'EntitlementOutOfScope', N'SodConflict', N'LinkEnded', N'AccountNeedsReview', N'LinkUnverified') AND [IntegrityProblem] IS NULL AND [ApprovalActions] IS NULL)))
    OR ([State] IN (N'Planned', N'Running', N'Succeeded', N'Failed')
        AND (([Basis] = N'Approval' AND [ApprovalActions] IS NOT NULL AND [ApprovalActions] >= 1) OR ([Basis] = N'Birthright' AND [ApprovalActions] IS NULL))
        AND [IntegrityProblem] IS NULL AND [ConnectorKey] IS NOT NULL AND [Beneficiary] IS NOT NULL AND [ApplicationId] IS NOT NULL AND [EntitlementId] IS NOT NULL AND [EntitlementVersionId] IS NOT NULL
        AND (([State] = N'Failed' AND [Problem] IS NOT NULL) OR ([State] <> N'Failed' AND [Problem] IS NULL))
        AND (([AccountId] IS NOT NULL AND [NewAccountType] IS NULL) OR ([AccountId] IS NULL AND [NewAccountType] IS NOT NULL AND [NewAccountType] IN (N'Primary', N'Secondary', N'Service', N'Shared') AND [AccountName] IS NOT NULL)))));");
        }
    }
}
