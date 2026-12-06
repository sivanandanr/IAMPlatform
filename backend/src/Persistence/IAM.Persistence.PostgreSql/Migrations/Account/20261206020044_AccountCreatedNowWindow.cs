using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IAM.Persistence.PostgreSql.Migrations.Account
{
    /// <inheritdoc />
    public partial class AccountCreatedNowWindow : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // DL-120 h: a new account's record time may be up to five minutes behind the database clock but at most one minute ahead of it.
            migrationBuilder.Sql(@"CREATE OR REPLACE FUNCTION account.guard_account_created_now() RETURNS trigger
LANGUAGE plpgsql
SET search_path = pg_catalog
AS $$
BEGIN
    IF NEW.created_at_utc IS NULL OR extract(epoch FROM (clock_timestamp() - NEW.created_at_utc)) > 300
            OR extract(epoch FROM (NEW.created_at_utc - clock_timestamp())) > 60 THEN
        RAISE EXCEPTION 'A new account is recorded now: its created_at_utc must be at most five minutes behind and one minute ahead of the database clock (DL-120)';
    END IF;
    RETURN NEW;
END
$$;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"CREATE OR REPLACE FUNCTION account.guard_account_created_now() RETURNS trigger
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
        }
    }
}
