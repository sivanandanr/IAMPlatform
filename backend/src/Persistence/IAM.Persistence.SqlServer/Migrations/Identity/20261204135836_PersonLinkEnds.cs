using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IAM.Persistence.SqlServer.Migrations.Identity
{
    /// <inheritdoc />
    public partial class PersonLinkEnds : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "EndRequestId",
                schema: "identity",
                table: "PersonLinkRequest",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "EndedAtUtc",
                schema: "identity",
                table: "PersonLinkRequest",
                type: "datetimeoffset(6)",
                precision: 6,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "PersonLinkEndRequest",
                schema: "identity",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    LinkId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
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
                    table.PrimaryKey("PK_PersonLinkEndRequest", x => x.Id);
                    table.CheckConstraint("CK_PersonLinkEndRequest_Checker_Code", "DATALENGTH([Checker]) > 0 AND DATALENGTH([Checker]) = DATALENGTH(LTRIM(RTRIM([Checker])))");
                    table.CheckConstraint("CK_PersonLinkEndRequest_Maker_Code", "DATALENGTH([Maker]) > 0 AND DATALENGTH([Maker]) = DATALENGTH(LTRIM(RTRIM([Maker])))");
                    table.CheckConstraint("CK_PersonLinkEndRequest_SignInId_Code", "DATALENGTH([SignInId]) > 0 AND DATALENGTH([SignInId]) = DATALENGTH(LTRIM(RTRIM([SignInId])))");
                    table.CheckConstraint("CK_PersonLinkEndRequest_State_Code", "DATALENGTH([State]) > 0 AND DATALENGTH([State]) = DATALENGTH(LTRIM(RTRIM([State])))");
                    table.ForeignKey(
                        name: "FK_PersonLinkEndRequest_PersonLinkRequest_LinkId",
                        column: x => x.LinkId,
                        principalSchema: "identity",
                        principalTable: "PersonLinkRequest",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PersonLinkEndRequest_Person_PersonId",
                        column: x => x.PersonId,
                        principalSchema: "identity",
                        principalTable: "Person",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PersonLinkEndRequest_LinkId_State",
                schema: "identity",
                table: "PersonLinkEndRequest",
                columns: new[] { "LinkId", "State" });

            migrationBuilder.CreateIndex(
                name: "IX_PersonLinkEndRequest_PersonId",
                schema: "identity",
                table: "PersonLinkEndRequest",
                column: "PersonId");
            // Hand-written guards (DL-118): a link changes once, when an approved end request ends it, and never again; one link in force
            // per person and per sign-in id (an ended link frees both); one waiting and at most one approved end request per link; end
            // requests are decided by a second person who is not the linked person and never change once decided.
            migrationBuilder.Sql(@"ALTER TABLE [identity].[PersonLinkRequest] ADD CONSTRAINT [CK_PersonLinkRequest_End] CHECK (
    ([EndRequestId] IS NULL AND [EndedAtUtc] IS NULL) OR ([EndRequestId] IS NOT NULL AND [EndedAtUtc] IS NOT NULL AND [State] = N'Approved'));");
            migrationBuilder.Sql(@"DROP INDEX [UX_PersonLinkRequest_OneLinkPerPerson] ON [identity].[PersonLinkRequest];");
            migrationBuilder.Sql(@"DROP INDEX [UX_PersonLinkRequest_OneLinkPerSignIn] ON [identity].[PersonLinkRequest];");
            migrationBuilder.Sql(@"CREATE UNIQUE INDEX [UX_PersonLinkRequest_OneLinkPerPerson] ON [identity].[PersonLinkRequest] ([PersonId]) WHERE [State] = N'Approved' AND [EndedAtUtc] IS NULL;");
            migrationBuilder.Sql(@"CREATE UNIQUE INDEX [UX_PersonLinkRequest_OneLinkPerSignIn] ON [identity].[PersonLinkRequest] ([SignInId]) WHERE [State] = N'Approved' AND [EndedAtUtc] IS NULL;");
            migrationBuilder.Sql(@"ALTER TABLE [identity].[PersonLinkRequest] ADD CONSTRAINT [FK_PersonLinkRequest_EndRequest] FOREIGN KEY ([EndRequestId]) REFERENCES [identity].[PersonLinkEndRequest] ([Id]);");
            migrationBuilder.Sql(@"DROP TRIGGER [identity].[TR_PersonLinkRequest_DecidedImmutable];");
            migrationBuilder.Sql(@"CREATE TRIGGER [identity].[TR_PersonLinkRequest_DecidedImmutable] ON [identity].[PersonLinkRequest]
AFTER UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    IF NOT EXISTS (SELECT 1 FROM inserted) AND EXISTS (SELECT 1 FROM deleted)
        THROW 51630, 'identity.PersonLinkRequest rows are never deleted (DL-116).', 1;
    IF UPDATE([Id]) OR UPDATE([PersonId]) OR UPDATE([SignInId]) OR UPDATE([Maker]) OR UPDATE([Reason]) OR UPDATE([ProposedAtUtc])
        THROW 51631, 'identity.PersonLinkRequest proposal fields are immutable (DL-116).', 1;
    IF EXISTS (SELECT 1 FROM deleted d JOIN inserted i ON i.[Id] = d.[Id] WHERE d.[State] <> N'Proposed' AND NOT (
            d.[State] = N'Approved' AND i.[State] = N'Approved' AND d.[EndRequestId] IS NULL AND i.[EndRequestId] IS NOT NULL AND i.[EndedAtUtc] IS NOT NULL
            AND i.[Checker] = d.[Checker] AND i.[DecidedAtUtc] = d.[DecidedAtUtc]
            AND (i.[DecisionReason] = d.[DecisionReason] OR (i.[DecisionReason] IS NULL AND d.[DecisionReason] IS NULL))))
        THROW 51632, 'Decided identity.PersonLinkRequest rows, and so links, are immutable; an approved link may only be ended once (DL-116, DL-118).', 1;
END;");
            migrationBuilder.Sql(@"ALTER TABLE [identity].[PersonLinkEndRequest] ADD CONSTRAINT [CK_PersonLinkEndRequest_State] CHECK (
    [SignInId] <> [Maker] AND ([Checker] IS NULL OR [Checker] <> [SignInId])
    AND (([State] = N'Proposed' AND [Checker] IS NULL AND [DecisionReason] IS NULL AND [DecidedAtUtc] IS NULL)
    OR ([State] = N'Withdrawn' AND [Checker] IS NOT NULL AND [Checker] = [Maker] AND [DecidedAtUtc] IS NOT NULL)
    OR ([State] = N'Rejected' AND [Checker] IS NOT NULL AND [Checker] <> [Maker] AND [DecisionReason] IS NOT NULL AND [DecidedAtUtc] IS NOT NULL)
    OR ([State] = N'Approved' AND [Checker] IS NOT NULL AND [Checker] <> [Maker] AND [DecidedAtUtc] IS NOT NULL)));");
            migrationBuilder.Sql(@"CREATE UNIQUE INDEX [UX_PersonLinkEndRequest_OnePendingPerLink] ON [identity].[PersonLinkEndRequest] ([LinkId]) WHERE [State] = N'Proposed';");
            migrationBuilder.Sql(@"CREATE UNIQUE INDEX [UX_PersonLinkEndRequest_OneApprovedPerLink] ON [identity].[PersonLinkEndRequest] ([LinkId]) WHERE [State] = N'Approved';");
            migrationBuilder.Sql(@"CREATE TRIGGER [identity].[TR_PersonLinkEndRequest_DecidedImmutable] ON [identity].[PersonLinkEndRequest]
AFTER UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    IF NOT EXISTS (SELECT 1 FROM inserted) AND EXISTS (SELECT 1 FROM deleted)
        THROW 51633, 'identity.PersonLinkEndRequest rows are never deleted (DL-118).', 1;
    IF UPDATE([Id]) OR UPDATE([LinkId]) OR UPDATE([PersonId]) OR UPDATE([SignInId]) OR UPDATE([Maker]) OR UPDATE([Reason]) OR UPDATE([ProposedAtUtc])
        THROW 51634, 'identity.PersonLinkEndRequest proposal fields are immutable (DL-118).', 1;
    IF EXISTS (SELECT 1 FROM deleted WHERE [State] <> N'Proposed')
        THROW 51635, 'Decided identity.PersonLinkEndRequest rows are immutable (DL-118).', 1;
END;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Restores the DL-116 guards; only valid on a database with no ended link (DL-020: forward-only in practice).
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS [identity].[TR_PersonLinkEndRequest_DecidedImmutable];");
            migrationBuilder.Sql(@"ALTER TABLE [identity].[PersonLinkRequest] DROP CONSTRAINT [FK_PersonLinkRequest_EndRequest];");
            migrationBuilder.Sql(@"ALTER TABLE [identity].[PersonLinkRequest] DROP CONSTRAINT [CK_PersonLinkRequest_End];");
            migrationBuilder.Sql(@"DROP INDEX [UX_PersonLinkRequest_OneLinkPerPerson] ON [identity].[PersonLinkRequest];");
            migrationBuilder.Sql(@"DROP INDEX [UX_PersonLinkRequest_OneLinkPerSignIn] ON [identity].[PersonLinkRequest];");
            migrationBuilder.Sql(@"CREATE UNIQUE INDEX [UX_PersonLinkRequest_OneLinkPerPerson] ON [identity].[PersonLinkRequest] ([PersonId]) WHERE [State] = N'Approved';");
            migrationBuilder.Sql(@"CREATE UNIQUE INDEX [UX_PersonLinkRequest_OneLinkPerSignIn] ON [identity].[PersonLinkRequest] ([SignInId]) WHERE [State] = N'Approved';");
            migrationBuilder.Sql(@"DROP TRIGGER [identity].[TR_PersonLinkRequest_DecidedImmutable];");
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
            migrationBuilder.DropTable(
                name: "PersonLinkEndRequest",
                schema: "identity");

            migrationBuilder.DropColumn(
                name: "EndRequestId",
                schema: "identity",
                table: "PersonLinkRequest");

            migrationBuilder.DropColumn(
                name: "EndedAtUtc",
                schema: "identity",
                table: "PersonLinkRequest");
        }
    }
}
