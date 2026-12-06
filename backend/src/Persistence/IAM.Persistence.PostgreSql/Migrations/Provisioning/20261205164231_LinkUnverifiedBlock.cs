using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IAM.Persistence.PostgreSql.Migrations.Provisioning
{
    /// <inheritdoc />
    public partial class LinkUnverifiedBlock : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // DL-120: an approved or birthright item may be blocked because a person link it relies on doesn't agree with its audit records.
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

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Restores the DL-119 check; only valid on a database that holds no item blocked for LinkUnverified (DL-020).
            migrationBuilder.Sql(@"ALTER TABLE provisioning.provisioning_item DROP CONSTRAINT ck_provisioning_item_shape;");
            migrationBuilder.Sql(@"ALTER TABLE provisioning.provisioning_item ADD CONSTRAINT ck_provisioning_item_shape CHECK (basis IN ('Approval', 'Birthright') AND (
    (state = 'Blocked' AND problem IS NOT NULL AND connector_key IS NULL AND (
        (basis = 'Approval' AND problem IN ('Integrity', 'NotAuthorized', 'ItemMissing', 'ItemMismatch', 'EntitlementChanged', 'AccountChanged', 'NoAccountName', 'NameInUse', 'ManualWork', 'AccountTaken', 'EntitlementOutOfScope', 'NameNotApproved', 'SodConflict', 'LinkEnded', 'AccountNeedsReview') AND ((problem = 'Integrity' AND integrity_problem IS NOT NULL AND approval_actions IS NULL) OR (problem <> 'Integrity' AND integrity_problem IS NULL AND approval_actions IS NOT NULL AND approval_actions >= 1)))
        OR (basis = 'Birthright' AND problem IN ('PlanChanged', 'PersonAnonymised', 'NoLongerAutomatic', 'PolicyChanged', 'AccountNameUnavailable', 'EntitlementChanged', 'AccountChanged', 'NameInUse', 'ManualWork', 'AccountTaken', 'EntitlementOutOfScope', 'SodConflict', 'LinkEnded', 'AccountNeedsReview') AND integrity_problem IS NULL AND approval_actions IS NULL)))
    OR (state IN ('Planned', 'Running', 'Succeeded', 'Failed')
        AND ((basis = 'Approval' AND approval_actions IS NOT NULL AND approval_actions >= 1) OR (basis = 'Birthright' AND approval_actions IS NULL))
        AND integrity_problem IS NULL AND connector_key IS NOT NULL AND beneficiary IS NOT NULL AND application_id IS NOT NULL AND entitlement_id IS NOT NULL AND entitlement_version_id IS NOT NULL
        AND ((state = 'Failed' AND problem IS NOT NULL) OR (state <> 'Failed' AND problem IS NULL))
        AND ((account_id IS NOT NULL AND new_account_type IS NULL) OR (account_id IS NULL AND new_account_type IS NOT NULL AND new_account_type IN ('Primary', 'Secondary', 'Service', 'Shared') AND account_name IS NOT NULL)))));");
        }
    }
}
