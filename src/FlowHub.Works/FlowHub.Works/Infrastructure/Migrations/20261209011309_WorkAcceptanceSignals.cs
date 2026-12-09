using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FlowHub.Works.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class WorkAcceptanceSignals : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "DevicePhase",
                schema: "works",
                table: "works",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LocationDevice",
                schema: "works",
                table: "works",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "acceptance_signals",
                schema: "works",
                columns: table => new
                {
                    AcceptorKind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    SerialNumber = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    SinceUtcTicks = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_acceptance_signals", x => new { x.AcceptorKind, x.SerialNumber });
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "acceptance_signals",
                schema: "works");

            migrationBuilder.DropColumn(
                name: "DevicePhase",
                schema: "works",
                table: "works");

            migrationBuilder.DropColumn(
                name: "LocationDevice",
                schema: "works",
                table: "works");
        }
    }
}
