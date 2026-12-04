using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FlowHub.Consumables.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class PlatePlaces : Migration
    {
        private static readonly string[] PlaceKey = ["DeviceId", "Place"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "PlatePlaces",
                schema: "consumables",
                table: "devices",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "plate_place_settings",
                schema: "consumables",
                columns: table => new
                {
                    DeviceId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Place = table.Column<int>(type: "integer", nullable: false),
                    Priority = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_plate_place_settings", x => new { x.DeviceId, x.Place });
                    table.ForeignKey(
                        name: "FK_plate_place_settings_devices_DeviceId",
                        column: x => x.DeviceId,
                        principalSchema: "consumables",
                        principalTable: "devices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "plate_place_counts",
                schema: "consumables",
                columns: table => new
                {
                    DeviceId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Place = table.Column<int>(type: "integer", nullable: false),
                    VarietyId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Count = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_plate_place_counts", x => new { x.DeviceId, x.Place, x.VarietyId });
                    table.ForeignKey(
                        name: "FK_plate_place_counts_plate_place_settings_DeviceId_Place",
                        columns: x => new { x.DeviceId, x.Place },
                        principalSchema: "consumables",
                        principalTable: "plate_place_settings",
                        principalColumns: PlaceKey,
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_plate_place_counts_varieties_VarietyId",
                        column: x => x.VarietyId,
                        principalSchema: "consumables",
                        principalTable: "varieties",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_plate_place_counts_VarietyId",
                schema: "consumables",
                table: "plate_place_counts",
                column: "VarietyId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "plate_place_counts",
                schema: "consumables");

            migrationBuilder.DropTable(
                name: "plate_place_settings",
                schema: "consumables");

            migrationBuilder.DropColumn(
                name: "PlatePlaces",
                schema: "consumables",
                table: "devices");
        }
    }
}
