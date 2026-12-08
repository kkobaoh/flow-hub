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
                name: "frame_types",
                schema: "works");

            migrationBuilder.DropTable(
                name: "work_sizes",
                schema: "works");
        }
    }
}
