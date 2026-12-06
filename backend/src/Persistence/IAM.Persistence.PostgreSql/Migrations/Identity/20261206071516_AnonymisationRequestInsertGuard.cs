using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IAM.Persistence.PostgreSql.Migrations.Identity
{
    /// <inheritdoc />
    public partial class AnonymisationRequestInsertGuard : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // DL-120 j: an anonymisation request is written as Proposed and decided by a second person; one login can no longer insert an
            // already approved request and anonymise someone on its own (rule 4). A new note may not be the erasure marker in any case,
            // as on SQL Server.
            migrationBuilder.Sql(@"CREATE FUNCTION identity.guard_person_anonymisation_request_insert() RETURNS trigger
LANGUAGE plpgsql
SET search_path = pg_catalog
AS $$
BEGIN
    IF NEW.state <> 'Proposed' OR NEW.checker IS NOT NULL OR NEW.decision_reason IS NOT NULL OR NEW.decided_at_utc IS NOT NULL OR NEW.legal_hold_cleared THEN
        RAISE EXCEPTION 'identity.person_anonymisation_request rows start as Proposed; only a second person decides them (DL-120)';
    END IF;
    RETURN NEW;
END
$$;");
            migrationBuilder.Sql(@"REVOKE ALL ON FUNCTION identity.guard_person_anonymisation_request_insert() FROM PUBLIC;");
            migrationBuilder.Sql(@"CREATE TRIGGER tr_person_anonymisation_request_insert BEFORE INSERT ON identity.person_anonymisation_request FOR EACH ROW EXECUTE FUNCTION identity.guard_person_anonymisation_request_insert();");
            migrationBuilder.Sql(@"ALTER TABLE identity.person_anonymisation_request ENABLE ALWAYS TRIGGER tr_person_anonymisation_request_insert;");
            migrationBuilder.Sql(@"CREATE OR REPLACE FUNCTION identity.guard_person_link_request_evidence() RETURNS trigger
LANGUAGE plpgsql
SET search_path = pg_catalog
AS $$
BEGIN
    IF TG_OP = 'INSERT' THEN
        IF NEW.evidence_note IS NULL OR length(btrim(NEW.evidence_note)) = 0 OR lower(NEW.evidence_note) = '(erased: person anonymised)' THEN
            RAISE EXCEPTION 'A new identity.person_link_request says what the maker checked (DL-120)';
        END IF;
    ELSIF NEW.evidence_note IS DISTINCT FROM OLD.evidence_note AND NOT (NEW.evidence_note = '(erased: person anonymised)' AND OLD.evidence_note IS NOT NULL
            AND OLD.evidence_note <> '(erased: person anonymised)'
            AND EXISTS (SELECT FROM identity.person p WHERE p.id = NEW.person_id AND p.anonymised_by_request_id IS NOT NULL)) THEN
        RAISE EXCEPTION 'identity.person_link_request evidence notes are immutable, but for one erasure once the person is anonymised (DL-120)';
    END IF;
    RETURN NEW;
END
$$;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Removes the insert guard and restores the DL-120 h evidence function.
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS tr_person_anonymisation_request_insert ON identity.person_anonymisation_request;");
            migrationBuilder.Sql(@"DROP FUNCTION IF EXISTS identity.guard_person_anonymisation_request_insert();");
            migrationBuilder.Sql(@"CREATE OR REPLACE FUNCTION identity.guard_person_link_request_evidence() RETURNS trigger
LANGUAGE plpgsql
SET search_path = pg_catalog
AS $$
BEGIN
    IF TG_OP = 'INSERT' THEN
        IF NEW.evidence_note IS NULL OR length(btrim(NEW.evidence_note)) = 0 OR NEW.evidence_note = '(erased: person anonymised)' THEN
            RAISE EXCEPTION 'A new identity.person_link_request says what the maker checked (DL-120)';
        END IF;
    ELSIF NEW.evidence_note IS DISTINCT FROM OLD.evidence_note AND NOT (NEW.evidence_note = '(erased: person anonymised)' AND OLD.evidence_note IS NOT NULL
            AND OLD.evidence_note <> '(erased: person anonymised)'
            AND EXISTS (SELECT FROM identity.person p WHERE p.id = NEW.person_id AND p.anonymised_by_request_id IS NOT NULL)) THEN
        RAISE EXCEPTION 'identity.person_link_request evidence notes are immutable, but for one erasure once the person is anonymised (DL-120)';
    END IF;
    RETURN NEW;
END
$$;");
        }
    }
}
