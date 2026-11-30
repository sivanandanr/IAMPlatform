using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IAM.Persistence.PostgreSql.Migrations.Lifecycle
{
    /// <inheritdoc />
    public partial class JoinerPlans : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "inbox_message",
                schema: "lifecycle",
                columns: table => new
                {
                    consumer_name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false, collation: "C"),
                    message_id = table.Column<Guid>(type: "uuid", nullable: false),
                    type = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false, collation: "C"),
                    source = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false, collation: "C"),
                    idempotency_key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false, collation: "C"),
                    received_at_utc = table.Column<DateTimeOffset>(type: "timestamp(6) with time zone", precision: 6, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_inbox_message", x => new { x.consumer_name, x.message_id });
                    table.CheckConstraint("ck_inbox_message_consumer_name_code", "\"consumer_name\" <> '' AND \"consumer_name\" = btrim(\"consumer_name\")");
                    table.CheckConstraint("ck_inbox_message_idempotency_key_code", "\"idempotency_key\" <> '' AND \"idempotency_key\" = btrim(\"idempotency_key\")");
                    table.CheckConstraint("ck_inbox_message_source_code", "\"source\" <> '' AND \"source\" = btrim(\"source\")");
                    table.CheckConstraint("ck_inbox_message_type_code", "\"type\" <> '' AND \"type\" = btrim(\"type\")");
                });

            migrationBuilder.CreateTable(
                name: "joiner_plan",
                schema: "lifecycle",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    hr_event_id = table.Column<Guid>(type: "uuid", nullable: false),
                    person_id = table.Column<Guid>(type: "uuid", nullable: false),
                    source = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    source_event_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    correlation_id = table.Column<string>(type: "character(32)", fixedLength: true, maxLength: 32, nullable: false, collation: "C"),
                    outcome = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false, collation: "C"),
                    start_date = table.Column<DateOnly>(type: "date", nullable: false),
                    lead_time_days = table.Column<int>(type: "integer", nullable: false),
                    planned_at_utc = table.Column<DateTimeOffset>(type: "timestamp(6) with time zone", precision: 6, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_joiner_plan", x => x.id);
                    table.CheckConstraint("ck_joiner_plan_correlation_id_code", "\"correlation_id\" <> '' AND \"correlation_id\" = btrim(\"correlation_id\")");
                    table.CheckConstraint("ck_joiner_plan_outcome_code", "\"outcome\" <> '' AND \"outcome\" = btrim(\"outcome\")");
                    table.CheckConstraint("ck_joiner_plan_source_code", "\"source\" <> '' AND \"source\" = btrim(\"source\")");
                    table.CheckConstraint("ck_joiner_plan_source_event_id_code", "\"source_event_id\" <> '' AND \"source_event_id\" = btrim(\"source_event_id\")");
                    table.ForeignKey(
                        name: "fk_joiner_plan_hr_event_hr_event_id",
                        column: x => x.hr_event_id,
                        principalSchema: "lifecycle",
                        principalTable: "hr_event",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "joiner_plan_item",
                schema: "lifecycle",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    plan_id = table.Column<Guid>(type: "uuid", nullable: false),
                    policy_id = table.Column<Guid>(type: "uuid", nullable: false),
                    policy_key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    policy_version_id = table.Column<Guid>(type: "uuid", nullable: false),
                    policy_version_number = table.Column<int>(type: "integer", nullable: false),
                    policy_content_hash = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false, collation: "C"),
                    policy_compiled_hash = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false, collation: "C"),
                    entitlement_id = table.Column<Guid>(type: "uuid", nullable: true),
                    entitlement_version = table.Column<int>(type: "integer", nullable: true),
                    entitlement_content_hash = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: true, collation: "C"),
                    classification = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false, collation: "C"),
                    reason = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true, collation: "C"),
                    sod_rule_id = table.Column<Guid>(type: "uuid", nullable: true),
                    sod_rule_content_hash = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: true, collation: "C"),
                    provision_from = table.Column<DateOnly>(type: "date", nullable: true),
                    evidence = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_joiner_plan_item", x => x.id);
                    table.CheckConstraint("ck_joiner_plan_item_classification_code", "\"classification\" <> '' AND \"classification\" = btrim(\"classification\")");
                    table.CheckConstraint("ck_joiner_plan_item_entitlement_content_hash_code", "\"entitlement_content_hash\" <> '' AND \"entitlement_content_hash\" = btrim(\"entitlement_content_hash\")");
                    table.CheckConstraint("ck_joiner_plan_item_policy_compiled_hash_code", "\"policy_compiled_hash\" <> '' AND \"policy_compiled_hash\" = btrim(\"policy_compiled_hash\")");
                    table.CheckConstraint("ck_joiner_plan_item_policy_content_hash_code", "\"policy_content_hash\" <> '' AND \"policy_content_hash\" = btrim(\"policy_content_hash\")");
                    table.CheckConstraint("ck_joiner_plan_item_policy_key_code", "\"policy_key\" <> '' AND \"policy_key\" = btrim(\"policy_key\")");
                    table.CheckConstraint("ck_joiner_plan_item_reason_code", "\"reason\" <> '' AND \"reason\" = btrim(\"reason\")");
                    table.CheckConstraint("ck_joiner_plan_item_sod_rule_content_hash_code", "\"sod_rule_content_hash\" <> '' AND \"sod_rule_content_hash\" = btrim(\"sod_rule_content_hash\")");
                    table.ForeignKey(
                        name: "fk_joiner_plan_item_joiner_plan_plan_id",
                        column: x => x.plan_id,
                        principalSchema: "lifecycle",
                        principalTable: "joiner_plan",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_inbox_message_consumer_name_source_idempotency_key",
                schema: "lifecycle",
                table: "inbox_message",
                columns: new[] { "consumer_name", "source", "idempotency_key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_joiner_plan_hr_event_id",
                schema: "lifecycle",
                table: "joiner_plan",
                column: "hr_event_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_joiner_plan_person_id",
                schema: "lifecycle",
                table: "joiner_plan",
                column: "person_id");

            migrationBuilder.CreateIndex(
                name: "ix_joiner_plan_item_classification_provision_from",
                schema: "lifecycle",
                table: "joiner_plan_item",
                columns: new[] { "classification", "provision_from" });

            migrationBuilder.CreateIndex(
                name: "ix_joiner_plan_item_plan_id",
                schema: "lifecycle",
                table: "joiner_plan_item",
                column: "plan_id");

            // Hand-written guards (DL-114): plans, items and the inbox are append-only.
            migrationBuilder.Sql(@"ALTER TABLE lifecycle.joiner_plan ADD CONSTRAINT ck_joiner_plan_shape CHECK (outcome IN ('Planned', 'PersonAnonymised') AND lead_time_days BETWEEN 0 AND 30 AND correlation_id ~ '^[0-9a-f]{32}$');");
            migrationBuilder.Sql(@"ALTER TABLE lifecycle.joiner_plan_item ADD CONSTRAINT ck_joiner_plan_item_shape CHECK (
    classification IN ('BIRTHRIGHT_AUTO', 'REQUEST_APPROVAL', 'EXCEPTION_APPROVAL', 'BLOCKED', 'NOT_ELIGIBLE')
    AND (reason IS NULL OR reason IN ('MissingOrStaleData', 'ConditionNotMet', 'PolicyHeld', 'EvaluationHeld', 'EntitlementUnavailable', 'EntitlementChanged', 'EntitlementPrivileged', 'EntitlementHighRisk', 'SodConflict'))
    AND ((classification = 'BIRTHRIGHT_AUTO' AND reason IS NULL AND provision_from IS NOT NULL)
      OR (classification <> 'BIRTHRIGHT_AUTO' AND reason IS NOT NULL AND provision_from IS NULL))
    AND ((reason = 'PolicyHeld' AND entitlement_id IS NULL AND entitlement_version IS NULL AND entitlement_content_hash IS NULL)
      OR (reason IS DISTINCT FROM 'PolicyHeld' AND entitlement_id IS NOT NULL AND entitlement_version >= 1 AND entitlement_content_hash ~ '^[0-9a-f]{64}$'))
    AND ((reason = 'SodConflict' AND classification = 'EXCEPTION_APPROVAL' AND sod_rule_id IS NOT NULL AND sod_rule_content_hash ~ '^[0-9a-f]{64}$')
      OR (reason IS DISTINCT FROM 'SodConflict' AND sod_rule_id IS NULL AND sod_rule_content_hash IS NULL))
    AND policy_version_number >= 1 AND policy_content_hash ~ '^[0-9a-f]{64}$' AND policy_compiled_hash ~ '^[0-9a-f]{64}$'
    AND length(evidence) BETWEEN 1 AND 32768);");
            migrationBuilder.Sql(@"ALTER TABLE lifecycle.inbox_message ADD CONSTRAINT ck_inbox_message_consumer CHECK (consumer_name = 'lifecycle.joiner_plans');");
            migrationBuilder.Sql(@"CREATE FUNCTION lifecycle.reject_joiner_plan_change() RETURNS trigger
LANGUAGE plpgsql
SET search_path = pg_catalog
AS $$
BEGIN
    RAISE EXCEPTION 'lifecycle.joiner_plan is append-only (DL-114)';
END
$$;");
            migrationBuilder.Sql(@"REVOKE ALL ON FUNCTION lifecycle.reject_joiner_plan_change() FROM PUBLIC;");
            migrationBuilder.Sql(@"CREATE TRIGGER tr_joiner_plan_append_only BEFORE UPDATE OR DELETE ON lifecycle.joiner_plan FOR EACH ROW EXECUTE FUNCTION lifecycle.reject_joiner_plan_change();");
            migrationBuilder.Sql(@"CREATE TRIGGER tr_joiner_plan_no_truncate BEFORE TRUNCATE ON lifecycle.joiner_plan FOR EACH STATEMENT EXECUTE FUNCTION lifecycle.reject_joiner_plan_change();");
            migrationBuilder.Sql(@"ALTER TABLE lifecycle.joiner_plan ENABLE ALWAYS TRIGGER tr_joiner_plan_append_only;");
            migrationBuilder.Sql(@"ALTER TABLE lifecycle.joiner_plan ENABLE ALWAYS TRIGGER tr_joiner_plan_no_truncate;");
            migrationBuilder.Sql(@"CREATE FUNCTION lifecycle.reject_joiner_plan_item_change() RETURNS trigger
LANGUAGE plpgsql
SET search_path = pg_catalog
AS $$
BEGIN
    RAISE EXCEPTION 'lifecycle.joiner_plan_item is append-only (DL-114)';
END
$$;");
            migrationBuilder.Sql(@"REVOKE ALL ON FUNCTION lifecycle.reject_joiner_plan_item_change() FROM PUBLIC;");
            migrationBuilder.Sql(@"CREATE TRIGGER tr_joiner_plan_item_append_only BEFORE UPDATE OR DELETE ON lifecycle.joiner_plan_item FOR EACH ROW EXECUTE FUNCTION lifecycle.reject_joiner_plan_item_change();");
            migrationBuilder.Sql(@"CREATE TRIGGER tr_joiner_plan_item_no_truncate BEFORE TRUNCATE ON lifecycle.joiner_plan_item FOR EACH STATEMENT EXECUTE FUNCTION lifecycle.reject_joiner_plan_item_change();");
            migrationBuilder.Sql(@"ALTER TABLE lifecycle.joiner_plan_item ENABLE ALWAYS TRIGGER tr_joiner_plan_item_append_only;");
            migrationBuilder.Sql(@"ALTER TABLE lifecycle.joiner_plan_item ENABLE ALWAYS TRIGGER tr_joiner_plan_item_no_truncate;");
            migrationBuilder.Sql(@"CREATE FUNCTION lifecycle.reject_inbox_message_change() RETURNS trigger
LANGUAGE plpgsql
SET search_path = pg_catalog
AS $$
BEGIN
    RAISE EXCEPTION 'lifecycle.inbox_message is append-only (DL-114)';
END
$$;");
            migrationBuilder.Sql(@"REVOKE ALL ON FUNCTION lifecycle.reject_inbox_message_change() FROM PUBLIC;");
            migrationBuilder.Sql(@"CREATE TRIGGER tr_inbox_message_append_only BEFORE UPDATE OR DELETE ON lifecycle.inbox_message FOR EACH ROW EXECUTE FUNCTION lifecycle.reject_inbox_message_change();");
            migrationBuilder.Sql(@"CREATE TRIGGER tr_inbox_message_no_truncate BEFORE TRUNCATE ON lifecycle.inbox_message FOR EACH STATEMENT EXECUTE FUNCTION lifecycle.reject_inbox_message_change();");
            migrationBuilder.Sql(@"ALTER TABLE lifecycle.inbox_message ENABLE ALWAYS TRIGGER tr_inbox_message_append_only;");
            migrationBuilder.Sql(@"ALTER TABLE lifecycle.inbox_message ENABLE ALWAYS TRIGGER tr_inbox_message_no_truncate;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Drops the guards; only valid on a database that holds no plan worth keeping (DL-020).
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS tr_inbox_message_no_truncate ON lifecycle.inbox_message;");
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS tr_inbox_message_append_only ON lifecycle.inbox_message;");
            migrationBuilder.Sql(@"DROP FUNCTION IF EXISTS lifecycle.reject_inbox_message_change();");
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS tr_joiner_plan_item_no_truncate ON lifecycle.joiner_plan_item;");
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS tr_joiner_plan_item_append_only ON lifecycle.joiner_plan_item;");
            migrationBuilder.Sql(@"DROP FUNCTION IF EXISTS lifecycle.reject_joiner_plan_item_change();");
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS tr_joiner_plan_no_truncate ON lifecycle.joiner_plan;");
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS tr_joiner_plan_append_only ON lifecycle.joiner_plan;");
            migrationBuilder.Sql(@"DROP FUNCTION IF EXISTS lifecycle.reject_joiner_plan_change();");
            migrationBuilder.DropTable(
                name: "inbox_message",
                schema: "lifecycle");

            migrationBuilder.DropTable(
                name: "joiner_plan_item",
                schema: "lifecycle");

            migrationBuilder.DropTable(
                name: "joiner_plan",
                schema: "lifecycle");
        }
    }
}
