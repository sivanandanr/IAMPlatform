using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IAM.Persistence.SqlServer.Migrations.Policy
{
    /// <inheritdoc />
    public partial class BirthrightAndSod : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "BirthrightPolicy",
                schema: "policy",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Key = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false, collation: "Latin1_General_100_BIN2"),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: false),
                    CreatedBy = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    ModifiedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: false),
                    ModifiedBy = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BirthrightPolicy", x => x.Id);
                    table.CheckConstraint("CK_BirthrightPolicy_Key_Code", "DATALENGTH([Key]) > 0 AND DATALENGTH([Key]) = DATALENGTH(LTRIM(RTRIM([Key])))");
                });

            migrationBuilder.CreateTable(
                name: "SodChangeRequest",
                schema: "policy",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Kind = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false, collation: "Latin1_General_100_BIN2"),
                    RuleId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Key = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false, collation: "Latin1_General_100_BIN2"),
                    Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    FirstEntitlementId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SecondEntitlementId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ContentHash = table.Column<string>(type: "nchar(64)", fixedLength: true, maxLength: 64, nullable: false, collation: "Latin1_General_100_BIN2"),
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
                    table.PrimaryKey("PK_SodChangeRequest", x => x.Id);
                    table.CheckConstraint("CK_SodChangeRequest_Checker_Code", "DATALENGTH([Checker]) > 0 AND DATALENGTH([Checker]) = DATALENGTH(LTRIM(RTRIM([Checker])))");
                    table.CheckConstraint("CK_SodChangeRequest_ContentHash_Code", "DATALENGTH([ContentHash]) > 0 AND DATALENGTH([ContentHash]) = DATALENGTH(LTRIM(RTRIM([ContentHash])))");
                    table.CheckConstraint("CK_SodChangeRequest_Key_Code", "DATALENGTH([Key]) > 0 AND DATALENGTH([Key]) = DATALENGTH(LTRIM(RTRIM([Key])))");
                    table.CheckConstraint("CK_SodChangeRequest_Kind_Code", "DATALENGTH([Kind]) > 0 AND DATALENGTH([Kind]) = DATALENGTH(LTRIM(RTRIM([Kind])))");
                    table.CheckConstraint("CK_SodChangeRequest_Maker_Code", "DATALENGTH([Maker]) > 0 AND DATALENGTH([Maker]) = DATALENGTH(LTRIM(RTRIM([Maker])))");
                    table.CheckConstraint("CK_SodChangeRequest_State_Code", "DATALENGTH([State]) > 0 AND DATALENGTH([State]) = DATALENGTH(LTRIM(RTRIM([State])))");
                });

            migrationBuilder.CreateTable(
                name: "SodRule",
                schema: "policy",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Key = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false, collation: "Latin1_General_100_BIN2"),
                    Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    FirstEntitlementId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SecondEntitlementId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ContentHash = table.Column<string>(type: "nchar(64)", fixedLength: true, maxLength: 64, nullable: false, collation: "Latin1_General_100_BIN2"),
                    State = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false, collation: "Latin1_General_100_BIN2"),
                    ActivatedByRequestId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RetiredByRequestId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: false),
                    CreatedBy = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    ModifiedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: false),
                    ModifiedBy = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SodRule", x => x.Id);
                    table.CheckConstraint("CK_SodRule_ContentHash_Code", "DATALENGTH([ContentHash]) > 0 AND DATALENGTH([ContentHash]) = DATALENGTH(LTRIM(RTRIM([ContentHash])))");
                    table.CheckConstraint("CK_SodRule_Key_Code", "DATALENGTH([Key]) > 0 AND DATALENGTH([Key]) = DATALENGTH(LTRIM(RTRIM([Key])))");
                    table.CheckConstraint("CK_SodRule_State_Code", "DATALENGTH([State]) > 0 AND DATALENGTH([State]) = DATALENGTH(LTRIM(RTRIM([State])))");
                    table.ForeignKey(
                        name: "FK_SodRule_SodChangeRequest_ActivatedByRequestId",
                        column: x => x.ActivatedByRequestId,
                        principalSchema: "policy",
                        principalTable: "SodChangeRequest",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SodRule_SodChangeRequest_RetiredByRequestId",
                        column: x => x.RetiredByRequestId,
                        principalSchema: "policy",
                        principalTable: "SodChangeRequest",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "BirthrightChangeRequest",
                schema: "policy",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PolicyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Kind = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false, collation: "Latin1_General_100_BIN2"),
                    VersionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    VersionNumber = table.Column<int>(type: "int", nullable: false),
                    ContentHash = table.Column<string>(type: "nchar(64)", fixedLength: true, maxLength: 64, nullable: false, collation: "Latin1_General_100_BIN2"),
                    CompiledHash = table.Column<string>(type: "nchar(64)", fixedLength: true, maxLength: 64, nullable: false, collation: "Latin1_General_100_BIN2"),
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
                    table.PrimaryKey("PK_BirthrightChangeRequest", x => x.Id);
                    table.CheckConstraint("CK_BirthrightChangeRequest_Checker_Code", "DATALENGTH([Checker]) > 0 AND DATALENGTH([Checker]) = DATALENGTH(LTRIM(RTRIM([Checker])))");
                    table.CheckConstraint("CK_BirthrightChangeRequest_CompiledHash_Code", "DATALENGTH([CompiledHash]) > 0 AND DATALENGTH([CompiledHash]) = DATALENGTH(LTRIM(RTRIM([CompiledHash])))");
                    table.CheckConstraint("CK_BirthrightChangeRequest_ContentHash_Code", "DATALENGTH([ContentHash]) > 0 AND DATALENGTH([ContentHash]) = DATALENGTH(LTRIM(RTRIM([ContentHash])))");
                    table.CheckConstraint("CK_BirthrightChangeRequest_Kind_Code", "DATALENGTH([Kind]) > 0 AND DATALENGTH([Kind]) = DATALENGTH(LTRIM(RTRIM([Kind])))");
                    table.CheckConstraint("CK_BirthrightChangeRequest_Maker_Code", "DATALENGTH([Maker]) > 0 AND DATALENGTH([Maker]) = DATALENGTH(LTRIM(RTRIM([Maker])))");
                    table.CheckConstraint("CK_BirthrightChangeRequest_State_Code", "DATALENGTH([State]) > 0 AND DATALENGTH([State]) = DATALENGTH(LTRIM(RTRIM([State])))");
                    table.ForeignKey(
                        name: "FK_BirthrightChangeRequest_BirthrightPolicy_PolicyId",
                        column: x => x.PolicyId,
                        principalSchema: "policy",
                        principalTable: "BirthrightPolicy",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "BirthrightPolicyVersion",
                schema: "policy",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PolicyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    VersionNumber = table.Column<int>(type: "int", nullable: false),
                    State = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false, collation: "Latin1_General_100_BIN2"),
                    Document = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ContentHash = table.Column<string>(type: "nchar(64)", fixedLength: true, maxLength: 64, nullable: false, collation: "Latin1_General_100_BIN2"),
                    CompiledHash = table.Column<string>(type: "nchar(64)", fixedLength: true, maxLength: 64, nullable: false, collation: "Latin1_General_100_BIN2"),
                    EditedBy = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false, collation: "Latin1_General_100_BIN2"),
                    Editors = table.Column<string>(type: "nvarchar(max)", maxLength: 4100, nullable: false),
                    ActivatedByRequestId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RetiredByRequestId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: false),
                    CreatedBy = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    ModifiedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset(6)", precision: 6, nullable: false),
                    ModifiedBy = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BirthrightPolicyVersion", x => x.Id);
                    table.CheckConstraint("CK_BirthrightPolicyVersion_CompiledHash_Code", "DATALENGTH([CompiledHash]) > 0 AND DATALENGTH([CompiledHash]) = DATALENGTH(LTRIM(RTRIM([CompiledHash])))");
                    table.CheckConstraint("CK_BirthrightPolicyVersion_ContentHash_Code", "DATALENGTH([ContentHash]) > 0 AND DATALENGTH([ContentHash]) = DATALENGTH(LTRIM(RTRIM([ContentHash])))");
                    table.CheckConstraint("CK_BirthrightPolicyVersion_EditedBy_Code", "DATALENGTH([EditedBy]) > 0 AND DATALENGTH([EditedBy]) = DATALENGTH(LTRIM(RTRIM([EditedBy])))");
                    table.CheckConstraint("CK_BirthrightPolicyVersion_State_Code", "DATALENGTH([State]) > 0 AND DATALENGTH([State]) = DATALENGTH(LTRIM(RTRIM([State])))");
                    table.ForeignKey(
                        name: "FK_BirthrightPolicyVersion_BirthrightChangeRequest_ActivatedByRequestId",
                        column: x => x.ActivatedByRequestId,
                        principalSchema: "policy",
                        principalTable: "BirthrightChangeRequest",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_BirthrightPolicyVersion_BirthrightChangeRequest_RetiredByRequestId",
                        column: x => x.RetiredByRequestId,
                        principalSchema: "policy",
                        principalTable: "BirthrightChangeRequest",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_BirthrightPolicyVersion_BirthrightPolicy_PolicyId",
                        column: x => x.PolicyId,
                        principalSchema: "policy",
                        principalTable: "BirthrightPolicy",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_BirthrightChangeRequest_PolicyId",
                schema: "policy",
                table: "BirthrightChangeRequest",
                column: "PolicyId");

            migrationBuilder.CreateIndex(
                name: "IX_BirthrightChangeRequest_State_ProposedAtUtc",
                schema: "policy",
                table: "BirthrightChangeRequest",
                columns: new[] { "State", "ProposedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_BirthrightChangeRequest_VersionId",
                schema: "policy",
                table: "BirthrightChangeRequest",
                column: "VersionId");

            migrationBuilder.CreateIndex(
                name: "IX_BirthrightPolicy_Key",
                schema: "policy",
                table: "BirthrightPolicy",
                column: "Key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BirthrightPolicyVersion_ActivatedByRequestId",
                schema: "policy",
                table: "BirthrightPolicyVersion",
                column: "ActivatedByRequestId");

            migrationBuilder.CreateIndex(
                name: "IX_BirthrightPolicyVersion_PolicyId_VersionNumber",
                schema: "policy",
                table: "BirthrightPolicyVersion",
                columns: new[] { "PolicyId", "VersionNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BirthrightPolicyVersion_RetiredByRequestId",
                schema: "policy",
                table: "BirthrightPolicyVersion",
                column: "RetiredByRequestId");

            migrationBuilder.CreateIndex(
                name: "IX_SodChangeRequest_RuleId",
                schema: "policy",
                table: "SodChangeRequest",
                column: "RuleId");

            migrationBuilder.CreateIndex(
                name: "IX_SodChangeRequest_State_ProposedAtUtc",
                schema: "policy",
                table: "SodChangeRequest",
                columns: new[] { "State", "ProposedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_SodRule_ActivatedByRequestId",
                schema: "policy",
                table: "SodRule",
                column: "ActivatedByRequestId");

            migrationBuilder.CreateIndex(
                name: "IX_SodRule_FirstEntitlementId_SecondEntitlementId",
                schema: "policy",
                table: "SodRule",
                columns: new[] { "FirstEntitlementId", "SecondEntitlementId" });

            migrationBuilder.CreateIndex(
                name: "IX_SodRule_Key",
                schema: "policy",
                table: "SodRule",
                column: "Key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SodRule_RetiredByRequestId",
                schema: "policy",
                table: "SodRule",
                column: "RetiredByRequestId");

            migrationBuilder.CreateIndex(
                name: "IX_SodRule_SecondEntitlementId",
                schema: "policy",
                table: "SodRule",
                column: "SecondEntitlementId");

            migrationBuilder.AddForeignKey(
                name: "FK_BirthrightChangeRequest_BirthrightPolicyVersion_VersionId",
                schema: "policy",
                table: "BirthrightChangeRequest",
                column: "VersionId",
                principalSchema: "policy",
                principalTable: "BirthrightPolicyVersion",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            // Hand-written guards (DL-112): published versions and rules never change, and only an approved request publishes or retires them.
            migrationBuilder.Sql(@"ALTER TABLE [policy].[BirthrightPolicy] ADD CONSTRAINT [CK_BirthrightPolicy_Key] CHECK (LEN([Key]) BETWEEN 2 AND 64 AND [Key] COLLATE Latin1_General_BIN2 LIKE '[a-z]%' AND [Key] COLLATE Latin1_General_BIN2 NOT LIKE '%[^a-z0-9_]%');");
            migrationBuilder.Sql(@"ALTER TABLE [policy].[BirthrightPolicyVersion] ADD CONSTRAINT [CK_BirthrightPolicyVersion_State] CHECK (
    ([State] = N'Draft' AND [ActivatedByRequestId] IS NULL AND [RetiredByRequestId] IS NULL)
    OR ([State] IN (N'Active', N'Superseded') AND [ActivatedByRequestId] IS NOT NULL AND [RetiredByRequestId] IS NULL)
    OR ([State] = N'Retired' AND [ActivatedByRequestId] IS NOT NULL AND [RetiredByRequestId] IS NOT NULL));");
            migrationBuilder.Sql(@"ALTER TABLE [policy].[BirthrightPolicyVersion] ADD CONSTRAINT [CK_BirthrightPolicyVersion_Shape] CHECK (LEN([ContentHash]) = 64 AND [ContentHash] COLLATE Latin1_General_BIN2 NOT LIKE '%[^0-9a-f]%' AND LEN([CompiledHash]) = 64 AND [CompiledHash] COLLATE Latin1_General_BIN2 NOT LIKE '%[^0-9a-f]%' AND [VersionNumber] >= 1 AND DATALENGTH([Document]) <= 1048576);");
            migrationBuilder.Sql(@"CREATE UNIQUE INDEX [UX_BirthrightPolicyVersion_OneDraft] ON [policy].[BirthrightPolicyVersion] ([PolicyId]) WHERE [State] = N'Draft';");
            migrationBuilder.Sql(@"CREATE UNIQUE INDEX [UX_BirthrightPolicyVersion_OneActive] ON [policy].[BirthrightPolicyVersion] ([PolicyId]) WHERE [State] = N'Active';");
            migrationBuilder.Sql(@"ALTER TABLE [policy].[BirthrightChangeRequest] ADD CONSTRAINT [CK_BirthrightChangeRequest_State] CHECK (
    [Kind] IN (N'Publish', N'Retire') AND (
    ([State] = N'Proposed' AND [Checker] IS NULL AND [DecisionReason] IS NULL AND [DecidedAtUtc] IS NULL)
    OR ([State] = N'Withdrawn' AND [Checker] IS NOT NULL AND [Checker] = [Maker] AND [DecidedAtUtc] IS NOT NULL)
    OR ([State] = N'Rejected' AND [Checker] IS NOT NULL AND [Checker] <> [Maker] AND [DecisionReason] IS NOT NULL AND [DecidedAtUtc] IS NOT NULL)
    OR ([State] = N'Approved' AND [Checker] IS NOT NULL AND [Checker] <> [Maker] AND [DecidedAtUtc] IS NOT NULL)));");
            migrationBuilder.Sql(@"ALTER TABLE [policy].[BirthrightChangeRequest] ADD CONSTRAINT [CK_BirthrightChangeRequest_Hashes] CHECK (LEN([ContentHash]) = 64 AND [ContentHash] COLLATE Latin1_General_BIN2 NOT LIKE '%[^0-9a-f]%' AND LEN([CompiledHash]) = 64 AND [CompiledHash] COLLATE Latin1_General_BIN2 NOT LIKE '%[^0-9a-f]%' AND [VersionNumber] >= 1);");
            migrationBuilder.Sql(@"CREATE UNIQUE INDEX [UX_BirthrightChangeRequest_OnePending] ON [policy].[BirthrightChangeRequest] ([PolicyId]) WHERE [State] = N'Proposed';");
            migrationBuilder.Sql(@"ALTER TABLE [policy].[BirthrightChangeRequest] ADD CONSTRAINT [AK_BirthrightChangeRequest_Id_VersionId] UNIQUE ([Id], [VersionId]);");
            migrationBuilder.Sql(@"ALTER TABLE [policy].[BirthrightPolicyVersion] ADD CONSTRAINT [FK_BirthrightPolicyVersion_Activation_Names] FOREIGN KEY ([ActivatedByRequestId], [Id]) REFERENCES [policy].[BirthrightChangeRequest] ([Id], [VersionId]);");
            migrationBuilder.Sql(@"ALTER TABLE [policy].[BirthrightPolicyVersion] ADD CONSTRAINT [FK_BirthrightPolicyVersion_Retirement_Names] FOREIGN KEY ([RetiredByRequestId], [Id]) REFERENCES [policy].[BirthrightChangeRequest] ([Id], [VersionId]);");
            migrationBuilder.Sql(@"ALTER TABLE [policy].[SodRule] ADD CONSTRAINT [CK_SodRule_Shape] CHECK (
    LEN([Key]) BETWEEN 2 AND 64 AND [Key] COLLATE Latin1_General_BIN2 LIKE '[a-z]%' AND [Key] COLLATE Latin1_General_BIN2 NOT LIKE '%[^a-z0-9_]%'
    AND LEN(LTRIM(RTRIM([Name]))) > 0
    AND CONVERT(char(36), [FirstEntitlementId]) COLLATE Latin1_General_BIN2 < CONVERT(char(36), [SecondEntitlementId]) COLLATE Latin1_General_BIN2
    AND LEN([ContentHash]) = 64 AND [ContentHash] COLLATE Latin1_General_BIN2 NOT LIKE '%[^0-9a-f]%'
    AND (([State] = N'Active' AND [RetiredByRequestId] IS NULL) OR ([State] = N'Retired' AND [RetiredByRequestId] IS NOT NULL)));");
            migrationBuilder.Sql(@"CREATE UNIQUE INDEX [UX_SodRule_OneActivePair] ON [policy].[SodRule] ([FirstEntitlementId], [SecondEntitlementId]) WHERE [State] = N'Active';");
            migrationBuilder.Sql(@"ALTER TABLE [policy].[SodChangeRequest] ADD CONSTRAINT [CK_SodChangeRequest_State] CHECK (
    [Kind] IN (N'Publish', N'Retire')
    AND LEN([Key]) BETWEEN 2 AND 64 AND [Key] COLLATE Latin1_General_BIN2 LIKE '[a-z]%' AND [Key] COLLATE Latin1_General_BIN2 NOT LIKE '%[^a-z0-9_]%'
    AND CONVERT(char(36), [FirstEntitlementId]) COLLATE Latin1_General_BIN2 < CONVERT(char(36), [SecondEntitlementId]) COLLATE Latin1_General_BIN2
    AND LEN([ContentHash]) = 64 AND [ContentHash] COLLATE Latin1_General_BIN2 NOT LIKE '%[^0-9a-f]%' AND (
    ([State] = N'Proposed' AND [Checker] IS NULL AND [DecisionReason] IS NULL AND [DecidedAtUtc] IS NULL)
    OR ([State] = N'Withdrawn' AND [Checker] IS NOT NULL AND [Checker] = [Maker] AND [DecidedAtUtc] IS NOT NULL)
    OR ([State] = N'Rejected' AND [Checker] IS NOT NULL AND [Checker] <> [Maker] AND [DecisionReason] IS NOT NULL AND [DecidedAtUtc] IS NOT NULL)
    OR ([State] = N'Approved' AND [Checker] IS NOT NULL AND [Checker] <> [Maker] AND [DecidedAtUtc] IS NOT NULL)));");
            migrationBuilder.Sql(@"CREATE UNIQUE INDEX [UX_SodChangeRequest_OnePendingPerRule] ON [policy].[SodChangeRequest] ([RuleId]) WHERE [State] = N'Proposed';");
            migrationBuilder.Sql(@"CREATE UNIQUE INDEX [UX_SodChangeRequest_OnePendingPerKey] ON [policy].[SodChangeRequest] ([Key]) WHERE [State] = N'Proposed';");
            migrationBuilder.Sql(@"ALTER TABLE [policy].[SodChangeRequest] ADD CONSTRAINT [AK_SodChangeRequest_Id_RuleId] UNIQUE ([Id], [RuleId]);");
            migrationBuilder.Sql(@"ALTER TABLE [policy].[SodRule] ADD CONSTRAINT [FK_SodRule_Activation_Names] FOREIGN KEY ([ActivatedByRequestId], [Id]) REFERENCES [policy].[SodChangeRequest] ([Id], [RuleId]);");
            migrationBuilder.Sql(@"ALTER TABLE [policy].[SodRule] ADD CONSTRAINT [FK_SodRule_Retirement_Names] FOREIGN KEY ([RetiredByRequestId], [Id]) REFERENCES [policy].[SodChangeRequest] ([Id], [RuleId]);");
            migrationBuilder.Sql(@"CREATE TRIGGER [policy].[TR_BirthrightPolicy_Immutable] ON [policy].[BirthrightPolicy]
AFTER UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    IF NOT EXISTS (SELECT 1 FROM inserted) AND EXISTS (SELECT 1 FROM deleted)
        THROW 51701, 'policy.BirthrightPolicy rows cannot be deleted (DL-112).', 1;
    IF UPDATE([Id]) OR EXISTS (SELECT 1 FROM deleted d JOIN inserted i ON i.[Id] = d.[Id] WHERE i.[Key] <> d.[Key])
        THROW 51702, 'A birthright policy id and key are immutable (DL-112).', 1;
END;");
            migrationBuilder.Sql(@"CREATE TRIGGER [policy].[TR_BirthrightPolicyVersion_Immutable] ON [policy].[BirthrightPolicyVersion]
AFTER INSERT, UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (SELECT 1 FROM inserted) AND EXISTS (SELECT 1 FROM deleted) AND (UPDATE([Id]) OR UPDATE([PolicyId]) OR UPDATE([VersionNumber]))
        THROW 51703, 'Birthright policy version id, policy and number are immutable (DL-112).', 1;
    IF NOT EXISTS (SELECT 1 FROM inserted) AND EXISTS (SELECT 1 FROM deleted WHERE [State] <> N'Draft')
        THROW 51704, 'Published birthright policy versions are immutable (DL-112).', 1;
    IF EXISTS (
        SELECT 1 FROM deleted d JOIN inserted i ON i.[Id] = d.[Id]
        WHERE d.[State] <> N'Draft' AND NOT (
            d.[State] = N'Active' AND i.[State] IN (N'Superseded', N'Retired') AND i.[Document] = d.[Document] AND i.[ContentHash] = d.[ContentHash]
            AND i.[CompiledHash] = d.[CompiledHash] AND i.[EditedBy] = d.[EditedBy] AND i.[Editors] = d.[Editors] AND i.[ActivatedByRequestId] = d.[ActivatedByRequestId]))
        THROW 51704, 'Published birthright policy versions are immutable; an active version can only be superseded or retired (DL-112).', 1;
    IF EXISTS (
        SELECT 1 FROM inserted i LEFT JOIN deleted d ON d.[Id] = i.[Id]
        WHERE i.[State] <> N'Draft' AND (d.[Id] IS NULL OR d.[State] = N'Draft')
        AND (i.[State] <> N'Active' OR NOT EXISTS (
            SELECT 1 FROM [policy].[BirthrightChangeRequest] r WITH (READCOMMITTEDLOCK)
            WHERE r.[Id] = i.[ActivatedByRequestId] AND r.[VersionId] = i.[Id] AND r.[Kind] = N'Publish' AND r.[State] = N'Approved'
            AND r.[PolicyId] = i.[PolicyId] AND r.[VersionNumber] = i.[VersionNumber] AND r.[ContentHash] = i.[ContentHash]
            AND r.[CompiledHash] = i.[CompiledHash] AND r.[Checker] <> i.[EditedBy])))
        THROW 51705, 'A birthright policy version is published only by an approved request naming it, decided by someone who did not write it (DL-112).', 1;
    IF EXISTS (
        SELECT 1 FROM inserted i JOIN deleted d ON d.[Id] = i.[Id]
        WHERE d.[State] = N'Active' AND i.[State] = N'Retired' AND NOT EXISTS (
            SELECT 1 FROM [policy].[BirthrightChangeRequest] r WITH (READCOMMITTEDLOCK)
            WHERE r.[Id] = i.[RetiredByRequestId] AND r.[VersionId] = i.[Id] AND r.[Kind] = N'Retire' AND r.[State] = N'Approved'
            AND r.[PolicyId] = i.[PolicyId] AND r.[ContentHash] = i.[ContentHash]))
        THROW 51706, 'A birthright policy version is retired only by an approved request naming it (DL-112).', 1;
END;");
            migrationBuilder.Sql(@"CREATE TRIGGER [policy].[TR_BirthrightChangeRequest_DecidedImmutable] ON [policy].[BirthrightChangeRequest]
AFTER UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    IF NOT EXISTS (SELECT 1 FROM inserted) AND EXISTS (SELECT 1 FROM deleted)
        THROW 51707, 'policy.BirthrightChangeRequest rows are immutable and cannot be deleted (DL-112).', 1;
    IF UPDATE([Id]) OR UPDATE([PolicyId]) OR UPDATE([Kind]) OR UPDATE([VersionId]) OR UPDATE([VersionNumber]) OR UPDATE([ContentHash]) OR UPDATE([CompiledHash]) OR UPDATE([Maker]) OR UPDATE([Reason]) OR UPDATE([ProposedAtUtc])
        THROW 51708, 'policy.BirthrightChangeRequest proposal fields are immutable (DL-112).', 1;
    IF EXISTS (SELECT 1 FROM deleted WHERE [State] <> N'Proposed')
        THROW 51709, 'Decided policy.BirthrightChangeRequest rows are immutable (DL-112).', 1;
END;");
            migrationBuilder.Sql(@"CREATE TRIGGER [policy].[TR_SodRule_Immutable] ON [policy].[SodRule]
AFTER INSERT, UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    IF NOT EXISTS (SELECT 1 FROM inserted) AND EXISTS (SELECT 1 FROM deleted)
        THROW 51710, 'policy.SodRule rows cannot be deleted (DL-112).', 1;
    IF EXISTS (SELECT 1 FROM deleted) AND (UPDATE([Id]) OR UPDATE([Key]) OR UPDATE([Name]) OR UPDATE([FirstEntitlementId]) OR UPDATE([SecondEntitlementId]) OR UPDATE([ContentHash]) OR UPDATE([ActivatedByRequestId]))
        THROW 51711, 'An SoD rule never changes; it can only be retired (DL-112).', 1;
    IF NOT EXISTS (SELECT 1 FROM deleted) AND EXISTS (
        SELECT 1 FROM inserted i
        WHERE i.[State] <> N'Active' OR NOT EXISTS (
            SELECT 1 FROM [policy].[SodChangeRequest] r WITH (READCOMMITTEDLOCK)
            WHERE r.[Id] = i.[ActivatedByRequestId] AND r.[RuleId] = i.[Id] AND r.[Kind] = N'Publish' AND r.[State] = N'Approved'
            AND r.[Key] = i.[Key] AND r.[Name] = i.[Name] AND r.[FirstEntitlementId] = i.[FirstEntitlementId]
            AND r.[SecondEntitlementId] = i.[SecondEntitlementId] AND r.[ContentHash] = i.[ContentHash]))
        THROW 51712, 'An SoD rule is written only by an approved request that carries it (DL-112).', 1;
    IF EXISTS (
        SELECT 1 FROM inserted i JOIN deleted d ON d.[Id] = i.[Id]
        WHERE d.[State] <> N'Active' OR i.[State] <> N'Retired' OR NOT EXISTS (
            SELECT 1 FROM [policy].[SodChangeRequest] r WITH (READCOMMITTEDLOCK)
            WHERE r.[Id] = i.[RetiredByRequestId] AND r.[RuleId] = i.[Id] AND r.[Kind] = N'Retire' AND r.[State] = N'Approved' AND r.[ContentHash] = i.[ContentHash]))
        THROW 51713, 'An active SoD rule is retired only by an approved request naming it, and a retired rule never changes (DL-112).', 1;
END;");
            migrationBuilder.Sql(@"CREATE TRIGGER [policy].[TR_SodChangeRequest_DecidedImmutable] ON [policy].[SodChangeRequest]
AFTER UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    IF NOT EXISTS (SELECT 1 FROM inserted) AND EXISTS (SELECT 1 FROM deleted)
        THROW 51714, 'policy.SodChangeRequest rows are immutable and cannot be deleted (DL-112).', 1;
    IF UPDATE([Id]) OR UPDATE([Kind]) OR UPDATE([RuleId]) OR UPDATE([Key]) OR UPDATE([Name]) OR UPDATE([FirstEntitlementId]) OR UPDATE([SecondEntitlementId]) OR UPDATE([ContentHash]) OR UPDATE([Maker]) OR UPDATE([Reason]) OR UPDATE([ProposedAtUtc])
        THROW 51715, 'policy.SodChangeRequest proposal fields are immutable (DL-112).', 1;
    IF EXISTS (SELECT 1 FROM deleted WHERE [State] <> N'Proposed')
        THROW 51716, 'Decided policy.SodChangeRequest rows are immutable (DL-112).', 1;
END;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Drops the guards; only valid on a database that holds no birthright policy or SoD rule worth keeping (DL-020).
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS [policy].[TR_SodChangeRequest_DecidedImmutable];");
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS [policy].[TR_SodRule_Immutable];");
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS [policy].[TR_BirthrightChangeRequest_DecidedImmutable];");
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS [policy].[TR_BirthrightPolicyVersion_Immutable];");
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS [policy].[TR_BirthrightPolicy_Immutable];");
            migrationBuilder.Sql(@"ALTER TABLE [policy].[SodRule] DROP CONSTRAINT [FK_SodRule_Retirement_Names];");
            migrationBuilder.Sql(@"ALTER TABLE [policy].[SodRule] DROP CONSTRAINT [FK_SodRule_Activation_Names];");
            migrationBuilder.Sql(@"ALTER TABLE [policy].[BirthrightPolicyVersion] DROP CONSTRAINT [FK_BirthrightPolicyVersion_Retirement_Names];");
            migrationBuilder.Sql(@"ALTER TABLE [policy].[BirthrightPolicyVersion] DROP CONSTRAINT [FK_BirthrightPolicyVersion_Activation_Names];");
            migrationBuilder.DropForeignKey(
                name: "FK_BirthrightChangeRequest_BirthrightPolicyVersion_VersionId",
                schema: "policy",
                table: "BirthrightChangeRequest");

            migrationBuilder.DropTable(
                name: "SodRule",
                schema: "policy");

            migrationBuilder.DropTable(
                name: "SodChangeRequest",
                schema: "policy");

            migrationBuilder.DropTable(
                name: "BirthrightPolicyVersion",
                schema: "policy");

            migrationBuilder.DropTable(
                name: "BirthrightChangeRequest",
                schema: "policy");

            migrationBuilder.DropTable(
                name: "BirthrightPolicy",
                schema: "policy");
        }
    }
}
