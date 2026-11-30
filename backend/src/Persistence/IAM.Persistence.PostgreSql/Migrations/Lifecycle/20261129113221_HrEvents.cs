using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IAM.Persistence.PostgreSql.Migrations.Lifecycle
{
    /// <summary>The HR event log (DL-111): shape and decision checks, decided once and never deleted, and the module outbox guard (DL-076).</summary>
    public partial class HrEvents : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "lifecycle");

            migrationBuilder.CreateTable(
                name: "hr_event",
                schema: "lifecycle",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    source = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    source_event_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, collation: "C"),
                    employee_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true, collation: "C"),
                    effective_at_utc = table.Column<DateTimeOffset>(type: "timestamp(6) with time zone", precision: 6, nullable: true),
                    content_hash = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false, collation: "C"),
                    state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, collation: "C"),
                    code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true, collation: "C"),
                    person_id = table.Column<Guid>(type: "uuid", nullable: true),
                    correlation_id = table.Column<string>(type: "character(32)", fixedLength: true, maxLength: 32, nullable: false, collation: "C"),
                    received_at_utc = table.Column<DateTimeOffset>(type: "timestamp(6) with time zone", precision: 6, nullable: false),
                    decided_at_utc = table.Column<DateTimeOffset>(type: "timestamp(6) with time zone", precision: 6, nullable: true),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp(6) with time zone", precision: 6, nullable: false),
                    created_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    modified_at_utc = table.Column<DateTimeOffset>(type: "timestamp(6) with time zone", precision: 6, nullable: false),
                    modified_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_hr_event", x => x.id);
                    table.CheckConstraint("ck_hr_event_code_code", "\"code\" <> '' AND \"code\" = btrim(\"code\")");
                    table.CheckConstraint("ck_hr_event_content_hash_code", "\"content_hash\" <> '' AND \"content_hash\" = btrim(\"content_hash\")");
                    table.CheckConstraint("ck_hr_event_correlation_id_code", "\"correlation_id\" <> '' AND \"correlation_id\" = btrim(\"correlation_id\")");
                    table.CheckConstraint("ck_hr_event_employee_id_code", "\"employee_id\" <> '' AND \"employee_id\" = btrim(\"employee_id\")");
                    table.CheckConstraint("ck_hr_event_kind_code", "\"kind\" <> '' AND \"kind\" = btrim(\"kind\")");
                    table.CheckConstraint("ck_hr_event_source_code", "\"source\" <> '' AND \"source\" = btrim(\"source\")");
                    table.CheckConstraint("ck_hr_event_source_event_id_code", "\"source_event_id\" <> '' AND \"source_event_id\" = btrim(\"source_event_id\")");
                    table.CheckConstraint("ck_hr_event_state_code", "\"state\" <> '' AND \"state\" = btrim(\"state\")");
                });

            migrationBuilder.CreateTable(
                name: "outbox_message",
                schema: "lifecycle",
                columns: table => new
                {
                    message_id = table.Column<Guid>(type: "uuid", nullable: false),
                    type = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false, collation: "C"),
                    schema_version = table.Column<int>(type: "integer", nullable: false),
                    source = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false, collation: "C"),
                    correlation_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false, collation: "C"),
                    causation_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true, collation: "C"),
                    idempotency_key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false, collation: "C"),
                    occurred_at_utc = table.Column<DateTimeOffset>(type: "timestamp(6) with time zone", precision: 6, nullable: false),
                    payload = table.Column<string>(type: "character varying(65536)", maxLength: 65536, nullable: false),
                    attempts = table.Column<int>(type: "integer", nullable: false),
                    next_attempt_at_utc = table.Column<DateTimeOffset>(type: "timestamp(6) with time zone", precision: 6, nullable: true),
                    dispatched_at_utc = table.Column<DateTimeOffset>(type: "timestamp(6) with time zone", precision: 6, nullable: true),
                    last_error = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true, collation: "C"),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp(6) with time zone", precision: 6, nullable: false),
                    created_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    modified_at_utc = table.Column<DateTimeOffset>(type: "timestamp(6) with time zone", precision: 6, nullable: false),
                    modified_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_outbox_message", x => x.message_id);
                    table.CheckConstraint("ck_outbox_message_causation_id_code", "\"causation_id\" <> '' AND \"causation_id\" = btrim(\"causation_id\")");
                    table.CheckConstraint("ck_outbox_message_correlation_id_code", "\"correlation_id\" <> '' AND \"correlation_id\" = btrim(\"correlation_id\")");
                    table.CheckConstraint("ck_outbox_message_idempotency_key_code", "\"idempotency_key\" <> '' AND \"idempotency_key\" = btrim(\"idempotency_key\")");
                    table.CheckConstraint("ck_outbox_message_last_error_code", "\"last_error\" <> '' AND \"last_error\" = btrim(\"last_error\")");
                    table.CheckConstraint("ck_outbox_message_source_code", "\"source\" <> '' AND \"source\" = btrim(\"source\")");
                    table.CheckConstraint("ck_outbox_message_type_code", "\"type\" <> '' AND \"type\" = btrim(\"type\")");
                });

            migrationBuilder.CreateIndex(
                name: "ix_hr_event_source_source_event_id",
                schema: "lifecycle",
                table: "hr_event",
                columns: new[] { "source", "source_event_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_hr_event_state_received_at_utc",
                schema: "lifecycle",
                table: "hr_event",
                columns: new[] { "state", "received_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_outbox_message_dispatched_at_utc_occurred_at_utc",
                schema: "lifecycle",
                table: "outbox_message",
                columns: new[] { "dispatched_at_utc", "occurred_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_outbox_message_idempotency_key",
                schema: "lifecycle",
                table: "outbox_message",
                column: "idempotency_key",
                unique: true);

            // Hand-written (DL-111): checks EF Core can't express, and the guards.
            migrationBuilder.Sql(@"ALTER TABLE lifecycle.hr_event ADD CONSTRAINT ck_hr_event_shape CHECK (source ~ '^[a-z][a-z0-9_]{0,63}$' AND source_event_id ~ '^[A-Za-z0-9][A-Za-z0-9._:-]{0,63}$' AND kind ~ '^[A-Za-z]{1,16}$' AND (employee_id IS NULL OR employee_id ~ '^[A-Za-z0-9_-]{1,64}$') AND content_hash ~ '^[0-9a-f]{64}$' AND correlation_id ~ '^[0-9a-f]{32}$' AND (code IS NULL OR code ~ '^[A-Za-z]{1,32}$'));");
            migrationBuilder.Sql(@"ALTER TABLE lifecycle.hr_event ADD CONSTRAINT ck_hr_event_decision CHECK ((state = 'Received' AND code IS NULL AND person_id IS NULL AND decided_at_utc IS NULL) OR (state = 'Recorded' AND code IS NULL AND person_id IS NOT NULL AND decided_at_utc IS NOT NULL) OR (state = 'Superseded' AND code IS NULL AND person_id IS NOT NULL AND decided_at_utc IS NOT NULL) OR (state = 'Rejected' AND code IS NOT NULL AND person_id IS NULL AND decided_at_utc IS NOT NULL));");
            migrationBuilder.Sql(@"CREATE FUNCTION lifecycle.keep_hr_event_decided() RETURNS trigger
LANGUAGE plpgsql
SET search_path = pg_catalog
AS $$
BEGIN
    IF TG_OP = 'INSERT' THEN
        IF NEW.state <> 'Received' THEN
            RAISE EXCEPTION 'An HR event is received before it is decided (DL-111)';
        END IF;
        RETURN NEW;
    END IF;
    IF TG_OP <> 'UPDATE' THEN
        RAISE EXCEPTION 'lifecycle.hr_event rows are never deleted (DL-111)';
    END IF;
    IF OLD.state <> 'Received' THEN
        RAISE EXCEPTION 'A decided HR event never changes (DL-111)';
    END IF;
    IF NEW.id IS DISTINCT FROM OLD.id OR NEW.source IS DISTINCT FROM OLD.source OR NEW.source_event_id IS DISTINCT FROM OLD.source_event_id
        OR NEW.kind IS DISTINCT FROM OLD.kind OR NEW.employee_id IS DISTINCT FROM OLD.employee_id
        OR NEW.effective_at_utc IS DISTINCT FROM OLD.effective_at_utc OR NEW.content_hash IS DISTINCT FROM OLD.content_hash
        OR NEW.correlation_id IS DISTINCT FROM OLD.correlation_id OR NEW.received_at_utc IS DISTINCT FROM OLD.received_at_utc
        OR NEW.created_at_utc IS DISTINCT FROM OLD.created_at_utc OR NEW.created_by IS DISTINCT FROM OLD.created_by THEN
        RAISE EXCEPTION 'Only an HR event''s decision is ever written (DL-111)';
    END IF;
    RETURN NEW;
END
$$;");
            migrationBuilder.Sql(@"REVOKE ALL ON FUNCTION lifecycle.keep_hr_event_decided() FROM PUBLIC;");
            migrationBuilder.Sql(@"CREATE TRIGGER tr_hr_event_decided_once BEFORE INSERT OR UPDATE OR DELETE ON lifecycle.hr_event FOR EACH ROW EXECUTE FUNCTION lifecycle.keep_hr_event_decided();");
            migrationBuilder.Sql(@"CREATE TRIGGER tr_hr_event_decided_once_no_truncate BEFORE TRUNCATE ON lifecycle.hr_event FOR EACH STATEMENT EXECUTE FUNCTION lifecycle.keep_hr_event_decided();");
            migrationBuilder.Sql(@"ALTER TABLE lifecycle.hr_event ENABLE ALWAYS TRIGGER tr_hr_event_decided_once;");
            migrationBuilder.Sql(@"ALTER TABLE lifecycle.hr_event ENABLE ALWAYS TRIGGER tr_hr_event_decided_once_no_truncate;");
            migrationBuilder.Sql(@"ALTER TABLE lifecycle.outbox_message ADD CONSTRAINT ck_outbox_message_numbers CHECK (schema_version BETWEEN 1 AND 1000 AND attempts >= 0 AND length(payload) > 1);");
            migrationBuilder.Sql(@"CREATE FUNCTION lifecycle.guard_outbox_message() RETURNS trigger
LANGUAGE plpgsql
SET search_path = pg_catalog
AS $$
BEGIN
    IF TG_OP <> 'UPDATE' THEN
        RAISE EXCEPTION 'lifecycle.outbox_message rows cannot be deleted (DL-076)';
    END IF;
    IF NEW.message_id IS DISTINCT FROM OLD.message_id OR NEW.type IS DISTINCT FROM OLD.type
        OR NEW.schema_version IS DISTINCT FROM OLD.schema_version OR NEW.source IS DISTINCT FROM OLD.source
        OR NEW.correlation_id IS DISTINCT FROM OLD.correlation_id OR NEW.causation_id IS DISTINCT FROM OLD.causation_id
        OR NEW.idempotency_key IS DISTINCT FROM OLD.idempotency_key OR NEW.occurred_at_utc IS DISTINCT FROM OLD.occurred_at_utc
        OR NEW.payload IS DISTINCT FROM OLD.payload
        OR NEW.created_at_utc IS DISTINCT FROM OLD.created_at_utc OR NEW.created_by IS DISTINCT FROM OLD.created_by THEN
        RAISE EXCEPTION 'An outbox message''s content is immutable (DL-076)';
    END IF;
    IF OLD.dispatched_at_utc IS NOT NULL AND NEW.dispatched_at_utc IS DISTINCT FROM OLD.dispatched_at_utc THEN
        RAISE EXCEPTION 'A dispatched outbox message stays dispatched (DL-076)';
    END IF;
    IF NEW.attempts < OLD.attempts THEN
        RAISE EXCEPTION 'Outbox delivery attempts never go down (DL-076)';
    END IF;
    RETURN NEW;
END
$$;");
            migrationBuilder.Sql(@"REVOKE ALL ON FUNCTION lifecycle.guard_outbox_message() FROM PUBLIC;");
            migrationBuilder.Sql(@"CREATE TRIGGER tr_outbox_message_guarded BEFORE UPDATE OR DELETE ON lifecycle.outbox_message FOR EACH ROW EXECUTE FUNCTION lifecycle.guard_outbox_message();");
            migrationBuilder.Sql(@"CREATE TRIGGER tr_outbox_message_guarded_no_truncate BEFORE TRUNCATE ON lifecycle.outbox_message FOR EACH STATEMENT EXECUTE FUNCTION lifecycle.guard_outbox_message();");
            migrationBuilder.Sql(@"ALTER TABLE lifecycle.outbox_message ENABLE ALWAYS TRIGGER tr_outbox_message_guarded;");
            migrationBuilder.Sql(@"ALTER TABLE lifecycle.outbox_message ENABLE ALWAYS TRIGGER tr_outbox_message_guarded_no_truncate;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Forward-only (DL-020): Down is for an empty development database; with data, recover by restore and a compensating
            // forward migration.
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS tr_outbox_message_guarded_no_truncate ON lifecycle.outbox_message;");
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS tr_outbox_message_guarded ON lifecycle.outbox_message;");
            migrationBuilder.Sql(@"DROP FUNCTION IF EXISTS lifecycle.guard_outbox_message();");
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS tr_hr_event_decided_once_no_truncate ON lifecycle.hr_event;");
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS tr_hr_event_decided_once ON lifecycle.hr_event;");
            migrationBuilder.Sql(@"DROP FUNCTION IF EXISTS lifecycle.keep_hr_event_decided();");

            migrationBuilder.DropTable(
                name: "hr_event",
                schema: "lifecycle");

            migrationBuilder.DropTable(
                name: "outbox_message",
                schema: "lifecycle");
        }
    }
}
