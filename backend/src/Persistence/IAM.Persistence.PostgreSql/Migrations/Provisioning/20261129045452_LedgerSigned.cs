using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IAM.Persistence.PostgreSql.Migrations.Provisioning
{
    /// <inheritdoc />
    public partial class LedgerSigned : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "sent_at_utc",
                schema: "provisioning",
                table: "provisioning_operation",
                type: "timestamp(6) with time zone",
                precision: 6,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "key_id",
                schema: "provisioning",
                table: "operation_ledger",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true,
                collation: "C");

            migrationBuilder.AddColumn<string>(
                name: "mac",
                schema: "provisioning",
                table: "operation_ledger",
                type: "character(64)",
                fixedLength: true,
                maxLength: 64,
                nullable: true,
                collation: "C");

            migrationBuilder.AddCheckConstraint(
                name: "ck_operation_ledger_key_id_code",
                schema: "provisioning",
                table: "operation_ledger",
                sql: "\"key_id\" <> '' AND \"key_id\" = btrim(\"key_id\")");

            migrationBuilder.AddCheckConstraint(
                name: "ck_operation_ledger_mac_code",
                schema: "provisioning",
                table: "operation_ledger",
                sql: "\"mac\" <> '' AND \"mac\" = btrim(\"mac\")");

            // DL-110: a row is signed by the worker or not at all (a row from before DL-110 stays, and is never trusted). Both columns
            // are tested for NULL explicitly: a CHECK that comes out NULL passes. The signature itself is checked by the worker, with a key the database never holds.
            migrationBuilder.Sql(@"ALTER TABLE provisioning.operation_ledger ADD CONSTRAINT ck_operation_ledger_signed CHECK ((key_id IS NULL AND mac IS NULL) OR (key_id IS NOT NULL AND key_id ~ '^[0-9a-z-]{1,32}$' AND mac IS NOT NULL AND mac ~ '^[0-9a-f]{64}$'));");

            // DL-110: a step handed to the target stays marked, so no login can make a sent step look never sent, or the reverse
            // once it is set.
            migrationBuilder.Sql(@"CREATE FUNCTION provisioning.keep_operation_sent() RETURNS trigger
LANGUAGE plpgsql
SET search_path = pg_catalog
AS $$
BEGIN
    IF OLD.sent_at_utc IS NOT NULL AND NEW.sent_at_utc IS DISTINCT FROM OLD.sent_at_utc THEN
        RAISE EXCEPTION 'When a step was sent never changes (DL-110)';
    END IF;
    RETURN NEW;
END
$$;");
            migrationBuilder.Sql("REVOKE ALL ON FUNCTION provisioning.keep_operation_sent() FROM PUBLIC;");
            migrationBuilder.Sql("CREATE TRIGGER tr_provisioning_operation_sent BEFORE UPDATE ON provisioning.provisioning_operation FOR EACH ROW EXECUTE FUNCTION provisioning.keep_operation_sent();");
            migrationBuilder.Sql("ALTER TABLE provisioning.provisioning_operation ENABLE ALWAYS TRIGGER tr_provisioning_operation_sent;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Forward-only (DL-020): Down is for an empty development database; with data, recover by restore and a compensating
            // forward migration.
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS tr_provisioning_operation_sent ON provisioning.provisioning_operation;");
            migrationBuilder.Sql("DROP FUNCTION IF EXISTS provisioning.keep_operation_sent();");
            migrationBuilder.Sql("ALTER TABLE provisioning.operation_ledger DROP CONSTRAINT IF EXISTS ck_operation_ledger_signed;");
            migrationBuilder.DropCheckConstraint(
                name: "ck_operation_ledger_key_id_code",
                schema: "provisioning",
                table: "operation_ledger");

            migrationBuilder.DropCheckConstraint(
                name: "ck_operation_ledger_mac_code",
                schema: "provisioning",
                table: "operation_ledger");

            migrationBuilder.DropColumn(
                name: "sent_at_utc",
                schema: "provisioning",
                table: "provisioning_operation");

            migrationBuilder.DropColumn(
                name: "key_id",
                schema: "provisioning",
                table: "operation_ledger");

            migrationBuilder.DropColumn(
                name: "mac",
                schema: "provisioning",
                table: "operation_ledger");
        }
    }
}
