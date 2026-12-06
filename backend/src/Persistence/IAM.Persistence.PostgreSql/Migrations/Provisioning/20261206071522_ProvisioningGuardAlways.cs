using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IAM.Persistence.PostgreSql.Migrations.Provisioning
{
    /// <inheritdoc />
    public partial class ProvisioningGuardAlways : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // DL-120 j: the first LinkProblemRecorded re-enabled the item guard with plain ENABLE, which skips it in replica sessions;
            // every guard here fires always.
            migrationBuilder.Sql(@"ALTER TABLE provisioning.provisioning_item ENABLE ALWAYS TRIGGER tr_provisioning_item_guarded;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Forward-only (DL-020): the guard is never weakened.
        }
    }
}
