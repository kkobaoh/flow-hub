using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FlowHub.Consumables.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class EmptyPlatesReportNumbers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "empty_plates_report_numbers",
                schema: "consumables",
                columns: table => new
                {
                    StationId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Last = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_empty_plates_report_numbers", x => x.StationId);
                    table.ForeignKey(
                        name: "FK_empty_plates_report_numbers_stations_StationId",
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
                name: "empty_plates_report_numbers",
                schema: "consumables");
        }
    }
}
