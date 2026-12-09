using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FlowHub.Works.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class WorkTransferLocations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "LocationTransport",
                schema: "works",
                table: "works",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LostReason",
                schema: "works",
                table: "works",
                type: "character varying(30)",
                maxLength: 30,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "LocationTransport",
                schema: "works",
                table: "works");

            migrationBuilder.DropColumn(
                name: "LostReason",
                schema: "works",
                table: "works");
        }
    }
}
