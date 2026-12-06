using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FlowHub.Consumables.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class PlateDeliveries : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "NeededByUtcTicks",
                schema: "consumables",
                table: "plate_requests",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<int>(
                name: "Priority",
                schema: "consumables",
                table: "plate_requests",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "TransportId",
                schema: "consumables",
                table: "plate_requests",
                type: "bigint",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "NeededByUtcTicks",
                schema: "consumables",
                table: "plate_requests");

            migrationBuilder.DropColumn(
                name: "Priority",
                schema: "consumables",
                table: "plate_requests");

            migrationBuilder.DropColumn(
                name: "TransportId",
                schema: "consumables",
                table: "plate_requests");
        }
    }
}
