using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IAM.Persistence.PostgreSql.Migrations.Identity
{
    /// <inheritdoc />
    public partial class PersonLinks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "person_link_request",
                schema: "identity",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    person_id = table.Column<Guid>(type: "uuid", nullable: false),
                    sign_in_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false, collation: "C"),
                    maker = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false, collation: "C"),
                    reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    proposed_at_utc = table.Column<DateTimeOffset>(type: "timestamp(6) with time zone", precision: 6, nullable: false),
                    state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, collation: "C"),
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
                    table.PrimaryKey("pk_person_link_request", x => x.id);
                    table.CheckConstraint("ck_person_link_request_checker_code", "\"checker\" <> '' AND \"checker\" = btrim(\"checker\")");
                    table.CheckConstraint("ck_person_link_request_maker_code", "\"maker\" <> '' AND \"maker\" = btrim(\"maker\")");
                    table.CheckConstraint("ck_person_link_request_sign_in_id_code", "\"sign_in_id\" <> '' AND \"sign_in_id\" = btrim(\"sign_in_id\")");
                    table.CheckConstraint("ck_person_link_request_state_code", "\"state\" <> '' AND \"state\" = btrim(\"state\")");
                    table.ForeignKey(
                        name: "fk_person_link_request_person_person_id",
                        column: x => x.person_id,
                        principalSchema: "identity",
                        principalTable: "person",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_person_link_request_person_id_state",
                schema: "identity",
                table: "person_link_request",
                columns: new[] { "person_id", "state" });

            migrationBuilder.CreateIndex(
                name: "ix_person_link_request_sign_in_id_state",
                schema: "identity",
                table: "person_link_request",
                columns: new[] { "sign_in_id", "state" });

            // Hand-written guards (DL-116): the decision's shape, no self-link, no reserved principal as a sign-in id (person:, system:), one link per person and per sign-in id, one waiting
            // request per person and per sign-in id; decided rows never change and no row is deleted or truncated.
            migrationBuilder.Sql(@"ALTER TABLE identity.person_link_request ADD CONSTRAINT ck_person_link_request_state CHECK (
    sign_in_id <> maker AND (checker IS NULL OR checker <> sign_in_id) AND lower(left(sign_in_id, 7)) NOT IN ('person:', 'system:')
    AND ((state = 'Proposed' AND checker IS NULL AND decision_reason IS NULL AND decided_at_utc IS NULL)
    OR (state = 'Withdrawn' AND checker IS NOT NULL AND checker = maker AND decided_at_utc IS NOT NULL)
    OR (state = 'Rejected' AND checker IS NOT NULL AND checker <> maker AND decision_reason IS NOT NULL AND decided_at_utc IS NOT NULL)
    OR (state = 'Approved' AND checker IS NOT NULL AND checker <> maker AND decided_at_utc IS NOT NULL)));");
            migrationBuilder.Sql(@"CREATE UNIQUE INDEX ux_person_link_request_one_link_per_person ON identity.person_link_request (person_id) WHERE state = 'Approved';");
            migrationBuilder.Sql(@"CREATE UNIQUE INDEX ux_person_link_request_one_link_per_sign_in ON identity.person_link_request (sign_in_id) WHERE state = 'Approved';");
            migrationBuilder.Sql(@"CREATE UNIQUE INDEX ux_person_link_request_one_pending_per_person ON identity.person_link_request (person_id) WHERE state = 'Proposed';");
            migrationBuilder.Sql(@"CREATE UNIQUE INDEX ux_person_link_request_one_pending_per_sign_in ON identity.person_link_request (sign_in_id) WHERE state = 'Proposed';");
            migrationBuilder.Sql(@"CREATE FUNCTION identity.guard_person_link_request() RETURNS trigger
LANGUAGE plpgsql
SET search_path = pg_catalog
AS $$
BEGIN
    IF TG_OP <> 'UPDATE' THEN
        RAISE EXCEPTION 'identity.person_link_request rows are never deleted (DL-116)';
    END IF;
    IF (NEW.id, NEW.person_id, NEW.sign_in_id, NEW.maker, NEW.reason, NEW.proposed_at_utc) IS DISTINCT FROM (OLD.id, OLD.person_id, OLD.sign_in_id, OLD.maker, OLD.reason, OLD.proposed_at_utc) THEN
        RAISE EXCEPTION 'identity.person_link_request proposal fields are immutable (DL-116)';
    END IF;
    IF OLD.state <> 'Proposed' THEN
        RAISE EXCEPTION 'Decided identity.person_link_request rows, and so links, are immutable (DL-116)';
    END IF;
    RETURN NEW;
END
$$;");
            migrationBuilder.Sql(@"REVOKE ALL ON FUNCTION identity.guard_person_link_request() FROM PUBLIC;");
            migrationBuilder.Sql(@"CREATE TRIGGER tr_person_link_request_decided_immutable BEFORE UPDATE OR DELETE ON identity.person_link_request FOR EACH ROW EXECUTE FUNCTION identity.guard_person_link_request();");
            migrationBuilder.Sql(@"CREATE TRIGGER tr_person_link_request_no_truncate BEFORE TRUNCATE ON identity.person_link_request FOR EACH STATEMENT EXECUTE FUNCTION identity.guard_person_link_request();");
            migrationBuilder.Sql(@"ALTER TABLE identity.person_link_request ENABLE ALWAYS TRIGGER tr_person_link_request_decided_immutable;");
            migrationBuilder.Sql(@"ALTER TABLE identity.person_link_request ENABLE ALWAYS TRIGGER tr_person_link_request_no_truncate;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS tr_person_link_request_no_truncate ON identity.person_link_request;");
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS tr_person_link_request_decided_immutable ON identity.person_link_request;");
            migrationBuilder.Sql(@"DROP FUNCTION IF EXISTS identity.guard_person_link_request();");
            migrationBuilder.DropTable(
                name: "person_link_request",
                schema: "identity");
        }
    }
}
