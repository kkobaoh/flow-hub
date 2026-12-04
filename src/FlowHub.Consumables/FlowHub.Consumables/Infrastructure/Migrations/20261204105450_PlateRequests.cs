using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FlowHub.Consumables.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class PlateRequests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "plate_requests",
                schema: "consumables",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false),
                    DeviceId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Place = table.Column<int>(type: "integer", nullable: false),
                    StationId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    PlateTypeId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Contents = table.Column<string>(type: "text", nullable: false),
                    Designated = table.Column<string>(type: "text", nullable: false),
                    RequestedAtUtcTicks = table.Column<long>(type: "bigint", nullable: false),
                    Stage = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Made = table.Column<string>(type: "text", nullable: false),
                    UnansweredNoticed = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_plate_requests", x => x.Id);
                    table.ForeignKey(
                        name: "FK_plate_requests_devices_DeviceId",
                        column: x => x.DeviceId,
                        principalSchema: "consumables",
                        principalTable: "devices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_plate_requests_stations_StationId",
                        column: x => x.StationId,
                        principalSchema: "consumables",
                        principalTable: "stations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_plate_requests_DeviceId",
                schema: "consumables",
                table: "plate_requests",
                column: "DeviceId");

            migrationBuilder.CreateIndex(
                name: "IX_plate_requests_StationId",
                schema: "consumables",
                table: "plate_requests",
                column: "StationId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "plate_requests",
                schema: "consumables");
        }
    }
}
