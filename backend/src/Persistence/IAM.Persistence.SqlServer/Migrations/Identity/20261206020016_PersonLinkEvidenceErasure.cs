using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IAM.Persistence.SqlServer.Migrations.Identity
{
    /// <inheritdoc />
    public partial class PersonLinkEvidenceErasure : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // DL-120 h: anonymising a person replaces each evidence note about them with a fixed marker, once, and only after the person
            // is anonymised (rule 9); no other change to a note or a decided link is allowed. A note of spaces only, or the marker itself, is
            // refused on insert on both engines.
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
                WHERE e.[Id] = i.[EndRequestId] AND e.[LinkId] = i.[Id] AND e.[State] = N'Approved' AND e.[DecidedAtUtc] = i.[EndedAtUtc]))
        AND NOT (i.[EvidenceNote] = N'(erased: person anonymised)' AND d.[EvidenceNote] IS NOT NULL AND d.[EvidenceNote] <> N'(erased: person anonymised)'
            AND EXISTS (SELECT i.[State], i.[Checker], i.[DecisionReason], i.[DecidedAtUtc], i.[EndRequestId], i.[EndedAtUtc]
                INTERSECT SELECT d.[State], d.[Checker], d.[DecisionReason], d.[DecidedAtUtc], d.[EndRequestId], d.[EndedAtUtc])))
        THROW 51632, 'Decided identity.PersonLinkRequest rows, and so links, are immutable; an approved link may only be ended once, by its own approved end request at its decision time, and its note erased once when the person is anonymised (DL-116, DL-118, DL-120).', 1;
END;");
            migrationBuilder.Sql(@"DROP TRIGGER [identity].[TR_PersonLinkRequest_Evidence];");
            migrationBuilder.Sql(@"CREATE TRIGGER [identity].[TR_PersonLinkRequest_Evidence] ON [identity].[PersonLinkRequest]
AFTER INSERT, UPDATE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (SELECT 1 FROM inserted i LEFT JOIN deleted d ON d.[Id] = i.[Id]
        WHERE d.[Id] IS NULL AND (i.[EvidenceNote] IS NULL OR LEN(LTRIM(RTRIM(i.[EvidenceNote]))) = 0 OR i.[EvidenceNote] = N'(erased: person anonymised)'))
        THROW 51639, 'A new identity.PersonLinkRequest says what the maker checked (DL-120).', 1;
    IF EXISTS (SELECT 1 FROM deleted d JOIN inserted i ON i.[Id] = d.[Id]
        WHERE NOT EXISTS (SELECT i.[EvidenceNote] INTERSECT SELECT d.[EvidenceNote])
            AND NOT (i.[EvidenceNote] = N'(erased: person anonymised)' AND d.[EvidenceNote] IS NOT NULL AND d.[EvidenceNote] <> N'(erased: person anonymised)'
                AND EXISTS (SELECT 1 FROM [identity].[Person] p WHERE p.[Id] = i.[PersonId] AND p.[AnonymisedByRequestId] IS NOT NULL)))
        THROW 51640, 'identity.PersonLinkRequest evidence notes are immutable, but for one erasure once the person is anonymised (DL-120).', 1;
END;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Restores the DL-120 triggers; only valid on a database holding no erased note (DL-020).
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
            migrationBuilder.Sql(@"DROP TRIGGER [identity].[TR_PersonLinkRequest_Evidence];");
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
    }
}
