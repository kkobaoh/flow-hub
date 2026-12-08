using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FlowHub.Works.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class InitialWorks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "works");

            migrationBuilder.CreateTable(
                name: "device_work_settings",
                schema: "works",
                columns: table => new
                {
                    DeviceSerialNumber = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Input = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Output = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Capacity = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_device_work_settings", x => x.DeviceSerialNumber);
                });

            migrationBuilder.CreateTable(
                name: "frame_types",
                schema: "works",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_frame_types", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "loader_work_settings",
                schema: "works",
                columns: table => new
                {
                    LoaderSerialNumber = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Input = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Output = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Capacity = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_loader_work_settings", x => x.LoaderSerialNumber);
                });

            migrationBuilder.CreateTable(
                name: "work_sizes",
                schema: "works",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_work_sizes", x => x.Id);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "device_work_settings",
                schema: "works");

            migrationBuilder.DropTable(
                name: "frame_types",
                schema: "works");

            migrationBuilder.DropTable(
                name: "loader_work_settings",
                schema: "works");

            migrationBuilder.DropTable(
                name: "work_sizes",
                schema: "works");
        }
    }
}
