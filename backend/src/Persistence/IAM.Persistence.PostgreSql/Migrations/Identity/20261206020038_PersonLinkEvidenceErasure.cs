using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IAM.Persistence.PostgreSql.Migrations.Identity
{
    /// <inheritdoc />
    public partial class PersonLinkEvidenceErasure : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // DL-120 h: anonymising a person replaces each evidence note about them with a fixed marker, once, and only after the person
            // is anonymised (rule 9); no other change to a note or a decided link is allowed. A note of spaces only, or the marker itself, is
            // refused on insert on both engines.
            migrationBuilder.Sql(@"CREATE OR REPLACE FUNCTION identity.guard_person_link_request() RETURNS trigger
LANGUAGE plpgsql
SET search_path = pg_catalog
AS $$
BEGIN
    IF TG_OP = 'INSERT' THEN
        IF NEW.state <> 'Proposed' OR NEW.end_request_id IS NOT NULL OR NEW.ended_at_utc IS NOT NULL THEN
            RAISE EXCEPTION 'identity.person_link_request rows start as Proposed and not ended (DL-116, DL-118)';
        END IF;
        RETURN NEW;
    END IF;
    IF TG_OP <> 'UPDATE' THEN
        RAISE EXCEPTION 'identity.person_link_request rows are never deleted (DL-116)';
    END IF;
    IF (NEW.id, NEW.person_id, NEW.sign_in_id, NEW.maker, NEW.reason, NEW.proposed_at_utc) IS DISTINCT FROM (OLD.id, OLD.person_id, OLD.sign_in_id, OLD.maker, OLD.reason, OLD.proposed_at_utc) THEN
        RAISE EXCEPTION 'identity.person_link_request proposal fields are immutable (DL-116)';
    END IF;
    IF OLD.state = 'Proposed' AND (NEW.end_request_id IS NOT NULL OR NEW.ended_at_utc IS NOT NULL) THEN
        RAISE EXCEPTION 'A link is ended only after it was approved, by its own approved end request (DL-118)';
    END IF;
    IF OLD.state <> 'Proposed' AND NOT (
            OLD.state = 'Approved' AND NEW.state = 'Approved' AND OLD.end_request_id IS NULL AND NEW.end_request_id IS NOT NULL AND NEW.ended_at_utc IS NOT NULL
            AND (NEW.checker, NEW.decision_reason, NEW.decided_at_utc) IS NOT DISTINCT FROM (OLD.checker, OLD.decision_reason, OLD.decided_at_utc)
            AND EXISTS (SELECT FROM identity.person_link_end_request e
                WHERE e.id = NEW.end_request_id AND e.link_id = NEW.id AND e.state = 'Approved' AND e.decided_at_utc = NEW.ended_at_utc))
        AND NOT (NEW.evidence_note = '(erased: person anonymised)' AND OLD.evidence_note IS NOT NULL AND OLD.evidence_note <> '(erased: person anonymised)'
            AND (NEW.state, NEW.checker, NEW.decision_reason, NEW.decided_at_utc, NEW.end_request_id, NEW.ended_at_utc)
                IS NOT DISTINCT FROM (OLD.state, OLD.checker, OLD.decision_reason, OLD.decided_at_utc, OLD.end_request_id, OLD.ended_at_utc)) THEN
        RAISE EXCEPTION 'Decided identity.person_link_request rows, and so links, are immutable; an approved link may only be ended once, by its own approved end request at its decision time, and its note erased once when the person is anonymised (DL-116, DL-118, DL-120)';
    END IF;
    RETURN NEW;
END
$$;");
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

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Restores the DL-120 functions; only valid on a database holding no erased note (DL-020).
            migrationBuilder.Sql(@"CREATE OR REPLACE FUNCTION identity.guard_person_link_request() RETURNS trigger
LANGUAGE plpgsql
SET search_path = pg_catalog
AS $$
BEGIN
    IF TG_OP = 'INSERT' THEN
        IF NEW.state <> 'Proposed' OR NEW.end_request_id IS NOT NULL OR NEW.ended_at_utc IS NOT NULL THEN
            RAISE EXCEPTION 'identity.person_link_request rows start as Proposed and not ended (DL-116, DL-118)';
        END IF;
        RETURN NEW;
    END IF;
    IF TG_OP <> 'UPDATE' THEN
        RAISE EXCEPTION 'identity.person_link_request rows are never deleted (DL-116)';
    END IF;
    IF (NEW.id, NEW.person_id, NEW.sign_in_id, NEW.maker, NEW.reason, NEW.proposed_at_utc) IS DISTINCT FROM (OLD.id, OLD.person_id, OLD.sign_in_id, OLD.maker, OLD.reason, OLD.proposed_at_utc) THEN
        RAISE EXCEPTION 'identity.person_link_request proposal fields are immutable (DL-116)';
    END IF;
    IF OLD.state = 'Proposed' AND (NEW.end_request_id IS NOT NULL OR NEW.ended_at_utc IS NOT NULL) THEN
        RAISE EXCEPTION 'A link is ended only after it was approved, by its own approved end request (DL-118)';
    END IF;
    IF OLD.state <> 'Proposed' AND NOT (
            OLD.state = 'Approved' AND NEW.state = 'Approved' AND OLD.end_request_id IS NULL AND NEW.end_request_id IS NOT NULL AND NEW.ended_at_utc IS NOT NULL
            AND (NEW.checker, NEW.decision_reason, NEW.decided_at_utc) IS NOT DISTINCT FROM (OLD.checker, OLD.decision_reason, OLD.decided_at_utc)
            AND EXISTS (SELECT FROM identity.person_link_end_request e
                WHERE e.id = NEW.end_request_id AND e.link_id = NEW.id AND e.state = 'Approved' AND e.decided_at_utc = NEW.ended_at_utc)) THEN
        RAISE EXCEPTION 'Decided identity.person_link_request rows, and so links, are immutable; an approved link may only be ended once, by its own approved end request at its decision time (DL-116, DL-118)';
    END IF;
    RETURN NEW;
END
$$;");
            migrationBuilder.Sql(@"CREATE OR REPLACE FUNCTION identity.guard_person_link_request_evidence() RETURNS trigger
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
        }
    }
}
