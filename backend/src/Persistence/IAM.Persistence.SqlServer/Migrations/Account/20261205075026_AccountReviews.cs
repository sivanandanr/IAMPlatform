using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IAM.Persistence.SqlServer.Migrations.Account
{
    /// <inheritdoc />
    public partial class AccountReviews : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AccountReview",
                schema: "account",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    LinkId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Owner = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false, collation: "Latin1_General_100_BIN2"),
                    Maker = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false, collation: "Latin1_General_100_BIN2"),
                    Reason = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    ProposedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: false),
                    State = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false, collation: "Latin1_General_100_BIN2"),
                    Checker = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true, collation: "Latin1_General_100_BIN2"),
                    DecisionReason = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    DecidedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: true),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: false),
                    CreatedBy = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    ModifiedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: false),
                    ModifiedBy = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AccountReview", x => x.Id);
                    table.CheckConstraint("CK_AccountReview_Checker_Code", "DATALENGTH([Checker]) > 0 AND DATALENGTH([Checker]) = DATALENGTH(LTRIM(RTRIM([Checker])))");
                    table.CheckConstraint("CK_AccountReview_Maker_Code", "DATALENGTH([Maker]) > 0 AND DATALENGTH([Maker]) = DATALENGTH(LTRIM(RTRIM([Maker])))");
                    table.CheckConstraint("CK_AccountReview_Owner_Code", "DATALENGTH([Owner]) > 0 AND DATALENGTH([Owner]) = DATALENGTH(LTRIM(RTRIM([Owner])))");
                    table.CheckConstraint("CK_AccountReview_State_Code", "DATALENGTH([State]) > 0 AND DATALENGTH([State]) = DATALENGTH(LTRIM(RTRIM([State])))");
                    table.ForeignKey(
                        name: "FK_AccountReview_Account_AccountId",
                        column: x => x.AccountId,
                        principalSchema: "account",
                        principalTable: "Account",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AccountReview_AccountId_LinkId_State",
                schema: "account",
                table: "AccountReview",
                columns: new[] { "AccountId", "LinkId", "State" });

            // DL-119: the shape of each state; the account's owner never proposes or decides; one pending and one approved review per
            // account and link; a review is inserted as proposed for the account's own owner, never deleted, its proposal never changed,
            // and a decided review never changes.
            migrationBuilder.Sql(@"ALTER TABLE [account].[AccountReview] ADD CONSTRAINT [CK_AccountReview_State] CHECK (
    [Maker] <> [Owner] AND (
    ([State] = N'Proposed' AND [Checker] IS NULL AND [DecisionReason] IS NULL AND [DecidedAtUtc] IS NULL)
    OR ([State] = N'Withdrawn' AND [Checker] IS NOT NULL AND [Checker] = [Maker] AND [DecidedAtUtc] IS NOT NULL)
    OR ([State] = N'Rejected' AND [Checker] IS NOT NULL AND [Checker] <> [Maker] AND [Checker] <> [Owner] AND [DecisionReason] IS NOT NULL AND [DecidedAtUtc] IS NOT NULL)
    OR ([State] = N'Approved' AND [Checker] IS NOT NULL AND [Checker] <> [Maker] AND [Checker] <> [Owner] AND [DecidedAtUtc] IS NOT NULL)));");
            migrationBuilder.Sql(@"CREATE UNIQUE INDEX [UX_AccountReview_OnePending] ON [account].[AccountReview] ([AccountId], [LinkId]) WHERE [State] = N'Proposed';");
            migrationBuilder.Sql(@"CREATE UNIQUE INDEX [UX_AccountReview_OneApproved] ON [account].[AccountReview] ([AccountId], [LinkId]) WHERE [State] = N'Approved';");
            migrationBuilder.Sql(@"CREATE TRIGGER [account].[TR_AccountReview_DecidedImmutable] ON [account].[AccountReview]
AFTER INSERT, UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    IF NOT EXISTS (SELECT 1 FROM inserted) AND EXISTS (SELECT 1 FROM deleted)
        THROW 51215, 'account.AccountReview rows are immutable and cannot be deleted (DL-119).', 1;
    IF NOT EXISTS (SELECT 1 FROM deleted)
    BEGIN
        IF EXISTS (SELECT 1 FROM inserted i WHERE i.[State] <> N'Proposed'
            OR NOT EXISTS (SELECT 1 FROM [account].[Account] a WHERE a.[Id] = i.[AccountId] AND a.[Owner] = i.[Owner]))
            THROW 51216, 'An account review starts as Proposed, for the account''s own owner (DL-119).', 1;
        RETURN;
    END;
    IF UPDATE([Id]) OR UPDATE([AccountId]) OR UPDATE([LinkId]) OR UPDATE([Owner]) OR UPDATE([Maker]) OR UPDATE([Reason]) OR UPDATE([ProposedAtUtc])
        THROW 51217, 'account.AccountReview proposal fields are immutable (DL-119).', 1;
    IF EXISTS (SELECT 1 FROM deleted WHERE [State] <> N'Proposed')
        THROW 51218, 'Decided account.AccountReview rows are immutable (DL-119).', 1;
END;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Only valid on a database that never reviewed an account: treat as forward-only.
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS [account].[TR_AccountReview_DecidedImmutable];");
            migrationBuilder.DropTable(
                name: "AccountReview",
                schema: "account");
        }
    }
}
