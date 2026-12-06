using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FlowHub.Consumables.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class PlacedPlates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "placed_plates",
                schema: "consumables",
                columns: table => new
                {
                    DeviceId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Place = table.Column<int>(type: "integer", nullable: false),
                    PlateTypeId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_placed_plates", x => new { x.DeviceId, x.Place });
                    table.ForeignKey(
                        name: "FK_placed_plates_devices_DeviceId",
                        column: x => x.DeviceId,
                        principalSchema: "consumables",
                        principalTable: "devices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "placed_plates",
                schema: "consumables");
        }
    }
}
