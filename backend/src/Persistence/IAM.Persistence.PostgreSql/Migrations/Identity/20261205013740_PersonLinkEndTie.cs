using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IAM.Persistence.PostgreSql.Migrations.Identity
{
    /// <inheritdoc />
    public partial class PersonLinkEndTie : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // DL-118 i: links start as Proposed and not ended; a link is ended only once, after approval, by its own approved end request at
            // that request's decision time; end requests start as Proposed and are decided at the database's present time (clock_timestamp(),
            // not the transaction's start). This stops an end being pointed elsewhere, backdated or written onto a link that was never
            // approved. Someone with the Identity login can still make up a maker and checker for a new end request: slice 10.8 checks ends
            // against their audit records (R-046).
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
            migrationBuilder.Sql(@"CREATE OR REPLACE FUNCTION identity.guard_person_link_end_request() RETURNS trigger
LANGUAGE plpgsql
SET search_path = pg_catalog
AS $$
BEGIN
    IF TG_OP = 'INSERT' THEN
        IF NEW.state <> 'Proposed' THEN
            RAISE EXCEPTION 'identity.person_link_end_request rows start as Proposed (DL-118)';
        END IF;
        RETURN NEW;
    END IF;
    IF TG_OP <> 'UPDATE' THEN
        RAISE EXCEPTION 'identity.person_link_end_request rows are never deleted (DL-118)';
    END IF;
    IF (NEW.id, NEW.link_id, NEW.person_id, NEW.sign_in_id, NEW.maker, NEW.reason, NEW.proposed_at_utc) IS DISTINCT FROM (OLD.id, OLD.link_id, OLD.person_id, OLD.sign_in_id, OLD.maker, OLD.reason, OLD.proposed_at_utc) THEN
        RAISE EXCEPTION 'identity.person_link_end_request proposal fields are immutable (DL-118)';
    END IF;
    IF OLD.state <> 'Proposed' THEN
        RAISE EXCEPTION 'Decided identity.person_link_end_request rows are immutable (DL-118)';
    END IF;
    IF NEW.decided_at_utc IS NOT NULL AND abs(extract(epoch FROM (NEW.decided_at_utc - clock_timestamp()))) > 300 THEN
        RAISE EXCEPTION 'An identity.person_link_end_request is decided now: its decision time must be within five minutes of the database clock (DL-118)';
    END IF;
    RETURN NEW;
END
$$;");
            migrationBuilder.Sql(@"DROP TRIGGER tr_person_link_request_decided_immutable ON identity.person_link_request;");
            migrationBuilder.Sql(@"CREATE TRIGGER tr_person_link_request_decided_immutable BEFORE INSERT OR UPDATE OR DELETE ON identity.person_link_request FOR EACH ROW EXECUTE FUNCTION identity.guard_person_link_request();");
            migrationBuilder.Sql(@"ALTER TABLE identity.person_link_request ENABLE ALWAYS TRIGGER tr_person_link_request_decided_immutable;");
            migrationBuilder.Sql(@"DROP TRIGGER tr_person_link_end_request_decided_immutable ON identity.person_link_end_request;");
            migrationBuilder.Sql(@"CREATE TRIGGER tr_person_link_end_request_decided_immutable BEFORE INSERT OR UPDATE OR DELETE ON identity.person_link_end_request FOR EACH ROW EXECUTE FUNCTION identity.guard_person_link_end_request();");
            migrationBuilder.Sql(@"ALTER TABLE identity.person_link_end_request ENABLE ALWAYS TRIGGER tr_person_link_end_request_decided_immutable;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Restores the DL-118 guards.
            migrationBuilder.Sql(@"DROP TRIGGER tr_person_link_request_decided_immutable ON identity.person_link_request;");
            migrationBuilder.Sql(@"CREATE TRIGGER tr_person_link_request_decided_immutable BEFORE UPDATE OR DELETE ON identity.person_link_request FOR EACH ROW EXECUTE FUNCTION identity.guard_person_link_request();");
            migrationBuilder.Sql(@"ALTER TABLE identity.person_link_request ENABLE ALWAYS TRIGGER tr_person_link_request_decided_immutable;");
            migrationBuilder.Sql(@"CREATE OR REPLACE FUNCTION identity.guard_person_link_request() RETURNS trigger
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
    IF OLD.state <> 'Proposed' AND NOT (
            OLD.state = 'Approved' AND NEW.state = 'Approved' AND OLD.end_request_id IS NULL AND NEW.end_request_id IS NOT NULL AND NEW.ended_at_utc IS NOT NULL
            AND (NEW.checker, NEW.decision_reason, NEW.decided_at_utc) IS NOT DISTINCT FROM (OLD.checker, OLD.decision_reason, OLD.decided_at_utc)) THEN
        RAISE EXCEPTION 'Decided identity.person_link_request rows, and so links, are immutable; an approved link may only be ended once (DL-116, DL-118)';
    END IF;
    RETURN NEW;
END
$$;");
            migrationBuilder.Sql(@"CREATE OR REPLACE FUNCTION identity.guard_person_link_end_request() RETURNS trigger
LANGUAGE plpgsql
SET search_path = pg_catalog
AS $$
BEGIN
    IF TG_OP <> 'UPDATE' THEN
        RAISE EXCEPTION 'identity.person_link_end_request rows are never deleted (DL-118)';
    END IF;
    IF (NEW.id, NEW.link_id, NEW.person_id, NEW.sign_in_id, NEW.maker, NEW.reason, NEW.proposed_at_utc) IS DISTINCT FROM (OLD.id, OLD.link_id, OLD.person_id, OLD.sign_in_id, OLD.maker, OLD.reason, OLD.proposed_at_utc) THEN
        RAISE EXCEPTION 'identity.person_link_end_request proposal fields are immutable (DL-118)';
    END IF;
    IF OLD.state <> 'Proposed' THEN
        RAISE EXCEPTION 'Decided identity.person_link_end_request rows are immutable (DL-118)';
    END IF;
    RETURN NEW;
END
$$;");
            migrationBuilder.Sql(@"DROP TRIGGER tr_person_link_end_request_decided_immutable ON identity.person_link_end_request;");
            migrationBuilder.Sql(@"CREATE TRIGGER tr_person_link_end_request_decided_immutable BEFORE UPDATE OR DELETE ON identity.person_link_end_request FOR EACH ROW EXECUTE FUNCTION identity.guard_person_link_end_request();");
            migrationBuilder.Sql(@"ALTER TABLE identity.person_link_end_request ENABLE ALWAYS TRIGGER tr_person_link_end_request_decided_immutable;");
        }
    }
}
