using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FlowHub.HostLink.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class HostLinkCell : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Recipe",
                schema: "hostlink",
                table: "reports",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Step",
                schema: "hostlink",
                table: "reports",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "TransportId",
                schema: "hostlink",
                table: "reports",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "designations",
                schema: "hostlink",
                columns: table => new
                {
                    CommandId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    WorkId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Recipe = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Size = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Priority = table.Column<int>(type: "integer", nullable: true),
                    Answered = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Status = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    ReceivedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_designations", x => x.CommandId);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "designations",
                schema: "hostlink");

            migrationBuilder.DropColumn(
                name: "Recipe",
                schema: "hostlink",
                table: "reports");

            migrationBuilder.DropColumn(
                name: "Step",
                schema: "hostlink",
                table: "reports");

            migrationBuilder.DropColumn(
                name: "TransportId",
                schema: "hostlink",
                table: "reports");
        }
    }
}
