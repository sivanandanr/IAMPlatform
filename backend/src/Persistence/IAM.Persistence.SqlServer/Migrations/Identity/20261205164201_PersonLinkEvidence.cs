using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IAM.Persistence.SqlServer.Migrations.Identity
{
    /// <inheritdoc />
    public partial class PersonLinkEvidence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "EvidenceNote",
                schema: "identity",
                table: "PersonLinkRequest",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            // DL-120 c: a new link request carries the maker's note of what they checked, and the note never changes. Rows from before
            // DL-120 keep none; the integrity check then requires that their proposal record carries no evidence hash either.
            migrationBuilder.Sql(@"CREATE TRIGGER [identity].[TR_PersonLinkRequest_Evidence] ON [identity].[PersonLinkRequest]
AFTER INSERT, UPDATE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (SELECT 1 FROM inserted i LEFT JOIN deleted d ON d.[Id] = i.[Id]
        WHERE d.[Id] IS NULL AND (i.[EvidenceNote] IS NULL OR LEN(i.[EvidenceNote]) = 0))
        THROW 51639, 'A new identity.PersonLinkRequest says what the maker checked (DL-120).', 1;
    IF EXISTS (SELECT 1 FROM deleted d JOIN inserted i ON i.[Id] = d.[Id]
        WHERE NOT EXISTS (SELECT i.[EvidenceNote] INTERSECT SELECT d.[EvidenceNote]))
        THROW 51640, 'identity.PersonLinkRequest evidence notes are immutable (DL-120).', 1;
END;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS [identity].[TR_PersonLinkRequest_Evidence];");

            migrationBuilder.DropColumn(
                name: "EvidenceNote",
                schema: "identity",
                table: "PersonLinkRequest");
        }
    }
}
