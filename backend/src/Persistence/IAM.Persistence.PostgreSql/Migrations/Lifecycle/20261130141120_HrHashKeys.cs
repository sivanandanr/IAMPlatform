using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IAM.Persistence.PostgreSql.Migrations.Lifecycle
{
    /// <inheritdoc />
    public partial class HrHashKeys : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "content_key_id",
                schema: "lifecycle",
                table: "hr_event",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true,
                collation: "C");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "erased_at_utc",
                schema: "lifecycle",
                table: "hr_event",
                type: "timestamp(6) with time zone",
                precision: 6,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "anonymised_employee",
                schema: "lifecycle",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    source = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    marker = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false, collation: "C"),
                    key_id = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false, collation: "C"),
                    person_id = table.Column<Guid>(type: "uuid", nullable: false),
                    erased_events = table.Column<int>(type: "integer", nullable: false),
                    erased_at_utc = table.Column<DateTimeOffset>(type: "timestamp(6) with time zone", precision: 6, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_anonymised_employee", x => x.id);
                    table.CheckConstraint("ck_anonymised_employee_key_id_code", "\"key_id\" <> '' AND \"key_id\" = btrim(\"key_id\")");
                    table.CheckConstraint("ck_anonymised_employee_marker_code", "\"marker\" <> '' AND \"marker\" = btrim(\"marker\")");
                    table.CheckConstraint("ck_anonymised_employee_source_code", "\"source\" <> '' AND \"source\" = btrim(\"source\")");
                });

            migrationBuilder.CreateIndex(
                name: "ix_hr_event_person_id",
                schema: "lifecycle",
                table: "hr_event",
                column: "person_id");

            migrationBuilder.CreateIndex(
                name: "ix_hr_event_source_employee_id",
                schema: "lifecycle",
                table: "hr_event",
                columns: new[] { "source", "employee_id" });

            migrationBuilder.AddCheckConstraint(
                name: "ck_hr_event_content_key_id_code",
                schema: "lifecycle",
                table: "hr_event",
                sql: "\"content_key_id\" <> '' AND \"content_key_id\" = btrim(\"content_key_id\")");

            migrationBuilder.CreateIndex(
                name: "ix_anonymised_employee_person_id",
                schema: "lifecycle",
                table: "anonymised_employee",
                column: "person_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_anonymised_employee_source_marker",
                schema: "lifecycle",
                table: "anonymised_employee",
                columns: new[] { "source", "marker" },
                unique: true);

            // Hand-written guards (DL-113).
            migrationBuilder.Sql(@"ALTER TABLE lifecycle.hr_event ADD CONSTRAINT ck_hr_event_keys CHECK ((content_key_id IS NULL OR content_key_id ~ '^[a-z0-9-]{1,32}$') AND (erased_at_utc IS NULL OR employee_id IS NULL));");
            migrationBuilder.Sql(@"ALTER TABLE lifecycle.anonymised_employee ADD CONSTRAINT ck_anonymised_employee_shape CHECK (source ~ '^[a-z][a-z0-9_]{0,63}$' AND marker ~ '^[0-9a-f]{64}$' AND key_id ~ '^[a-z0-9-]{1,32}$' AND erased_events >= 0);");
            migrationBuilder.Sql(@"CREATE FUNCTION lifecycle.reject_anonymised_employee_change() RETURNS trigger
LANGUAGE plpgsql
SET search_path = pg_catalog
AS $$
BEGIN
    RAISE EXCEPTION 'lifecycle.anonymised_employee is append-only (DL-113)';
END
$$;");
            migrationBuilder.Sql(@"REVOKE ALL ON FUNCTION lifecycle.reject_anonymised_employee_change() FROM PUBLIC;");
            migrationBuilder.Sql(@"CREATE TRIGGER tr_anonymised_employee_append_only BEFORE UPDATE OR DELETE ON lifecycle.anonymised_employee FOR EACH ROW EXECUTE FUNCTION lifecycle.reject_anonymised_employee_change();");
            migrationBuilder.Sql(@"CREATE TRIGGER tr_anonymised_employee_no_truncate BEFORE TRUNCATE ON lifecycle.anonymised_employee FOR EACH STATEMENT EXECUTE FUNCTION lifecycle.reject_anonymised_employee_change();");
            migrationBuilder.Sql(@"ALTER TABLE lifecycle.anonymised_employee ENABLE ALWAYS TRIGGER tr_anonymised_employee_append_only;");
            migrationBuilder.Sql(@"ALTER TABLE lifecycle.anonymised_employee ENABLE ALWAYS TRIGGER tr_anonymised_employee_no_truncate;");
            migrationBuilder.Sql(@"CREATE OR REPLACE FUNCTION lifecycle.keep_hr_event_decided() RETURNS trigger
LANGUAGE plpgsql
SET search_path = pg_catalog
AS $$
BEGIN
    IF TG_OP = 'INSERT' THEN
        IF NEW.state <> 'Received' OR NEW.erased_at_utc IS NOT NULL THEN
            RAISE EXCEPTION 'An HR event is received before it is decided (DL-111)';
        END IF;
        RETURN NEW;
    END IF;
    IF TG_OP <> 'UPDATE' THEN
        RAISE EXCEPTION 'lifecycle.hr_event rows are never deleted (DL-111)';
    END IF;
    -- A decided event never changes, except that the employee id of an anonymised person is erased (DL-113).
    IF OLD.state <> 'Received' AND NOT (OLD.erased_at_utc IS NULL AND NEW.erased_at_utc IS NOT NULL
        AND (NEW.state, NEW.code, NEW.person_id, NEW.decided_at_utc) IS NOT DISTINCT FROM (OLD.state, OLD.code, OLD.person_id, OLD.decided_at_utc)) THEN
        RAISE EXCEPTION 'A decided HR event never changes (DL-111)';
    END IF;
    IF NEW.id IS DISTINCT FROM OLD.id OR NEW.source IS DISTINCT FROM OLD.source OR NEW.source_event_id IS DISTINCT FROM OLD.source_event_id
        OR NEW.kind IS DISTINCT FROM OLD.kind OR NEW.effective_at_utc IS DISTINCT FROM OLD.effective_at_utc OR NEW.content_hash IS DISTINCT FROM OLD.content_hash
        OR NEW.content_key_id IS DISTINCT FROM OLD.content_key_id
        OR NEW.correlation_id IS DISTINCT FROM OLD.correlation_id OR NEW.received_at_utc IS DISTINCT FROM OLD.received_at_utc
        OR NEW.created_at_utc IS DISTINCT FROM OLD.created_at_utc OR NEW.created_by IS DISTINCT FROM OLD.created_by
        OR (OLD.erased_at_utc IS NOT NULL AND (NEW.erased_at_utc IS DISTINCT FROM OLD.erased_at_utc OR NEW.employee_id IS NOT NULL))
        OR (OLD.erased_at_utc IS NULL AND NEW.erased_at_utc IS NOT NULL AND NEW.employee_id IS NOT NULL)
        OR (OLD.erased_at_utc IS NULL AND NEW.erased_at_utc IS NULL AND NEW.employee_id IS DISTINCT FROM OLD.employee_id) THEN
        RAISE EXCEPTION 'Only an HR event''s decision, or the erasure of its employee id, is ever written (DL-111, DL-113)';
    END IF;
    RETURN NEW;
END
$$;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Restores the DL-111 guards; only valid on a database that holds no anonymised person (DL-020).
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS tr_anonymised_employee_no_truncate ON lifecycle.anonymised_employee;");
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS tr_anonymised_employee_append_only ON lifecycle.anonymised_employee;");
            migrationBuilder.Sql(@"DROP FUNCTION IF EXISTS lifecycle.reject_anonymised_employee_change();");
            migrationBuilder.Sql(@"ALTER TABLE lifecycle.hr_event DROP CONSTRAINT ck_hr_event_keys;");
            migrationBuilder.DropTable(
                name: "anonymised_employee",
                schema: "lifecycle");

            migrationBuilder.DropIndex(
                name: "ix_hr_event_person_id",
                schema: "lifecycle",
                table: "hr_event");

            migrationBuilder.DropIndex(
                name: "ix_hr_event_source_employee_id",
                schema: "lifecycle",
                table: "hr_event");

            migrationBuilder.DropCheckConstraint(
                name: "ck_hr_event_content_key_id_code",
                schema: "lifecycle",
                table: "hr_event");

            migrationBuilder.DropColumn(
                name: "content_key_id",
                schema: "lifecycle",
                table: "hr_event");

            migrationBuilder.DropColumn(
                name: "erased_at_utc",
                schema: "lifecycle",
                table: "hr_event");
        }
    }
}
