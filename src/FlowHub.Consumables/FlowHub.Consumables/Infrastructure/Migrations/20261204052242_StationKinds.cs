using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FlowHub.Consumables.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class StationKinds : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "station_kinds",
                schema: "consumables",
                columns: table => new
                {
                    StationId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    KindId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_station_kinds", x => new { x.StationId, x.KindId });
                    table.ForeignKey(
                        name: "FK_station_kinds_stations_StationId",
                        column: x => x.StationId,
                        principalSchema: "consumables",
                        principalTable: "stations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            // 消耗品の種類を入れる前からあるステーションは、ピーラーを扱うものとする
            migrationBuilder.Sql("""
                INSERT INTO consumables.station_kinds ("StationId", "KindId")
                SELECT "Id", 'peeler' FROM consumables.stations;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "station_kinds",
                schema: "consumables");
        }
    }
}
