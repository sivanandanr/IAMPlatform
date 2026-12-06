using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IAM.Persistence.PostgreSql.Migrations.Audit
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
                name: "mac_key_id",
                schema: "audit",
                table: "audit_event",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true,
                collation: "C");

            migrationBuilder.AddColumn<string>(
                name: "row_mac",
                schema: "audit",
                table: "audit_event",
                type: "character(64)",
                fixedLength: true,
                maxLength: 64,
                nullable: true,
                collation: "C");

            migrationBuilder.AddCheckConstraint(
                name: "ck_audit_event_mac_key_id_code",
                schema: "audit",
                table: "audit_event",
                sql: "\"mac_key_id\" <> '' AND \"mac_key_id\" = btrim(\"mac_key_id\")");

            migrationBuilder.AddCheckConstraint(
                name: "ck_audit_event_row_mac_code",
                schema: "audit",
                table: "audit_event",
                sql: "\"row_mac\" <> '' AND \"row_mac\" = btrim(\"row_mac\")");

            // The writer role inserts every column but seq (ADR-0018); these two are new.
            migrationBuilder.Sql("GRANT INSERT (mac_key_id, row_mac) ON TABLE audit.audit_event TO iam_audit_writer;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Forward-only (DL-020): dropping the columns would erase the proofs of audit evidence.
        }
    }
}
