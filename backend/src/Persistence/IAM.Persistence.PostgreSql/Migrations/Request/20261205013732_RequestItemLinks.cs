using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IAM.Persistence.PostgreSql.Migrations.Request
{
    /// <inheritdoc />
    public partial class RequestItemLinks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "beneficiary_link_id",
                schema: "request",
                table: "request_item",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "links_recorded",
                schema: "request",
                table: "request_item",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "requester_link_id",
                schema: "request",
                table: "request_item",
                type: "uuid",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "beneficiary_link_id",
                schema: "request",
                table: "request_item");

            migrationBuilder.DropColumn(
                name: "links_recorded",
                schema: "request",
                table: "request_item");

            migrationBuilder.DropColumn(
                name: "requester_link_id",
                schema: "request",
                table: "request_item");
        }
    }
}
