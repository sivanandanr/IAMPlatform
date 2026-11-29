using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IAM.Persistence.SqlServer.Migrations.Provisioning
{
    /// <inheritdoc />
    public partial class LedgerSigned : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "SentAtUtc",
                schema: "provisioning",
                table: "ProvisioningOperation",
                type: "datetimeoffset(6)",
                precision: 6,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "KeyId",
                schema: "provisioning",
                table: "OperationLedger",
                type: "nvarchar(32)",
                maxLength: 32,
                nullable: true,
                collation: "Latin1_General_100_BIN2");

            migrationBuilder.AddColumn<string>(
                name: "Mac",
                schema: "provisioning",
                table: "OperationLedger",
                type: "nchar(64)",
                fixedLength: true,
                maxLength: 64,
                nullable: true,
                collation: "Latin1_General_100_BIN2");

            migrationBuilder.AddCheckConstraint(
                name: "CK_OperationLedger_KeyId_Code",
                schema: "provisioning",
                table: "OperationLedger",
                sql: "DATALENGTH([KeyId]) > 0 AND DATALENGTH([KeyId]) = DATALENGTH(LTRIM(RTRIM([KeyId])))");

            migrationBuilder.AddCheckConstraint(
                name: "CK_OperationLedger_Mac_Code",
                schema: "provisioning",
                table: "OperationLedger",
                sql: "DATALENGTH([Mac]) > 0 AND DATALENGTH([Mac]) = DATALENGTH(LTRIM(RTRIM([Mac])))");

            // DL-110: a row is signed by the worker or not at all (a row from before DL-110 stays, and is never trusted). The
            // signature itself is checked by the worker, with a key the database never holds.
            migrationBuilder.Sql(@"ALTER TABLE [provisioning].[OperationLedger] ADD CONSTRAINT [CK_OperationLedger_Signed] CHECK (([KeyId] IS NULL AND [Mac] IS NULL) OR ([KeyId] IS NOT NULL AND [KeyId] NOT LIKE '%[^-0-9A-Za-z._]%' AND [Mac] IS NOT NULL AND LEN([Mac]) = 64 AND [Mac] NOT LIKE '%[^0-9a-f]%'));");

            // DL-110: a step handed to the target stays marked, so no login can make a sent step look never sent, or the reverse
            // once it is set.
            migrationBuilder.Sql(@"CREATE TRIGGER [provisioning].[TR_ProvisioningOperation_Sent] ON [provisioning].[ProvisioningOperation]
AFTER UPDATE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (SELECT 1 FROM inserted i JOIN deleted d ON d.[Id] = i.[Id] WHERE d.[SentAtUtc] IS NOT NULL AND (i.[SentAtUtc] IS NULL OR i.[SentAtUtc] <> d.[SentAtUtc]))
        THROW 51542, 'When a step was sent never changes (DL-110).', 1;
END;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Forward-only (DL-020): Down is for an empty development database; with data, recover by restore and a compensating
            // forward migration.
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS [provisioning].[TR_ProvisioningOperation_Sent];");
            migrationBuilder.Sql("ALTER TABLE [provisioning].[OperationLedger] DROP CONSTRAINT IF EXISTS [CK_OperationLedger_Signed];");
            migrationBuilder.DropCheckConstraint(
                name: "CK_OperationLedger_KeyId_Code",
                schema: "provisioning",
                table: "OperationLedger");

            migrationBuilder.DropCheckConstraint(
                name: "CK_OperationLedger_Mac_Code",
                schema: "provisioning",
                table: "OperationLedger");

            migrationBuilder.DropColumn(
                name: "SentAtUtc",
                schema: "provisioning",
                table: "ProvisioningOperation");

            migrationBuilder.DropColumn(
                name: "KeyId",
                schema: "provisioning",
                table: "OperationLedger");

            migrationBuilder.DropColumn(
                name: "Mac",
                schema: "provisioning",
                table: "OperationLedger");
        }
    }
}
