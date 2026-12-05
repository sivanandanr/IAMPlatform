using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IAM.Persistence.PostgreSql.Migrations.Account
{
    /// <inheritdoc />
    public partial class AccountMadeFrom : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "made_from_utc",
                schema: "account",
                table: "account",
                type: "timestamp(6) with time zone",
                precision: 6,
                nullable: true);

            // DL-119 h: an account provisioning creates records when its making began, no later than it was recorded; a linked account has
            // none; and it never changes, so a link that ended part way through can't be hidden afterwards.
            migrationBuilder.Sql(@"CREATE FUNCTION account.guard_account_made_from() RETURNS trigger
LANGUAGE plpgsql
SET search_path = pg_catalog
AS $$
BEGIN
    IF TG_OP = 'INSERT' THEN
        IF (NEW.origin = 'Created' AND (NEW.made_from_utc IS NULL OR NEW.made_from_utc > NEW.created_at_utc))
            OR (NEW.origin <> 'Created' AND NEW.made_from_utc IS NOT NULL) THEN
            RAISE EXCEPTION 'A created account records when its making began, no later than it was recorded; a linked account records none (DL-119 h)';
        END IF;
    ELSIF (NEW.made_from_utc, NEW.created_at_utc) IS DISTINCT FROM (OLD.made_from_utc, OLD.created_at_utc) THEN
        RAISE EXCEPTION 'An account''s made_from_utc and created_at_utc are immutable (DL-119 h)';
    END IF;
    RETURN NEW;
END
$$;");
            migrationBuilder.Sql(@"REVOKE ALL ON FUNCTION account.guard_account_made_from() FROM PUBLIC;");
            migrationBuilder.Sql(@"CREATE TRIGGER tr_account_made_from BEFORE INSERT OR UPDATE ON account.account FOR EACH ROW EXECUTE FUNCTION account.guard_account_made_from();");
            migrationBuilder.Sql(@"ALTER TABLE account.account ENABLE ALWAYS TRIGGER tr_account_made_from;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS tr_account_made_from ON account.account;");
            migrationBuilder.Sql(@"DROP FUNCTION IF EXISTS account.guard_account_made_from();");
            migrationBuilder.DropColumn(
                name: "made_from_utc",
                schema: "account",
                table: "account");
        }
    }
}
