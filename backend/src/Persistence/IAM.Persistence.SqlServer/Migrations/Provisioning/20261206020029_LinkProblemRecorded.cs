using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IAM.Persistence.SqlServer.Migrations.Provisioning
{
    /// <inheritdoc />
    public partial class LinkProblemRecorded : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // DL-120 h: an item blocked as LinkUnverified keeps the link check's problem code, so a changed record is told apart from an
            // ended link.
            migrationBuilder.Sql(@"ALTER TABLE [provisioning].[ProvisioningItem] DROP CONSTRAINT [CK_ProvisioningItem_Shape];");
            migrationBuilder.Sql(@"ALTER TABLE [provisioning].[ProvisioningItem] ADD CONSTRAINT [CK_ProvisioningItem_Shape] CHECK ([Basis] IN (N'Approval', N'Birthright') AND (
    ([State] = N'Blocked' AND [Problem] IS NOT NULL AND [ConnectorKey] IS NULL AND (
        ([Basis] = N'Approval' AND [Problem] IN (N'Integrity', N'NotAuthorized', N'ItemMissing', N'ItemMismatch', N'EntitlementChanged', N'AccountChanged', N'NoAccountName', N'NameInUse', N'ManualWork', N'AccountTaken', N'EntitlementOutOfScope', N'NameNotApproved', N'SodConflict', N'LinkEnded', N'AccountNeedsReview', N'LinkUnverified') AND (([Problem] = N'Integrity' AND [IntegrityProblem] IS NOT NULL AND [ApprovalActions] IS NULL) OR ([Problem] = N'LinkUnverified' AND [IntegrityProblem] IS NOT NULL AND [ApprovalActions] IS NOT NULL AND [ApprovalActions] >= 1) OR ([Problem] NOT IN (N'Integrity', N'LinkUnverified') AND [IntegrityProblem] IS NULL AND [ApprovalActions] IS NOT NULL AND [ApprovalActions] >= 1)))
        OR ([Basis] = N'Birthright' AND [Problem] IN (N'PlanChanged', N'PersonAnonymised', N'NoLongerAutomatic', N'PolicyChanged', N'AccountNameUnavailable', N'EntitlementChanged', N'AccountChanged', N'NameInUse', N'ManualWork', N'AccountTaken', N'EntitlementOutOfScope', N'SodConflict', N'LinkEnded', N'AccountNeedsReview', N'LinkUnverified') AND (([Problem] = N'LinkUnverified' AND [IntegrityProblem] IS NOT NULL) OR ([Problem] <> N'LinkUnverified' AND [IntegrityProblem] IS NULL)) AND [ApprovalActions] IS NULL)))
    OR ([State] IN (N'Planned', N'Running', N'Succeeded', N'Failed')
        AND (([Basis] = N'Approval' AND [ApprovalActions] IS NOT NULL AND [ApprovalActions] >= 1) OR ([Basis] = N'Birthright' AND [ApprovalActions] IS NULL))
        AND [IntegrityProblem] IS NULL AND [ConnectorKey] IS NOT NULL AND [Beneficiary] IS NOT NULL AND [ApplicationId] IS NOT NULL AND [EntitlementId] IS NOT NULL AND [EntitlementVersionId] IS NOT NULL
        AND (([State] = N'Failed' AND [Problem] IS NOT NULL) OR ([State] <> N'Failed' AND [Problem] IS NULL))
        AND (([AccountId] IS NOT NULL AND [NewAccountType] IS NULL) OR ([AccountId] IS NULL AND [NewAccountType] IS NOT NULL AND [NewAccountType] IN (N'Primary', N'Secondary', N'Service', N'Shared') AND [AccountName] IS NOT NULL)))));");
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
