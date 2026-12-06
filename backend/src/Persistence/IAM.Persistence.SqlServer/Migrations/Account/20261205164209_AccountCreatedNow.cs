using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IAM.Persistence.SqlServer.Migrations.Account
{
    /// <inheritdoc />
    public partial class AccountCreatedNow : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // DL-120 e: a new account is recorded now: its record time must be within five minutes of the database clock, so the account
            // login can't backdate one past the time a link ended (the review gate compares the two).
            migrationBuilder.Sql(@"CREATE TRIGGER [account].[TR_Account_CreatedNow] ON [account].[Account]
AFTER INSERT
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (SELECT 1 FROM inserted WHERE ABS(DATEDIFF_BIG(SECOND, [CreatedAtUtc], SYSDATETIMEOFFSET())) > 300)
        THROW 51221, 'A new account is recorded now: its CreatedAtUtc must be within five minutes of the database clock (DL-120).', 1;
END;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS [account].[TR_Account_CreatedNow];");
        }
    }
}
