using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FlowHub.Consumables.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class PlateCarrierAndEmptyPlates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "PlateCarrier",
                schema: "consumables",
                table: "settings",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "empty_plates",
                schema: "consumables",
                columns: table => new
                {
                    StationId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    PlateTypeId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Count = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_empty_plates", x => new { x.StationId, x.PlateTypeId });
                    table.ForeignKey(
                        name: "FK_empty_plates_plate_types_PlateTypeId",
                        column: x => x.PlateTypeId,
                        principalSchema: "consumables",
                        principalTable: "plate_types",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_empty_plates_stations_StationId",
                        column: x => x.StationId,
                        principalSchema: "consumables",
                        principalTable: "stations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_empty_plates_PlateTypeId",
                schema: "consumables",
                table: "empty_plates",
                column: "PlateTypeId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "empty_plates",
                schema: "consumables");

            migrationBuilder.DropColumn(
                name: "PlateCarrier",
                schema: "consumables",
                table: "settings");
        }
    }
}
