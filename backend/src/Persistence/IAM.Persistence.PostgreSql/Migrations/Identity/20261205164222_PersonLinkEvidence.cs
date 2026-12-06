using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IAM.Persistence.PostgreSql.Migrations.Identity
{
    /// <inheritdoc />
    public partial class PersonLinkEvidence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "evidence_note",
                schema: "identity",
                table: "person_link_request",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            // DL-120 c: a new link request carries the maker's note of what they checked, and the note never changes. Rows from before
            // DL-120 keep none; the integrity check then requires that their proposal record carries no evidence hash either.
            migrationBuilder.Sql(@"CREATE FUNCTION identity.guard_person_link_request_evidence() RETURNS trigger
LANGUAGE plpgsql
SET search_path = pg_catalog
AS $$
BEGIN
    IF TG_OP = 'INSERT' THEN
        IF NEW.evidence_note IS NULL OR length(NEW.evidence_note) = 0 THEN
            RAISE EXCEPTION 'A new identity.person_link_request says what the maker checked (DL-120)';
        END IF;
    ELSIF NEW.evidence_note IS DISTINCT FROM OLD.evidence_note THEN
        RAISE EXCEPTION 'identity.person_link_request evidence notes are immutable (DL-120)';
    END IF;
    RETURN NEW;
END
$$;");
            migrationBuilder.Sql(@"REVOKE ALL ON FUNCTION identity.guard_person_link_request_evidence() FROM PUBLIC;");
            migrationBuilder.Sql(@"CREATE TRIGGER tr_person_link_request_evidence BEFORE INSERT OR UPDATE ON identity.person_link_request FOR EACH ROW EXECUTE FUNCTION identity.guard_person_link_request_evidence();");
            migrationBuilder.Sql(@"ALTER TABLE identity.person_link_request ENABLE ALWAYS TRIGGER tr_person_link_request_evidence;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS tr_person_link_request_evidence ON identity.person_link_request;");
            migrationBuilder.Sql(@"DROP FUNCTION IF EXISTS identity.guard_person_link_request_evidence();");

            migrationBuilder.DropColumn(
                name: "evidence_note",
                schema: "identity",
                table: "person_link_request");
        }
    }
}
