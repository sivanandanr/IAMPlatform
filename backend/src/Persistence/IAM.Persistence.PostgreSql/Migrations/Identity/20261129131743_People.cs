using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IAM.Persistence.PostgreSql.Migrations.Identity
{
    /// <summary>People from the HR source (DL-111): shape checks, a person key that never changes and only later events, an append-only history, and an append-only record of every HR event Identity answered.</summary>
    public partial class People : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "person",
                schema: "identity",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    source = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    employee_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    start_date = table.Column<DateOnly>(type: "date", nullable: false),
                    last_effective_at_utc = table.Column<DateTimeOffset>(type: "timestamp(6) with time zone", precision: 6, nullable: false),
                    last_source_event_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp(6) with time zone", precision: 6, nullable: false),
                    created_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    modified_at_utc = table.Column<DateTimeOffset>(type: "timestamp(6) with time zone", precision: 6, nullable: false),
                    modified_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_person", x => x.id);
                    table.CheckConstraint("ck_person_employee_id_code", "\"employee_id\" <> '' AND \"employee_id\" = btrim(\"employee_id\")");
                    table.CheckConstraint("ck_person_last_source_event_id_code", "\"last_source_event_id\" <> '' AND \"last_source_event_id\" = btrim(\"last_source_event_id\")");
                    table.CheckConstraint("ck_person_source_code", "\"source\" <> '' AND \"source\" = btrim(\"source\")");
                });

            migrationBuilder.CreateTable(
                name: "person_attribute_history",
                schema: "identity",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    person_id = table.Column<Guid>(type: "uuid", nullable: false),
                    attribute_definition_id = table.Column<Guid>(type: "uuid", nullable: false),
                    attribute_version_id = table.Column<Guid>(type: "uuid", nullable: true),
                    value = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true),
                    source_event_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    effective_at_utc = table.Column<DateTimeOffset>(type: "timestamp(6) with time zone", precision: 6, nullable: false),
                    recorded_at_utc = table.Column<DateTimeOffset>(type: "timestamp(6) with time zone", precision: 6, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_person_attribute_history", x => x.id);
                    table.CheckConstraint("ck_person_attribute_history_source_event_id_code", "\"source_event_id\" <> '' AND \"source_event_id\" = btrim(\"source_event_id\")");
                    table.ForeignKey(
                        name: "fk_person_attribute_history_attribute_definition_attribute_def~",
                        column: x => x.attribute_definition_id,
                        principalSchema: "identity",
                        principalTable: "attribute_definition",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_person_attribute_history_attribute_definition_version_attri~",
                        column: x => x.attribute_version_id,
                        principalSchema: "identity",
                        principalTable: "attribute_definition_version",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_person_attribute_history_person_person_id",
                        column: x => x.person_id,
                        principalSchema: "identity",
                        principalTable: "person",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "person_attribute_value",
                schema: "identity",
                columns: table => new
                {
                    person_id = table.Column<Guid>(type: "uuid", nullable: false),
                    attribute_definition_id = table.Column<Guid>(type: "uuid", nullable: false),
                    attribute_version_id = table.Column<Guid>(type: "uuid", nullable: false),
                    value = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false),
                    source_event_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    synchronized_at_utc = table.Column<DateTimeOffset>(type: "timestamp(6) with time zone", precision: 6, nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp(6) with time zone", precision: 6, nullable: false),
                    created_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    modified_at_utc = table.Column<DateTimeOffset>(type: "timestamp(6) with time zone", precision: 6, nullable: false),
                    modified_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_person_attribute_value", x => new { x.person_id, x.attribute_definition_id });
                    table.CheckConstraint("ck_person_attribute_value_source_event_id_code", "\"source_event_id\" <> '' AND \"source_event_id\" = btrim(\"source_event_id\")");
                    table.ForeignKey(
                        name: "fk_person_attribute_value_attribute_definition_attribute_defin~",
                        column: x => x.attribute_definition_id,
                        principalSchema: "identity",
                        principalTable: "attribute_definition",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_person_attribute_value_attribute_definition_version_attribu~",
                        column: x => x.attribute_version_id,
                        principalSchema: "identity",
                        principalTable: "attribute_definition_version",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_person_attribute_value_person_person_id",
                        column: x => x.person_id,
                        principalSchema: "identity",
                        principalTable: "person",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "person_event",
                schema: "identity",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    source = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    source_event_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    person_id = table.Column<Guid>(type: "uuid", nullable: false),
                    content_hash = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false, collation: "C"),
                    outcome = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, collation: "C"),
                    answered_at_utc = table.Column<DateTimeOffset>(type: "timestamp(6) with time zone", precision: 6, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_person_event", x => x.id);
                    table.CheckConstraint("ck_person_event_content_hash_code", "\"content_hash\" <> '' AND \"content_hash\" = btrim(\"content_hash\")");
                    table.CheckConstraint("ck_person_event_outcome_code", "\"outcome\" <> '' AND \"outcome\" = btrim(\"outcome\")");
                    table.CheckConstraint("ck_person_event_source_code", "\"source\" <> '' AND \"source\" = btrim(\"source\")");
                    table.CheckConstraint("ck_person_event_source_event_id_code", "\"source_event_id\" <> '' AND \"source_event_id\" = btrim(\"source_event_id\")");
                    table.ForeignKey(
                        name: "fk_person_event_person_person_id",
                        column: x => x.person_id,
                        principalSchema: "identity",
                        principalTable: "person",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_person_source_employee_id",
                schema: "identity",
                table: "person",
                columns: new[] { "source", "employee_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_person_attribute_history_attribute_definition_id",
                schema: "identity",
                table: "person_attribute_history",
                column: "attribute_definition_id");

            migrationBuilder.CreateIndex(
                name: "ix_person_attribute_history_attribute_version_id",
                schema: "identity",
                table: "person_attribute_history",
                column: "attribute_version_id");

            migrationBuilder.CreateIndex(
                name: "ix_person_attribute_history_person_id_attribute_definition_id_~",
                schema: "identity",
                table: "person_attribute_history",
                columns: new[] { "person_id", "attribute_definition_id", "recorded_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_person_attribute_value_attribute_definition_id",
                schema: "identity",
                table: "person_attribute_value",
                column: "attribute_definition_id");

            migrationBuilder.CreateIndex(
                name: "ix_person_attribute_value_attribute_version_id",
                schema: "identity",
                table: "person_attribute_value",
                column: "attribute_version_id");

            migrationBuilder.CreateIndex(
                name: "ix_person_event_person_id",
                schema: "identity",
                table: "person_event",
                column: "person_id");

            migrationBuilder.CreateIndex(
                name: "ix_person_event_source_source_event_id",
                schema: "identity",
                table: "person_event",
                columns: new[] { "source", "source_event_id" },
                unique: true);

            // Hand-written (DL-111): checks EF Core can't express, and the guards.
            migrationBuilder.Sql(@"ALTER TABLE identity.person ADD CONSTRAINT ck_person_shape CHECK (source ~ '^[a-z][a-z0-9_]{0,63}$' AND employee_id ~ '^[A-Za-z0-9_-]{1,64}$' AND last_source_event_id ~ '^[A-Za-z0-9][A-Za-z0-9._:-]{0,63}$');");
            migrationBuilder.Sql(@"ALTER TABLE identity.person_attribute_value ADD CONSTRAINT ck_person_attribute_value_shape CHECK (length(btrim(value)) > 0 AND source_event_id ~ '^[A-Za-z0-9][A-Za-z0-9._:-]{0,63}$');");
            migrationBuilder.Sql(@"ALTER TABLE identity.person_attribute_history ADD CONSTRAINT ck_person_attribute_history_shape CHECK (((value IS NULL AND attribute_version_id IS NULL) OR (value IS NOT NULL AND length(btrim(value)) > 0 AND attribute_version_id IS NOT NULL)) AND source_event_id ~ '^[A-Za-z0-9][A-Za-z0-9._:-]{0,63}$');");
            migrationBuilder.Sql(@"ALTER TABLE identity.person_event ADD CONSTRAINT ck_person_event_shape CHECK (source ~ '^[a-z][a-z0-9_]{0,63}$' AND source_event_id ~ '^[A-Za-z0-9][A-Za-z0-9._:-]{0,63}$' AND content_hash ~ '^[0-9a-f]{64}$' AND outcome IN ('Recorded', 'Superseded'));");
            migrationBuilder.Sql(@"CREATE FUNCTION identity.keep_person_key() RETURNS trigger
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
            migrationBuilder.Sql(@"REVOKE ALL ON FUNCTION identity.keep_person_key() FROM PUBLIC;");
            migrationBuilder.Sql(@"CREATE TRIGGER tr_person_key_immutable BEFORE UPDATE OR DELETE ON identity.person FOR EACH ROW EXECUTE FUNCTION identity.keep_person_key();");
            migrationBuilder.Sql(@"CREATE TRIGGER tr_person_key_immutable_no_truncate BEFORE TRUNCATE ON identity.person FOR EACH STATEMENT EXECUTE FUNCTION identity.keep_person_key();");
            migrationBuilder.Sql(@"ALTER TABLE identity.person ENABLE ALWAYS TRIGGER tr_person_key_immutable;");
            migrationBuilder.Sql(@"ALTER TABLE identity.person ENABLE ALWAYS TRIGGER tr_person_key_immutable_no_truncate;");
            migrationBuilder.Sql(@"CREATE FUNCTION identity.reject_person_attribute_history_change() RETURNS trigger
LANGUAGE plpgsql
SET search_path = pg_catalog
AS $$
BEGIN
    RAISE EXCEPTION 'identity.person_attribute_history is append-only (DL-111)';
END
$$;");
            migrationBuilder.Sql(@"REVOKE ALL ON FUNCTION identity.reject_person_attribute_history_change() FROM PUBLIC;");
            migrationBuilder.Sql(@"CREATE TRIGGER tr_person_attribute_history_append_only BEFORE UPDATE OR DELETE ON identity.person_attribute_history FOR EACH ROW EXECUTE FUNCTION identity.reject_person_attribute_history_change();");
            migrationBuilder.Sql(@"CREATE TRIGGER tr_person_attribute_history_append_only_no_truncate BEFORE TRUNCATE ON identity.person_attribute_history FOR EACH STATEMENT EXECUTE FUNCTION identity.reject_person_attribute_history_change();");
            migrationBuilder.Sql(@"ALTER TABLE identity.person_attribute_history ENABLE ALWAYS TRIGGER tr_person_attribute_history_append_only;");
            migrationBuilder.Sql(@"ALTER TABLE identity.person_attribute_history ENABLE ALWAYS TRIGGER tr_person_attribute_history_append_only_no_truncate;");
            migrationBuilder.Sql(@"CREATE FUNCTION identity.reject_person_event_change() RETURNS trigger
LANGUAGE plpgsql
SET search_path = pg_catalog
AS $$
BEGIN
    RAISE EXCEPTION 'identity.person_event is append-only: an answered HR event is never changed (DL-111)';
END
$$;");
            migrationBuilder.Sql(@"REVOKE ALL ON FUNCTION identity.reject_person_event_change() FROM PUBLIC;");
            migrationBuilder.Sql(@"CREATE TRIGGER tr_person_event_append_only BEFORE UPDATE OR DELETE ON identity.person_event FOR EACH ROW EXECUTE FUNCTION identity.reject_person_event_change();");
            migrationBuilder.Sql(@"CREATE TRIGGER tr_person_event_append_only_no_truncate BEFORE TRUNCATE ON identity.person_event FOR EACH STATEMENT EXECUTE FUNCTION identity.reject_person_event_change();");
            migrationBuilder.Sql(@"ALTER TABLE identity.person_event ENABLE ALWAYS TRIGGER tr_person_event_append_only;");
            migrationBuilder.Sql(@"ALTER TABLE identity.person_event ENABLE ALWAYS TRIGGER tr_person_event_append_only_no_truncate;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Forward-only (DL-020): Down is for an empty development database; with data, recover by restore and a compensating
            // forward migration.
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS tr_person_event_append_only_no_truncate ON identity.person_event;");
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS tr_person_event_append_only ON identity.person_event;");
            migrationBuilder.Sql(@"DROP FUNCTION IF EXISTS identity.reject_person_event_change();");
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS tr_person_attribute_history_append_only_no_truncate ON identity.person_attribute_history;");
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS tr_person_attribute_history_append_only ON identity.person_attribute_history;");
            migrationBuilder.Sql(@"DROP FUNCTION IF EXISTS identity.reject_person_attribute_history_change();");
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS tr_person_key_immutable_no_truncate ON identity.person;");
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS tr_person_key_immutable ON identity.person;");
            migrationBuilder.Sql(@"DROP FUNCTION IF EXISTS identity.keep_person_key();");

            migrationBuilder.DropTable(
                name: "person_attribute_history",
                schema: "identity");

            migrationBuilder.DropTable(
                name: "person_attribute_value",
                schema: "identity");

            migrationBuilder.DropTable(
                name: "person_event",
                schema: "identity");

            migrationBuilder.DropTable(
                name: "person",
                schema: "identity");
        }
    }
}
