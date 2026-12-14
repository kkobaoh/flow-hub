using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace FlowHub.HostLink.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class HostLinkPreposition : Migration
    {
        private static readonly string[] DeviceAndLoadedAt = ["SerialNumber", "LoadedAtUtcTicks"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "pickup_waits",
                schema: "hostlink",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    SerialNumber = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    FinishedAtUtcTicks = table.Column<long>(type: "bigint", nullable: false),
                    LoadedAtUtcTicks = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_pickup_waits", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "process_runs",
                schema: "hostlink",
                columns: table => new
                {
                    SerialNumber = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Position = table.Column<int>(type: "integer", nullable: false),
                    StartedAtUtcTicks = table.Column<long>(type: "bigint", nullable: false),
                    FinishedAtUtcTicks = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_process_runs", x => new { x.SerialNumber, x.Position });
                });

            migrationBuilder.CreateIndex(
                name: "IX_pickup_waits_LoadedAtUtcTicks",
                schema: "hostlink",
                table: "pickup_waits",
                column: "LoadedAtUtcTicks");

            migrationBuilder.CreateIndex(
                name: "IX_pickup_waits_SerialNumber_LoadedAtUtcTicks",
                schema: "hostlink",
                table: "pickup_waits",
                columns: DeviceAndLoadedAt);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "pickup_waits",
                schema: "hostlink");

            migrationBuilder.DropTable(
                name: "process_runs",
                schema: "hostlink");
        }
    }
}
