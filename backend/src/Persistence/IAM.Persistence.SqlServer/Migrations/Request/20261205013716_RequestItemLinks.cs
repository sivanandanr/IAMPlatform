using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IAM.Persistence.SqlServer.Migrations.Request
{
    /// <inheritdoc />
    public partial class RequestItemLinks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "BeneficiaryLinkId",
                schema: "request",
                table: "RequestItem",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "LinksRecorded",
                schema: "request",
                table: "RequestItem",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "RequesterLinkId",
                schema: "request",
                table: "RequestItem",
                type: "uniqueidentifier",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "BeneficiaryLinkId",
                schema: "request",
                table: "RequestItem");

            migrationBuilder.DropColumn(
                name: "LinksRecorded",
                schema: "request",
                table: "RequestItem");

            migrationBuilder.DropColumn(
                name: "RequesterLinkId",
                schema: "request",
                table: "RequestItem");
        }
    }
}
