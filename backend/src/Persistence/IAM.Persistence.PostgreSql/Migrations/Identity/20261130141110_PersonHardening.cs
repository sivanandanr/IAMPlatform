using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IAM.Persistence.PostgreSql.Migrations.Identity
{
    /// <inheritdoc />
    public partial class PersonHardening : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "anonymised_by_request_id",
                schema: "identity",
                table: "person_attribute_history",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "anonymised_by_request_id",
                schema: "identity",
                table: "person",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "person_anonymisation_request",
                schema: "identity",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    person_id = table.Column<Guid>(type: "uuid", nullable: false),
                    maker = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false, collation: "C"),
                    reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    proposed_at_utc = table.Column<DateTimeOffset>(type: "timestamp(6) with time zone", precision: 6, nullable: false),
                    state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, collation: "C"),
                    legal_hold_cleared = table.Column<bool>(type: "boolean", nullable: false),
                    checker = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true, collation: "C"),
                    decision_reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    decided_at_utc = table.Column<DateTimeOffset>(type: "timestamp(6) with time zone", precision: 6, nullable: true),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp(6) with time zone", precision: 6, nullable: false),
                    created_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    modified_at_utc = table.Column<DateTimeOffset>(type: "timestamp(6) with time zone", precision: 6, nullable: false),
                    modified_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_person_anonymisation_request", x => x.id);
                    table.CheckConstraint("ck_person_anonymisation_request_checker_code", "\"checker\" <> '' AND \"checker\" = btrim(\"checker\")");
                    table.CheckConstraint("ck_person_anonymisation_request_maker_code", "\"maker\" <> '' AND \"maker\" = btrim(\"maker\")");
                    table.CheckConstraint("ck_person_anonymisation_request_state_code", "\"state\" <> '' AND \"state\" = btrim(\"state\")");
                    table.ForeignKey(
                        name: "fk_person_anonymisation_request_person_person_id",
                        column: x => x.person_id,
                        principalSchema: "identity",
                        principalTable: "person",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_person_attribute_history_anonymised_by_request_id",
                schema: "identity",
                table: "person_attribute_history",
                column: "anonymised_by_request_id");

            migrationBuilder.CreateIndex(
                name: "ix_person_anonymised_by_request_id",
                schema: "identity",
                table: "person",
                column: "anonymised_by_request_id");

            migrationBuilder.CreateIndex(
                name: "ix_person_anonymisation_request_person_id",
                schema: "identity",
                table: "person_anonymisation_request",
                column: "person_id");

            migrationBuilder.CreateIndex(
                name: "ix_person_anonymisation_request_state_proposed_at_utc",
                schema: "identity",
                table: "person_anonymisation_request",
                columns: new[] { "state", "proposed_at_utc" });

            migrationBuilder.AddForeignKey(
                name: "fk_person_person_anonymisation_request_anonymised_by_request_id",
                schema: "identity",
                table: "person",
                column: "anonymised_by_request_id",
                principalSchema: "identity",
                principalTable: "person_anonymisation_request",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_person_attribute_history_person_anonymisation_request_anonymi~",
                schema: "identity",
                table: "person_attribute_history",
                column: "anonymised_by_request_id",
                principalSchema: "identity",
                principalTable: "person_anonymisation_request",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            // Hand-written guards (DL-113).
            migrationBuilder.Sql(@"ALTER TABLE identity.person DROP CONSTRAINT ck_person_shape;");
            migrationBuilder.Sql(@"ALTER TABLE identity.person ADD CONSTRAINT ck_person_shape CHECK (source ~ '^[a-z][a-z0-9_]{0,63}$' AND last_source_event_id ~ '^[A-Za-z0-9][A-Za-z0-9._:-]{0,63}$'
    AND ((anonymised_by_request_id IS NULL AND employee_id ~ '^[A-Za-z0-9_-]{1,64}$') OR (anonymised_by_request_id IS NOT NULL AND employee_id ~ '^anon:[0-9a-f]{32}$')));");
            migrationBuilder.Sql(@"ALTER TABLE identity.person_attribute_history DROP CONSTRAINT ck_person_attribute_history_shape;");
            migrationBuilder.Sql(@"ALTER TABLE identity.person_attribute_history ADD CONSTRAINT ck_person_attribute_history_shape CHECK (source_event_id ~ '^[A-Za-z0-9][A-Za-z0-9._:-]{0,63}$'
    AND ((anonymised_by_request_id IS NULL AND ((value IS NULL AND attribute_version_id IS NULL) OR (value IS NOT NULL AND length(btrim(value)) > 0 AND attribute_version_id IS NOT NULL)))
      OR (anonymised_by_request_id IS NOT NULL AND value IS NULL)));");
            migrationBuilder.Sql(@"ALTER TABLE identity.person_anonymisation_request ADD CONSTRAINT ck_person_anonymisation_request_state CHECK (
    (state = 'Proposed' AND checker IS NULL AND decision_reason IS NULL AND decided_at_utc IS NULL AND NOT legal_hold_cleared)
    OR (state = 'Withdrawn' AND checker IS NOT NULL AND checker = maker AND decided_at_utc IS NOT NULL AND NOT legal_hold_cleared)
    OR (state = 'Rejected' AND checker IS NOT NULL AND checker <> maker AND decision_reason IS NOT NULL AND decided_at_utc IS NOT NULL AND NOT legal_hold_cleared)
    OR (state = 'Approved' AND checker IS NOT NULL AND checker <> maker AND decided_at_utc IS NOT NULL AND legal_hold_cleared));");
            migrationBuilder.Sql(@"CREATE UNIQUE INDEX ux_person_anonymisation_request_one_pending ON identity.person_anonymisation_request (person_id) WHERE state = 'Proposed';");
            migrationBuilder.Sql(@"CREATE FUNCTION identity.guard_person_anonymisation_request() RETURNS trigger
LANGUAGE plpgsql
SET search_path = pg_catalog
AS $$
BEGIN
    IF TG_OP <> 'UPDATE' THEN
        RAISE EXCEPTION 'identity.person_anonymisation_request rows are never deleted (DL-113)';
    END IF;
    IF (NEW.id, NEW.person_id, NEW.maker, NEW.reason, NEW.proposed_at_utc) IS DISTINCT FROM (OLD.id, OLD.person_id, OLD.maker, OLD.reason, OLD.proposed_at_utc) THEN
        RAISE EXCEPTION 'identity.person_anonymisation_request proposal fields are immutable (DL-113)';
    END IF;
    IF OLD.state <> 'Proposed' THEN
        RAISE EXCEPTION 'Decided identity.person_anonymisation_request rows are immutable (DL-113)';
    END IF;
    RETURN NEW;
END
$$;");
            migrationBuilder.Sql(@"REVOKE ALL ON FUNCTION identity.guard_person_anonymisation_request() FROM PUBLIC;");
            migrationBuilder.Sql(@"CREATE TRIGGER tr_person_anonymisation_request_decided_immutable BEFORE UPDATE OR DELETE ON identity.person_anonymisation_request FOR EACH ROW EXECUTE FUNCTION identity.guard_person_anonymisation_request();");
            migrationBuilder.Sql(@"CREATE TRIGGER tr_person_anonymisation_request_no_truncate BEFORE TRUNCATE ON identity.person_anonymisation_request FOR EACH STATEMENT EXECUTE FUNCTION identity.guard_person_anonymisation_request();");
            migrationBuilder.Sql(@"ALTER TABLE identity.person_anonymisation_request ENABLE ALWAYS TRIGGER tr_person_anonymisation_request_decided_immutable;");
            migrationBuilder.Sql(@"ALTER TABLE identity.person_anonymisation_request ENABLE ALWAYS TRIGGER tr_person_anonymisation_request_no_truncate;");
            migrationBuilder.Sql(@"CREATE OR REPLACE FUNCTION identity.keep_person_key() RETURNS trigger
LANGUAGE plpgsql
SET search_path = pg_catalog
AS $$
BEGIN
    IF TG_OP <> 'UPDATE' THEN
        RAISE EXCEPTION 'identity.person rows are never deleted (DL-111)';
    END IF;
    IF NEW.id IS DISTINCT FROM OLD.id OR NEW.source IS DISTINCT FROM OLD.source
        OR NEW.created_at_utc IS DISTINCT FROM OLD.created_at_utc OR NEW.created_by IS DISTINCT FROM OLD.created_by THEN
        RAISE EXCEPTION 'A person''s source and employee id never change (DL-111)';
    END IF;
    IF OLD.anonymised_by_request_id IS NOT NULL THEN
        IF (NEW.anonymised_by_request_id, NEW.employee_id, NEW.start_date, NEW.last_effective_at_utc, NEW.last_source_event_id)
            IS DISTINCT FROM (OLD.anonymised_by_request_id, OLD.employee_id, OLD.start_date, OLD.last_effective_at_utc, OLD.last_source_event_id) THEN
            RAISE EXCEPTION 'An anonymised person never changes (DL-113)';
        END IF;
    ELSIF NEW.anonymised_by_request_id IS NOT NULL THEN
        IF NEW.employee_id = OLD.employee_id OR NOT EXISTS (
            SELECT 1 FROM identity.person_anonymisation_request r
            WHERE r.id = NEW.anonymised_by_request_id AND r.person_id = NEW.id AND r.state = 'Approved' AND r.legal_hold_cleared
            FOR SHARE) THEN
            RAISE EXCEPTION 'A person is anonymised only by an approved request naming them (DL-113)';
        END IF;
    ELSIF NEW.employee_id IS DISTINCT FROM OLD.employee_id THEN
        RAISE EXCEPTION 'A person''s source and employee id never change (DL-111)';
    END IF;
    IF NEW.last_effective_at_utc < OLD.last_effective_at_utc THEN
        RAISE EXCEPTION 'A person only takes a later event (DL-111)';
    END IF;
    RETURN NEW;
END
$$;");
            migrationBuilder.Sql(@"CREATE OR REPLACE FUNCTION identity.reject_person_attribute_history_change() RETURNS trigger
LANGUAGE plpgsql
SET search_path = pg_catalog
AS $$
BEGIN
    -- Append-only, except that an approved anonymisation blanks a row's value once (DL-113): nothing else ever changes.
    IF TG_OP <> 'UPDATE' THEN
        RAISE EXCEPTION 'identity.person_attribute_history is append-only (DL-111)';
    END IF;
    IF (NEW.id, NEW.person_id, NEW.attribute_definition_id, NEW.attribute_version_id, NEW.source_event_id, NEW.effective_at_utc, NEW.recorded_at_utc)
        IS DISTINCT FROM (OLD.id, OLD.person_id, OLD.attribute_definition_id, OLD.attribute_version_id, OLD.source_event_id, OLD.effective_at_utc, OLD.recorded_at_utc)
        OR OLD.anonymised_by_request_id IS NOT NULL OR NEW.anonymised_by_request_id IS NULL OR NEW.value IS NOT NULL
        OR NOT EXISTS (SELECT 1 FROM identity.person_anonymisation_request r
            WHERE r.id = NEW.anonymised_by_request_id AND r.person_id = NEW.person_id AND r.state = 'Approved' AND r.legal_hold_cleared
            FOR SHARE) THEN
        RAISE EXCEPTION 'identity.person_attribute_history is append-only; only an approved anonymisation blanks a value (DL-113)';
    END IF;
    RETURN NEW;
END
$$;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Restores the DL-111 guards; only valid on a database that holds no anonymised person (DL-020).
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS tr_person_anonymisation_request_no_truncate ON identity.person_anonymisation_request;");
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS tr_person_anonymisation_request_decided_immutable ON identity.person_anonymisation_request;");
            migrationBuilder.Sql(@"DROP FUNCTION IF EXISTS identity.guard_person_anonymisation_request();");
            migrationBuilder.Sql(@"CREATE OR REPLACE FUNCTION identity.reject_person_attribute_history_change() RETURNS trigger
LANGUAGE plpgsql
SET search_path = pg_catalog
AS $$
BEGIN
    RAISE EXCEPTION 'identity.person_attribute_history is append-only (DL-111)';
END
$$;");
            migrationBuilder.Sql(@"CREATE OR REPLACE FUNCTION identity.keep_person_key() RETURNS trigger
LANGUAGE plpgsql
SET search_path = pg_catalog
AS $$
BEGIN
    IF TG_OP <> 'UPDATE' THEN
        RAISE EXCEPTION 'identity.person rows are never deleted (DL-111)';
    END IF;
    IF NEW.id IS DISTINCT FROM OLD.id OR NEW.source IS DISTINCT FROM OLD.source OR NEW.employee_id IS DISTINCT FROM OLD.employee_id
        OR NEW.created_at_utc IS DISTINCT FROM OLD.created_at_utc OR NEW.created_by IS DISTINCT FROM OLD.created_by THEN
        RAISE EXCEPTION 'A person''s source and employee id never change (DL-111)';
    END IF;
    IF NEW.last_effective_at_utc < OLD.last_effective_at_utc THEN
        RAISE EXCEPTION 'A person only takes a later event (DL-111)';
    END IF;
    RETURN NEW;
END
$$;");
            migrationBuilder.Sql(@"ALTER TABLE identity.person_attribute_history DROP CONSTRAINT ck_person_attribute_history_shape;");
            migrationBuilder.Sql(@"ALTER TABLE identity.person_attribute_history ADD CONSTRAINT ck_person_attribute_history_shape CHECK (((value IS NULL AND attribute_version_id IS NULL) OR (value IS NOT NULL AND length(btrim(value)) > 0 AND attribute_version_id IS NOT NULL)) AND source_event_id ~ '^[A-Za-z0-9][A-Za-z0-9._:-]{0,63}$');");
            migrationBuilder.Sql(@"ALTER TABLE identity.person DROP CONSTRAINT ck_person_shape;");
            migrationBuilder.Sql(@"ALTER TABLE identity.person ADD CONSTRAINT ck_person_shape CHECK (source ~ '^[a-z][a-z0-9_]{0,63}$' AND employee_id ~ '^[A-Za-z0-9_-]{1,64}$' AND last_source_event_id ~ '^[A-Za-z0-9][A-Za-z0-9._:-]{0,63}$');");
            migrationBuilder.DropForeignKey(
                name: "fk_person_person_anonymisation_request_anonymised_by_request_id",
                schema: "identity",
                table: "person");

            migrationBuilder.DropForeignKey(
                name: "fk_person_attribute_history_person_anonymisation_request_anonymi~",
                schema: "identity",
                table: "person_attribute_history");

            migrationBuilder.DropTable(
                name: "person_anonymisation_request",
                schema: "identity");

            migrationBuilder.DropIndex(
                name: "ix_person_attribute_history_anonymised_by_request_id",
                schema: "identity",
                table: "person_attribute_history");

            migrationBuilder.DropIndex(
                name: "ix_person_anonymised_by_request_id",
                schema: "identity",
                table: "person");

            migrationBuilder.DropColumn(
                name: "anonymised_by_request_id",
                schema: "identity",
                table: "person_attribute_history");

            migrationBuilder.DropColumn(
                name: "anonymised_by_request_id",
                schema: "identity",
                table: "person");
        }
    }
}
