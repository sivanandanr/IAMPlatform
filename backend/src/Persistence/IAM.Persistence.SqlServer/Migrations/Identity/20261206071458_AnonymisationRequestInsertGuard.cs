using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IAM.Persistence.SqlServer.Migrations.Identity
{
    /// <inheritdoc />
    public partial class AnonymisationRequestInsertGuard : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // DL-120 j: an anonymisation request is written as Proposed and decided by a second person; one login can no longer insert an
            // already approved request and anonymise someone on its own (rule 4). The erasure marker is already compared without case here.
            migrationBuilder.Sql(@"CREATE TRIGGER [identity].[TR_PersonAnonymisationRequest_Insert] ON [identity].[PersonAnonymisationRequest]
AFTER INSERT
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (SELECT 1 FROM inserted WHERE [State] <> N'Proposed' OR [Checker] IS NOT NULL OR [DecisionReason] IS NOT NULL OR [DecidedAtUtc] IS NOT NULL OR [LegalHoldCleared] <> 0)
        THROW 51641, 'identity.PersonAnonymisationRequest rows start as Proposed; only a second person decides them (DL-120).', 1;
END;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Removes the insert guard.
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS [identity].[TR_PersonAnonymisationRequest_Insert];");
        }
    }
}
