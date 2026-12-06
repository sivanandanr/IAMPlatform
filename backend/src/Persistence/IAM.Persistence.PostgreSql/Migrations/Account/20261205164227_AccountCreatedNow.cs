using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IAM.Persistence.PostgreSql.Migrations.Account
{
    /// <inheritdoc />
    public partial class AccountCreatedNow : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // DL-120 e: a new account is recorded now: its record time must be within five minutes of the database clock, so the account
            // login can't backdate one past the time a link ended (the review gate compares the two).
            migrationBuilder.Sql(@"CREATE FUNCTION account.guard_account_created_now() RETURNS trigger
LANGUAGE plpgsql
SET search_path = pg_catalog
AS $$
BEGIN
    IF NEW.created_at_utc IS NULL OR abs(extract(epoch FROM (NEW.created_at_utc - clock_timestamp()))) > 300 THEN
        RAISE EXCEPTION 'A new account is recorded now: its created_at_utc must be within five minutes of the database clock (DL-120)';
    END IF;
    RETURN NEW;
END
$$;");
            migrationBuilder.Sql(@"REVOKE ALL ON FUNCTION account.guard_account_created_now() FROM PUBLIC;");
            migrationBuilder.Sql(@"CREATE TRIGGER tr_account_created_now BEFORE INSERT ON account.account FOR EACH ROW EXECUTE FUNCTION account.guard_account_created_now();");
            migrationBuilder.Sql(@"ALTER TABLE account.account ENABLE ALWAYS TRIGGER tr_account_created_now;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS tr_account_created_now ON account.account;");
            migrationBuilder.Sql(@"DROP FUNCTION IF EXISTS account.guard_account_created_now();");
        }
    }
}
