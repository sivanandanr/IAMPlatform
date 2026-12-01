using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IAM.Persistence.PostgreSql.Migrations.Provisioning
{
    /// <inheritdoc />
    public partial class BirthrightProvisioning : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "basis",
                schema: "provisioning",
                table: "provisioning_item",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "Approval",
                collation: "C");

            migrationBuilder.CreateTable(
                name: "birthright_basis",
                schema: "provisioning",
                columns: table => new
                {
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    plan_id = table.Column<Guid>(type: "uuid", nullable: false),
                    hr_event_id = table.Column<Guid>(type: "uuid", nullable: false),
                    person_id = table.Column<Guid>(type: "uuid", nullable: false),
                    policy_id = table.Column<Guid>(type: "uuid", nullable: false),
                    policy_version_id = table.Column<Guid>(type: "uuid", nullable: false),
                    policy_version_number = table.Column<int>(type: "integer", nullable: false),
                    policy_content_hash = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false, collation: "C"),
                    policy_compiled_hash = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false, collation: "C"),
                    entitlement_version = table.Column<int>(type: "integer", nullable: false),
                    entitlement_content_hash = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false, collation: "C"),
                    provision_from = table.Column<DateOnly>(type: "date", nullable: false),
                    evidence = table.Column<string>(type: "text", nullable: false),
                    recorded_at_utc = table.Column<DateTimeOffset>(type: "timestamp(6) with time zone", precision: 6, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_birthright_basis", x => x.item_id);
                    table.CheckConstraint("ck_birthright_basis_entitlement_content_hash_code", "\"entitlement_content_hash\" <> '' AND \"entitlement_content_hash\" = btrim(\"entitlement_content_hash\")");
                    table.CheckConstraint("ck_birthright_basis_policy_compiled_hash_code", "\"policy_compiled_hash\" <> '' AND \"policy_compiled_hash\" = btrim(\"policy_compiled_hash\")");
                    table.CheckConstraint("ck_birthright_basis_policy_content_hash_code", "\"policy_content_hash\" <> '' AND \"policy_content_hash\" = btrim(\"policy_content_hash\")");
                    table.ForeignKey(
                        name: "fk_birthright_basis_provisioning_item_item_id",
                        column: x => x.item_id,
                        principalSchema: "provisioning",
                        principalTable: "provisioning_item",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_provisioning_item_basis_code",
                schema: "provisioning",
                table: "provisioning_item",
                sql: "\"basis\" <> '' AND \"basis\" = btrim(\"basis\")");

            migrationBuilder.CreateIndex(
                name: "ix_birthright_basis_person_id",
                schema: "provisioning",
                table: "birthright_basis",
                column: "person_id");

            // Hand-written guards (DL-115).
            migrationBuilder.Sql(@"ALTER TABLE provisioning.provisioning_item DROP CONSTRAINT ck_provisioning_item_shape;");
            migrationBuilder.Sql(@"ALTER TABLE provisioning.provisioning_item ADD CONSTRAINT ck_provisioning_item_shape CHECK (basis IN ('Approval', 'Birthright') AND (
    (state = 'Blocked' AND problem IS NOT NULL AND connector_key IS NULL AND (
        (basis = 'Approval' AND problem IN ('Integrity', 'NotAuthorized', 'ItemMissing', 'ItemMismatch', 'EntitlementChanged', 'AccountChanged', 'NoAccountName', 'NameInUse', 'ManualWork', 'AccountTaken', 'EntitlementOutOfScope', 'NameNotApproved') AND ((problem = 'Integrity' AND integrity_problem IS NOT NULL AND approval_actions IS NULL) OR (problem <> 'Integrity' AND integrity_problem IS NULL AND approval_actions IS NOT NULL AND approval_actions >= 1)))
        OR (basis = 'Birthright' AND problem IN ('PlanChanged', 'PersonAnonymised', 'NoLongerAutomatic', 'PolicyChanged', 'AccountNameUnavailable', 'EntitlementChanged', 'AccountChanged', 'NameInUse', 'ManualWork', 'AccountTaken', 'EntitlementOutOfScope') AND integrity_problem IS NULL AND approval_actions IS NULL)))
    OR (state IN ('Planned', 'Running', 'Succeeded', 'Failed')
        AND ((basis = 'Approval' AND approval_actions IS NOT NULL AND approval_actions >= 1) OR (basis = 'Birthright' AND approval_actions IS NULL))
        AND integrity_problem IS NULL AND connector_key IS NOT NULL AND beneficiary IS NOT NULL AND application_id IS NOT NULL AND entitlement_id IS NOT NULL AND entitlement_version_id IS NOT NULL
        AND ((state = 'Failed' AND problem IS NOT NULL) OR (state <> 'Failed' AND problem IS NULL))
        AND ((account_id IS NOT NULL AND new_account_type IS NULL) OR (account_id IS NULL AND new_account_type IS NOT NULL AND new_account_type IN ('Primary', 'Secondary', 'Service', 'Shared') AND account_name IS NOT NULL)))));");
            migrationBuilder.Sql(@"ALTER TABLE provisioning.birthright_basis ADD CONSTRAINT ck_birthright_basis_shape CHECK (policy_version_number >= 1 AND entitlement_version >= 1
    AND policy_content_hash ~ '^[0-9a-f]{64}$' AND policy_compiled_hash ~ '^[0-9a-f]{64}$' AND entitlement_content_hash ~ '^[0-9a-f]{64}$' AND length(evidence) BETWEEN 1 AND 32768);");
            migrationBuilder.Sql(@"CREATE FUNCTION provisioning.keep_provisioning_item_basis() RETURNS trigger
LANGUAGE plpgsql
SET search_path = pg_catalog
AS $$
BEGIN
    IF NEW.basis IS DISTINCT FROM OLD.basis THEN
        RAISE EXCEPTION 'What authorises a provisioning item never changes (DL-115)';
    END IF;
    RETURN NEW;
END
$$;");
            migrationBuilder.Sql(@"REVOKE ALL ON FUNCTION provisioning.keep_provisioning_item_basis() FROM PUBLIC;");
            migrationBuilder.Sql(@"CREATE TRIGGER tr_provisioning_item_basis BEFORE UPDATE ON provisioning.provisioning_item FOR EACH ROW EXECUTE FUNCTION provisioning.keep_provisioning_item_basis();");
            migrationBuilder.Sql(@"ALTER TABLE provisioning.provisioning_item ENABLE ALWAYS TRIGGER tr_provisioning_item_basis;");
            migrationBuilder.Sql(@"CREATE FUNCTION provisioning.guard_birthright_basis() RETURNS trigger
LANGUAGE plpgsql
SET search_path = pg_catalog
AS $$
BEGIN
    IF TG_OP <> 'INSERT' THEN
        RAISE EXCEPTION 'provisioning.birthright_basis is append-only (DL-115)';
    END IF;
    IF NOT EXISTS (SELECT 1 FROM provisioning.provisioning_item i WHERE i.id = NEW.item_id AND i.basis = 'Birthright' FOR SHARE) THEN
        RAISE EXCEPTION 'A birthright basis belongs to a birthright item (DL-115)';
    END IF;
    RETURN NEW;
END
$$;");
            migrationBuilder.Sql(@"REVOKE ALL ON FUNCTION provisioning.guard_birthright_basis() FROM PUBLIC;");
            migrationBuilder.Sql(@"CREATE TRIGGER tr_birthright_basis_append_only BEFORE INSERT OR UPDATE OR DELETE ON provisioning.birthright_basis FOR EACH ROW EXECUTE FUNCTION provisioning.guard_birthright_basis();");
            migrationBuilder.Sql(@"CREATE TRIGGER tr_birthright_basis_no_truncate BEFORE TRUNCATE ON provisioning.birthright_basis FOR EACH STATEMENT EXECUTE FUNCTION provisioning.guard_birthright_basis();");
            migrationBuilder.Sql(@"ALTER TABLE provisioning.birthright_basis ENABLE ALWAYS TRIGGER tr_birthright_basis_append_only;");
            migrationBuilder.Sql(@"ALTER TABLE provisioning.birthright_basis ENABLE ALWAYS TRIGGER tr_birthright_basis_no_truncate;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Restores the earlier shape; only valid on a database that holds no birthright item (DL-020).
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS tr_birthright_basis_no_truncate ON provisioning.birthright_basis;");
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS tr_birthright_basis_append_only ON provisioning.birthright_basis;");
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS tr_provisioning_item_basis ON provisioning.provisioning_item;");
            migrationBuilder.Sql(@"DROP FUNCTION IF EXISTS provisioning.guard_birthright_basis(), provisioning.keep_provisioning_item_basis();");
            migrationBuilder.Sql(@"ALTER TABLE provisioning.provisioning_item DROP CONSTRAINT ck_provisioning_item_shape;");
            migrationBuilder.Sql(@"ALTER TABLE provisioning.provisioning_item ADD CONSTRAINT ck_provisioning_item_shape CHECK ((state = 'Blocked' AND problem IS NOT NULL AND problem IN ('Integrity', 'NotAuthorized', 'ItemMissing', 'ItemMismatch', 'EntitlementChanged', 'AccountChanged', 'NoAccountName', 'NameInUse', 'ManualWork', 'AccountTaken', 'EntitlementOutOfScope', 'NameNotApproved') AND connector_key IS NULL AND ((problem = 'Integrity' AND integrity_problem IS NOT NULL AND approval_actions IS NULL) OR (problem <> 'Integrity' AND integrity_problem IS NULL AND approval_actions IS NOT NULL AND approval_actions >= 1))) OR (state IN ('Planned', 'Running', 'Succeeded', 'Failed') AND approval_actions IS NOT NULL AND approval_actions >= 1 AND integrity_problem IS NULL AND connector_key IS NOT NULL AND beneficiary IS NOT NULL AND application_id IS NOT NULL AND entitlement_id IS NOT NULL AND entitlement_version_id IS NOT NULL AND ((state = 'Failed' AND problem IS NOT NULL) OR (state <> 'Failed' AND problem IS NULL)) AND ((account_id IS NOT NULL AND new_account_type IS NULL) OR (account_id IS NULL AND new_account_type IS NOT NULL AND new_account_type IN ('Primary', 'Secondary', 'Service', 'Shared') AND account_name IS NOT NULL))));");
            migrationBuilder.DropTable(
                name: "birthright_basis",
                schema: "provisioning");

            migrationBuilder.DropCheckConstraint(
                name: "ck_provisioning_item_basis_code",
                schema: "provisioning",
                table: "provisioning_item");

            migrationBuilder.DropColumn(
                name: "basis",
                schema: "provisioning",
                table: "provisioning_item");
        }
    }
}
