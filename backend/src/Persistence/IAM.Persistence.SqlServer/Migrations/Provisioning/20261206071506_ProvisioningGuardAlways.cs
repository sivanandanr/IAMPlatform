using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IAM.Persistence.SqlServer.Migrations.Provisioning
{
    /// <inheritdoc />
    public partial class ProvisioningGuardAlways : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // DL-120 j: re-asserts that the item guard is on after the LinkProblemRecorded backfill (SQL Server has no firing modes; this
            // matches the PostgreSQL migration of the same name).
            migrationBuilder.Sql(@"ENABLE TRIGGER [provisioning].[TR_ProvisioningItem_Guarded] ON [provisioning].[ProvisioningItem];");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Forward-only (DL-020): the guard is never weakened.
        }
    }
}
