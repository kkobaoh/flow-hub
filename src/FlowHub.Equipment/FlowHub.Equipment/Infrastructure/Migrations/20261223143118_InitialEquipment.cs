using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FlowHub.Equipment.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class InitialEquipment : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "equipment");

            migrationBuilder.CreateTable(
                name: "devices",
                schema: "equipment",
                columns: table => new
                {
                    SerialNumber = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    TransferPanel = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Kind = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_devices", x => x.SerialNumber);
                });

            migrationBuilder.CreateTable(
                name: "loaders",
                schema: "equipment",
                columns: table => new
                {
                    SerialNumber = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    TransferPanel = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Kind = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_loaders", x => x.SerialNumber);
                });

            migrationBuilder.CreateTable(
                name: "stations",
                schema: "equipment",
                columns: table => new
                {
                    SerialNumber = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    TransferPanel = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_stations", x => x.SerialNumber);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "devices",
                schema: "equipment");

            migrationBuilder.DropTable(
                name: "loaders",
                schema: "equipment");

            migrationBuilder.DropTable(
                name: "stations",
                schema: "equipment");
        }
    }
}
