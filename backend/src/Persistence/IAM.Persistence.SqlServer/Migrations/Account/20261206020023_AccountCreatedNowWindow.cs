using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IAM.Persistence.SqlServer.Migrations.Account
{
    /// <inheritdoc />
    public partial class AccountCreatedNowWindow : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // DL-120 h: a new account's record time may be up to five minutes behind the database clock but at most one minute ahead of it.
            migrationBuilder.Sql(@"CREATE OR ALTER TRIGGER [account].[TR_Account_CreatedNow] ON [account].[Account]
AFTER INSERT
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (SELECT 1 FROM inserted WHERE [CreatedAtUtc] IS NULL OR DATEDIFF_BIG(SECOND, [CreatedAtUtc], SYSDATETIMEOFFSET()) > 300
            OR DATEDIFF_BIG(SECOND, SYSDATETIMEOFFSET(), [CreatedAtUtc]) > 60)
        THROW 51221, 'A new account is recorded now: its CreatedAtUtc must be at most five minutes behind and one minute ahead of the database clock (DL-120).', 1;
END;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"CREATE OR ALTER TRIGGER [account].[TR_Account_CreatedNow] ON [account].[Account]
AFTER INSERT
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (SELECT 1 FROM inserted WHERE ABS(DATEDIFF_BIG(SECOND, [CreatedAtUtc], SYSDATETIMEOFFSET())) > 300)
        THROW 51221, 'A new account is recorded now: its CreatedAtUtc must be within five minutes of the database clock (DL-120).', 1;
END;");
        }
    }
}
