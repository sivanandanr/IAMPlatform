using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IAM.Persistence.PostgreSql.Migrations.Account
{
    /// <inheritdoc />
    public partial class AccountReviews : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "account_review",
                schema: "account",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    link_id = table.Column<Guid>(type: "uuid", nullable: false),
                    owner = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false, collation: "C"),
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
                    table.PrimaryKey("pk_account_review", x => x.id);
                    table.CheckConstraint("ck_account_review_checker_code", "\"checker\" <> '' AND \"checker\" = btrim(\"checker\")");
                    table.CheckConstraint("ck_account_review_maker_code", "\"maker\" <> '' AND \"maker\" = btrim(\"maker\")");
                    table.CheckConstraint("ck_account_review_owner_code", "\"owner\" <> '' AND \"owner\" = btrim(\"owner\")");
                    table.CheckConstraint("ck_account_review_state_code", "\"state\" <> '' AND \"state\" = btrim(\"state\")");
                    table.ForeignKey(
                        name: "fk_account_review_account_account_id",
                        column: x => x.account_id,
                        principalSchema: "account",
                        principalTable: "account",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_account_review_account_id_link_id_state",
                schema: "account",
                table: "account_review",
                columns: new[] { "account_id", "link_id", "state" });

            // DL-119: the shape of each state; the account's owner never proposes or decides; one pending and one approved review per
            // account and link; a review is inserted as proposed for the account's own owner, never deleted or truncated, its proposal
            // never changed, and a decided review never changes.
            migrationBuilder.Sql(@"ALTER TABLE account.account_review ADD CONSTRAINT ck_account_review_state CHECK (
    maker <> owner AND (
    (state = 'Proposed' AND checker IS NULL AND decision_reason IS NULL AND decided_at_utc IS NULL)
    OR (state = 'Withdrawn' AND checker IS NOT NULL AND checker = maker AND decided_at_utc IS NOT NULL)
    OR (state = 'Rejected' AND checker IS NOT NULL AND checker <> maker AND checker <> owner AND decision_reason IS NOT NULL AND decided_at_utc IS NOT NULL)
    OR (state = 'Approved' AND checker IS NOT NULL AND checker <> maker AND checker <> owner AND decided_at_utc IS NOT NULL)));");
            migrationBuilder.Sql(@"CREATE UNIQUE INDEX ux_account_review_one_pending ON account.account_review (account_id, link_id) WHERE state = 'Proposed';");
            migrationBuilder.Sql(@"CREATE UNIQUE INDEX ux_account_review_one_approved ON account.account_review (account_id, link_id) WHERE state = 'Approved';");
            migrationBuilder.Sql(@"CREATE FUNCTION account.guard_account_review() RETURNS trigger
LANGUAGE plpgsql
SET search_path = pg_catalog
AS $$
BEGIN
    IF TG_OP = 'DELETE' OR TG_OP = 'TRUNCATE' THEN
        RAISE EXCEPTION 'account.account_review rows are immutable and cannot be deleted (DL-119)';
    END IF;
    IF TG_OP = 'INSERT' THEN
        IF NEW.state <> 'Proposed' OR NOT EXISTS (SELECT 1 FROM account.account a WHERE a.id = NEW.account_id AND a.owner = NEW.owner) THEN
            RAISE EXCEPTION 'An account review starts as Proposed, for the account''s own owner (DL-119)';
        END IF;
        RETURN NEW;
    END IF;
    IF (NEW.id, NEW.account_id, NEW.link_id, NEW.owner, NEW.maker, NEW.reason, NEW.proposed_at_utc)
        IS DISTINCT FROM (OLD.id, OLD.account_id, OLD.link_id, OLD.owner, OLD.maker, OLD.reason, OLD.proposed_at_utc) THEN
        RAISE EXCEPTION 'account.account_review proposal fields are immutable (DL-119)';
    END IF;
    IF OLD.state <> 'Proposed' THEN
        RAISE EXCEPTION 'Decided account.account_review rows are immutable (DL-119)';
    END IF;
    RETURN NEW;
END
$$;");
            migrationBuilder.Sql(@"REVOKE ALL ON FUNCTION account.guard_account_review() FROM PUBLIC;");
            migrationBuilder.Sql(@"CREATE TRIGGER tr_account_review_decided_immutable BEFORE INSERT OR UPDATE OR DELETE ON account.account_review FOR EACH ROW EXECUTE FUNCTION account.guard_account_review();");
            migrationBuilder.Sql(@"CREATE TRIGGER tr_account_review_no_truncate BEFORE TRUNCATE ON account.account_review FOR EACH STATEMENT EXECUTE FUNCTION account.guard_account_review();");
            migrationBuilder.Sql(@"ALTER TABLE account.account_review ENABLE ALWAYS TRIGGER tr_account_review_decided_immutable;");
            migrationBuilder.Sql(@"ALTER TABLE account.account_review ENABLE ALWAYS TRIGGER tr_account_review_no_truncate;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Only valid on a database that never reviewed an account: treat as forward-only.
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS tr_account_review_no_truncate ON account.account_review;");
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS tr_account_review_decided_immutable ON account.account_review;");
            migrationBuilder.Sql(@"DROP FUNCTION IF EXISTS account.guard_account_review();");
            migrationBuilder.DropTable(
                name: "account_review",
                schema: "account");
        }
    }
}
