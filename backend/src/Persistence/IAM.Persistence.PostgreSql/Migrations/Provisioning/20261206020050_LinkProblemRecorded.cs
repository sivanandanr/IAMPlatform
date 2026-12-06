using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IAM.Persistence.PostgreSql.Migrations.Provisioning
{
    /// <inheritdoc />
    public partial class LinkProblemRecorded : Migration
    {
        /// <summary>
        /// DL-120 i: an item blocked as LinkUnverified before this change has no problem code; it gets the fixed code <c>Unrecorded</c>
        /// so the stricter shape can be added. Blocked items never change otherwise, so the guard is switched off for this one
        /// statement only, inside the migration's transaction. Public so a test runs exactly this statement.
        /// </summary>
        public const string Backfill = @"UPDATE provisioning.provisioning_item SET integrity_problem = 'Unrecorded' WHERE state = 'Blocked' AND problem = 'LinkUnverified' AND integrity_problem IS NULL;";

        /// <summary>Switches the item guard off for the backfill only, inside the migration's transaction (DL-120 i).</summary>
        public const string GuardOff = @"ALTER TABLE provisioning.provisioning_item DISABLE TRIGGER tr_provisioning_item_guarded;";

        /// <summary>Switches the item guard back on; on PostgreSQL it fires always, as every guard does (DL-120 j).</summary>
        public const string GuardOn = @"ALTER TABLE provisioning.provisioning_item ENABLE ALWAYS TRIGGER tr_provisioning_item_guarded;";

        /// <summary>The shape this migration adds (DL-120 h). Public so a test runs exactly this statement.</summary>
        public const string Shape = @"ALTER TABLE provisioning.provisioning_item ADD CONSTRAINT ck_provisioning_item_shape CHECK (basis IN ('Approval', 'Birthright') AND (
    (state = 'Blocked' AND problem IS NOT NULL AND connector_key IS NULL AND (
        (basis = 'Approval' AND problem IN ('Integrity', 'NotAuthorized', 'ItemMissing', 'ItemMismatch', 'EntitlementChanged', 'AccountChanged', 'NoAccountName', 'NameInUse', 'ManualWork', 'AccountTaken', 'EntitlementOutOfScope', 'NameNotApproved', 'SodConflict', 'LinkEnded', 'AccountNeedsReview', 'LinkUnverified') AND ((problem = 'Integrity' AND integrity_problem IS NOT NULL AND approval_actions IS NULL) OR (problem = 'LinkUnverified' AND integrity_problem IS NOT NULL AND approval_actions IS NOT NULL AND approval_actions >= 1) OR (problem NOT IN ('Integrity', 'LinkUnverified') AND integrity_problem IS NULL AND approval_actions IS NOT NULL AND approval_actions >= 1)))
        OR (basis = 'Birthright' AND problem IN ('PlanChanged', 'PersonAnonymised', 'NoLongerAutomatic', 'PolicyChanged', 'AccountNameUnavailable', 'EntitlementChanged', 'AccountChanged', 'NameInUse', 'ManualWork', 'AccountTaken', 'EntitlementOutOfScope', 'SodConflict', 'LinkEnded', 'AccountNeedsReview', 'LinkUnverified') AND ((problem = 'LinkUnverified' AND integrity_problem IS NOT NULL) OR (problem <> 'LinkUnverified' AND integrity_problem IS NULL)) AND approval_actions IS NULL)))
    OR (state IN ('Planned', 'Running', 'Succeeded', 'Failed')
        AND ((basis = 'Approval' AND approval_actions IS NOT NULL AND approval_actions >= 1) OR (basis = 'Birthright' AND approval_actions IS NULL))
        AND integrity_problem IS NULL AND connector_key IS NOT NULL AND beneficiary IS NOT NULL AND application_id IS NOT NULL AND entitlement_id IS NOT NULL AND entitlement_version_id IS NOT NULL
        AND ((state = 'Failed' AND problem IS NOT NULL) OR (state <> 'Failed' AND problem IS NULL))
        AND ((account_id IS NOT NULL AND new_account_type IS NULL) OR (account_id IS NULL AND new_account_type IS NOT NULL AND new_account_type IN ('Primary', 'Secondary', 'Service', 'Shared') AND account_name IS NOT NULL)))));";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // DL-120 h: an item blocked as LinkUnverified keeps the link check's problem code, so a changed record is told apart from an
            // ended link. DL-120 i: items blocked before then get a fixed code first.
            migrationBuilder.Sql(@"ALTER TABLE provisioning.provisioning_item DROP CONSTRAINT ck_provisioning_item_shape;");
            migrationBuilder.Sql(GuardOff);
            migrationBuilder.Sql(Backfill);
            migrationBuilder.Sql(GuardOn);
            migrationBuilder.Sql(Shape);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Restores the DL-120 check; only valid on a database holding no LinkUnverified item with a problem code (DL-020).
            migrationBuilder.Sql(@"ALTER TABLE provisioning.provisioning_item DROP CONSTRAINT ck_provisioning_item_shape;");
            migrationBuilder.Sql(@"ALTER TABLE provisioning.provisioning_item ADD CONSTRAINT ck_provisioning_item_shape CHECK (basis IN ('Approval', 'Birthright') AND (
    (state = 'Blocked' AND problem IS NOT NULL AND connector_key IS NULL AND (
        (basis = 'Approval' AND problem IN ('Integrity', 'NotAuthorized', 'ItemMissing', 'ItemMismatch', 'EntitlementChanged', 'AccountChanged', 'NoAccountName', 'NameInUse', 'ManualWork', 'AccountTaken', 'EntitlementOutOfScope', 'NameNotApproved', 'SodConflict', 'LinkEnded', 'AccountNeedsReview', 'LinkUnverified') AND ((problem = 'Integrity' AND integrity_problem IS NOT NULL AND approval_actions IS NULL) OR (problem <> 'Integrity' AND integrity_problem IS NULL AND approval_actions IS NOT NULL AND approval_actions >= 1)))
        OR (basis = 'Birthright' AND problem IN ('PlanChanged', 'PersonAnonymised', 'NoLongerAutomatic', 'PolicyChanged', 'AccountNameUnavailable', 'EntitlementChanged', 'AccountChanged', 'NameInUse', 'ManualWork', 'AccountTaken', 'EntitlementOutOfScope', 'SodConflict', 'LinkEnded', 'AccountNeedsReview', 'LinkUnverified') AND integrity_problem IS NULL AND approval_actions IS NULL)))
    OR (state IN ('Planned', 'Running', 'Succeeded', 'Failed')
        AND ((basis = 'Approval' AND approval_actions IS NOT NULL AND approval_actions >= 1) OR (basis = 'Birthright' AND approval_actions IS NULL))
        AND integrity_problem IS NULL AND connector_key IS NOT NULL AND beneficiary IS NOT NULL AND application_id IS NOT NULL AND entitlement_id IS NOT NULL AND entitlement_version_id IS NOT NULL
        AND ((state = 'Failed' AND problem IS NOT NULL) OR (state <> 'Failed' AND problem IS NULL))
        AND ((account_id IS NOT NULL AND new_account_type IS NULL) OR (account_id IS NULL AND new_account_type IS NOT NULL AND new_account_type IN ('Primary', 'Secondary', 'Service', 'Shared') AND account_name IS NOT NULL)))));");
        }
    }
}
