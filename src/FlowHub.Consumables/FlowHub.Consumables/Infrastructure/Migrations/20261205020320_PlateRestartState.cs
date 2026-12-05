using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FlowHub.Consumables.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class PlateRestartState : Migration
    {
        private static readonly string[] PlaceKey = ["DeviceId", "Place"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "plate_needed_since",
                schema: "consumables",
                columns: table => new
                {
                    DeviceId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Place = table.Column<int>(type: "integer", nullable: false),
                    SinceUtcTicks = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_plate_needed_since", x => new { x.DeviceId, x.Place });
                    table.ForeignKey(
                        name: "FK_plate_needed_since_devices_DeviceId",
                        column: x => x.DeviceId,
                        principalSchema: "consumables",
                        principalTable: "devices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "plate_recoveries",
                schema: "consumables",
                columns: table => new
                {
                    DeviceId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Place = table.Column<int>(type: "integer", nullable: false),
                    DecidedAtUtcTicks = table.Column<long>(type: "bigint", nullable: false),
                    Reason = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_plate_recoveries", x => new { x.DeviceId, x.Place });
                    table.ForeignKey(
                        name: "FK_plate_recoveries_placed_plates_DeviceId_Place",
                        columns: x => new { x.DeviceId, x.Place },
                        principalSchema: "consumables",
                        principalTable: "placed_plates",
                        principalColumns: PlaceKey,
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "refused_stations",
                schema: "consumables",
                columns: table => new
                {
                    StationId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_refused_stations", x => x.StationId);
                    table.ForeignKey(
                        name: "FK_refused_stations_stations_StationId",
                        column: x => x.StationId,
                        principalSchema: "consumables",
                        principalTable: "stations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "plate_needed_since",
                schema: "consumables");

            migrationBuilder.DropTable(
                name: "plate_recoveries",
                schema: "consumables");

            migrationBuilder.DropTable(
                name: "refused_stations",
                schema: "consumables");
        }
    }
}
