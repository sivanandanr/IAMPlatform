using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IAM.Persistence.SqlServer.Migrations.Account
{
    /// <inheritdoc />
    public partial class AccountMadeFrom : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "MadeFromUtc",
                schema: "account",
                table: "Account",
                type: "datetimeoffset(6)",
                precision: 6,
                nullable: true);

            // DL-119 h: an account provisioning creates records when its making began, no later than it was recorded; a linked account has
            // none; and it never changes, so a link that ended part way through can't be hidden afterwards.
            migrationBuilder.Sql(@"CREATE TRIGGER [account].[TR_Account_MadeFrom] ON [account].[Account]
AFTER INSERT, UPDATE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (SELECT 1 FROM inserted i LEFT JOIN deleted d ON d.[Id] = i.[Id]
        WHERE d.[Id] IS NULL AND (
            (i.[Origin] = N'Created' AND (i.[MadeFromUtc] IS NULL OR i.[MadeFromUtc] > i.[CreatedAtUtc]))
            OR (i.[Origin] <> N'Created' AND i.[MadeFromUtc] IS NOT NULL)))
        THROW 51219, 'A created account records when its making began, no later than it was recorded; a linked account records none (DL-119 h).', 1;
    IF EXISTS (SELECT 1 FROM deleted d JOIN inserted i ON i.[Id] = d.[Id]
        WHERE NOT EXISTS (SELECT i.[MadeFromUtc], i.[CreatedAtUtc] INTERSECT SELECT d.[MadeFromUtc], d.[CreatedAtUtc]))
        THROW 51220, 'An account''s MadeFromUtc and CreatedAtUtc are immutable (DL-119 h).', 1;
END;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS [account].[TR_Account_MadeFrom];");
            migrationBuilder.DropColumn(
                name: "MadeFromUtc",
                schema: "account",
                table: "Account");
        }
    }
}
