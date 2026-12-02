using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IAM.Persistence.SqlServer.Migrations.Identity
{
    /// <inheritdoc />
    public partial class PersonLinks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "PersonLinkRequest",
                schema: "identity",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PersonId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SignInId = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false, collation: "Latin1_General_100_BIN2"),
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
                    table.PrimaryKey("PK_PersonLinkRequest", x => x.Id);
                    table.CheckConstraint("CK_PersonLinkRequest_Checker_Code", "DATALENGTH([Checker]) > 0 AND DATALENGTH([Checker]) = DATALENGTH(LTRIM(RTRIM([Checker])))");
                    table.CheckConstraint("CK_PersonLinkRequest_Maker_Code", "DATALENGTH([Maker]) > 0 AND DATALENGTH([Maker]) = DATALENGTH(LTRIM(RTRIM([Maker])))");
                    table.CheckConstraint("CK_PersonLinkRequest_SignInId_Code", "DATALENGTH([SignInId]) > 0 AND DATALENGTH([SignInId]) = DATALENGTH(LTRIM(RTRIM([SignInId])))");
                    table.CheckConstraint("CK_PersonLinkRequest_State_Code", "DATALENGTH([State]) > 0 AND DATALENGTH([State]) = DATALENGTH(LTRIM(RTRIM([State])))");
                    table.ForeignKey(
                        name: "FK_PersonLinkRequest_Person_PersonId",
                        column: x => x.PersonId,
                        principalSchema: "identity",
                        principalTable: "Person",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PersonLinkRequest_PersonId_State",
                schema: "identity",
                table: "PersonLinkRequest",
                columns: new[] { "PersonId", "State" });

            migrationBuilder.CreateIndex(
                name: "IX_PersonLinkRequest_SignInId_State",
                schema: "identity",
                table: "PersonLinkRequest",
                columns: new[] { "SignInId", "State" });

            // Hand-written guards (DL-116): the decision's shape, no self-link, no reserved principal as a sign-in id (person:, system:), one link per person and per sign-in id, one waiting
            // request per person and per sign-in id; decided rows never change and no row is deleted.
            migrationBuilder.Sql(@"ALTER TABLE [identity].[PersonLinkRequest] ADD CONSTRAINT [CK_PersonLinkRequest_State] CHECK (
    [SignInId] <> [Maker] AND ([Checker] IS NULL OR [Checker] <> [SignInId]) AND LOWER(LEFT([SignInId], 7)) NOT IN (N'person:', N'system:')
    AND (([State] = N'Proposed' AND [Checker] IS NULL AND [DecisionReason] IS NULL AND [DecidedAtUtc] IS NULL)
    OR ([State] = N'Withdrawn' AND [Checker] IS NOT NULL AND [Checker] = [Maker] AND [DecidedAtUtc] IS NOT NULL)
    OR ([State] = N'Rejected' AND [Checker] IS NOT NULL AND [Checker] <> [Maker] AND [DecisionReason] IS NOT NULL AND [DecidedAtUtc] IS NOT NULL)
    OR ([State] = N'Approved' AND [Checker] IS NOT NULL AND [Checker] <> [Maker] AND [DecidedAtUtc] IS NOT NULL)));");
            migrationBuilder.Sql(@"CREATE UNIQUE INDEX [UX_PersonLinkRequest_OneLinkPerPerson] ON [identity].[PersonLinkRequest] ([PersonId]) WHERE [State] = N'Approved';");
            migrationBuilder.Sql(@"CREATE UNIQUE INDEX [UX_PersonLinkRequest_OneLinkPerSignIn] ON [identity].[PersonLinkRequest] ([SignInId]) WHERE [State] = N'Approved';");
            migrationBuilder.Sql(@"CREATE UNIQUE INDEX [UX_PersonLinkRequest_OnePendingPerPerson] ON [identity].[PersonLinkRequest] ([PersonId]) WHERE [State] = N'Proposed';");
            migrationBuilder.Sql(@"CREATE UNIQUE INDEX [UX_PersonLinkRequest_OnePendingPerSignIn] ON [identity].[PersonLinkRequest] ([SignInId]) WHERE [State] = N'Proposed';");
            migrationBuilder.Sql(@"CREATE TRIGGER [identity].[TR_PersonLinkRequest_DecidedImmutable] ON [identity].[PersonLinkRequest]
AFTER UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    IF NOT EXISTS (SELECT 1 FROM inserted) AND EXISTS (SELECT 1 FROM deleted)
        THROW 51630, 'identity.PersonLinkRequest rows are never deleted (DL-116).', 1;
    IF UPDATE([Id]) OR UPDATE([PersonId]) OR UPDATE([SignInId]) OR UPDATE([Maker]) OR UPDATE([Reason]) OR UPDATE([ProposedAtUtc])
        THROW 51631, 'identity.PersonLinkRequest proposal fields are immutable (DL-116).', 1;
    IF EXISTS (SELECT 1 FROM deleted WHERE [State] <> N'Proposed')
        THROW 51632, 'Decided identity.PersonLinkRequest rows, and so links, are immutable (DL-116).', 1;
END;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS [identity].[TR_PersonLinkRequest_DecidedImmutable];");
            migrationBuilder.DropTable(
                name: "PersonLinkRequest",
                schema: "identity");
        }
    }
}
