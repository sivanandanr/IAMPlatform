using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IAM.Persistence.SqlServer.Migrations.Identity
{
    /// <inheritdoc />
    public partial class PersonLinkEndTie : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // DL-118 i: links start as Proposed and not ended; a link is ended only once, after approval, by its own approved end request at
            // that request's decision time; end requests start as Proposed and are decided at the database's present time. This stops an end
            // being pointed elsewhere, backdated or written onto a link that was never approved. Someone with the Identity login can still make
            // up a maker and checker for a new end request: slice 10.8 checks ends against their audit records (R-046).
            migrationBuilder.Sql(@"DROP TRIGGER [identity].[TR_PersonLinkRequest_DecidedImmutable];");
            migrationBuilder.Sql(@"CREATE TRIGGER [identity].[TR_PersonLinkRequest_DecidedImmutable] ON [identity].[PersonLinkRequest]
AFTER INSERT, UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    IF NOT EXISTS (SELECT 1 FROM deleted)
    BEGIN
        IF EXISTS (SELECT 1 FROM inserted WHERE [State] <> N'Proposed' OR [EndRequestId] IS NOT NULL OR [EndedAtUtc] IS NOT NULL)
            THROW 51638, 'identity.PersonLinkRequest rows start as Proposed and not ended (DL-116, DL-118).', 1;
        RETURN;
    END;
    IF NOT EXISTS (SELECT 1 FROM inserted)
        THROW 51630, 'identity.PersonLinkRequest rows are never deleted (DL-116).', 1;
    IF UPDATE([Id]) OR UPDATE([PersonId]) OR UPDATE([SignInId]) OR UPDATE([Maker]) OR UPDATE([Reason]) OR UPDATE([ProposedAtUtc])
        THROW 51631, 'identity.PersonLinkRequest proposal fields are immutable (DL-116).', 1;
    IF EXISTS (SELECT 1 FROM deleted d JOIN inserted i ON i.[Id] = d.[Id] WHERE d.[State] = N'Proposed' AND (i.[EndRequestId] IS NOT NULL OR i.[EndedAtUtc] IS NOT NULL))
        THROW 51632, 'A link is ended only after it was approved, by its own approved end request (DL-118).', 1;
    IF EXISTS (SELECT 1 FROM deleted d JOIN inserted i ON i.[Id] = d.[Id] WHERE d.[State] <> N'Proposed' AND NOT (
            d.[State] = N'Approved' AND i.[State] = N'Approved' AND d.[EndRequestId] IS NULL AND i.[EndRequestId] IS NOT NULL AND i.[EndedAtUtc] IS NOT NULL
            AND i.[Checker] = d.[Checker] AND i.[DecidedAtUtc] = d.[DecidedAtUtc]
            AND (i.[DecisionReason] = d.[DecisionReason] OR (i.[DecisionReason] IS NULL AND d.[DecisionReason] IS NULL))
            AND EXISTS (SELECT 1 FROM [identity].[PersonLinkEndRequest] e
                WHERE e.[Id] = i.[EndRequestId] AND e.[LinkId] = i.[Id] AND e.[State] = N'Approved' AND e.[DecidedAtUtc] = i.[EndedAtUtc])))
        THROW 51632, 'Decided identity.PersonLinkRequest rows, and so links, are immutable; an approved link may only be ended once, by its own approved end request at its decision time (DL-116, DL-118).', 1;
END;");
            migrationBuilder.Sql(@"DROP TRIGGER [identity].[TR_PersonLinkEndRequest_DecidedImmutable];");
            migrationBuilder.Sql(@"CREATE TRIGGER [identity].[TR_PersonLinkEndRequest_DecidedImmutable] ON [identity].[PersonLinkEndRequest]
AFTER INSERT, UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    IF NOT EXISTS (SELECT 1 FROM deleted)
    BEGIN
        IF EXISTS (SELECT 1 FROM inserted WHERE [State] <> N'Proposed')
            THROW 51636, 'identity.PersonLinkEndRequest rows start as Proposed (DL-118).', 1;
        RETURN;
    END;
    IF NOT EXISTS (SELECT 1 FROM inserted)
        THROW 51633, 'identity.PersonLinkEndRequest rows are never deleted (DL-118).', 1;
    IF UPDATE([Id]) OR UPDATE([LinkId]) OR UPDATE([PersonId]) OR UPDATE([SignInId]) OR UPDATE([Maker]) OR UPDATE([Reason]) OR UPDATE([ProposedAtUtc])
        THROW 51634, 'identity.PersonLinkEndRequest proposal fields are immutable (DL-118).', 1;
    IF EXISTS (SELECT 1 FROM deleted WHERE [State] <> N'Proposed')
        THROW 51635, 'Decided identity.PersonLinkEndRequest rows are immutable (DL-118).', 1;
    IF EXISTS (SELECT 1 FROM inserted WHERE [DecidedAtUtc] IS NOT NULL AND ABS(DATEDIFF(SECOND, [DecidedAtUtc], SYSDATETIMEOFFSET())) > 300)
        THROW 51637, 'An identity.PersonLinkEndRequest is decided now: its decision time must be within five minutes of the database clock (DL-118).', 1;
END;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Restores the DL-118 guards.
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
            migrationBuilder.Sql(@"DROP TRIGGER [identity].[TR_PersonLinkEndRequest_DecidedImmutable];");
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
    }
}
