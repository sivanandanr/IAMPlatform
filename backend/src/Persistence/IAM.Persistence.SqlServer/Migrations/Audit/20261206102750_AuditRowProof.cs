using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IAM.Persistence.SqlServer.Migrations.Audit
{
    /// <inheritdoc />
    public partial class AuditRowProof : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // P0-013b (DL-121): every audit row carries a keyed proof of its row hash. Rows written before it keep nulls and are no
            // evidence; the table stays append-only, so they are never signed afterwards.
            migrationBuilder.AddColumn<string>(
                name: "MacKeyId",
                schema: "audit",
                table: "AuditEvent",
                type: "nvarchar(32)",
                maxLength: 32,
                nullable: true,
                collation: "Latin1_General_100_BIN2");

            migrationBuilder.AddColumn<string>(
                name: "RowMac",
                schema: "audit",
                table: "AuditEvent",
                type: "nchar(64)",
                fixedLength: true,
                maxLength: 64,
                nullable: true,
                collation: "Latin1_General_100_BIN2");

            migrationBuilder.AddCheckConstraint(
                name: "CK_AuditEvent_MacKeyId_Code",
                schema: "audit",
                table: "AuditEvent",
                sql: "DATALENGTH([MacKeyId]) > 0 AND DATALENGTH([MacKeyId]) = DATALENGTH(LTRIM(RTRIM([MacKeyId])))");

            migrationBuilder.AddCheckConstraint(
                name: "CK_AuditEvent_RowMac_Code",
                schema: "audit",
                table: "AuditEvent",
                sql: "DATALENGTH([RowMac]) > 0 AND DATALENGTH([RowMac]) = DATALENGTH(LTRIM(RTRIM([RowMac])))");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Forward-only (DL-020): dropping the columns would erase the proofs of audit evidence.
        }
    }
}
