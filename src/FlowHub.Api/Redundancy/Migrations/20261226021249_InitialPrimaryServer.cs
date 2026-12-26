using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FlowHub.Api.Redundancy.Migrations
{
    /// <inheritdoc />
    public partial class InitialPrimaryServer : Migration
    {
        private static readonly string[] PrimaryServerColumns = ["Id", "Beat", "Generation", "Holder", "Released"];
        private static readonly object[] FirstRow = [1, 0L, 0L, "", true];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "server");

            migrationBuilder.CreateTable(
                name: "primary_server",
                schema: "server",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false),
                    Generation = table.Column<long>(type: "bigint", nullable: false),
                    Holder = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Beat = table.Column<long>(type: "bigint", nullable: false),
                    Released = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_primary_server", x => x.Id);
                });

            migrationBuilder.InsertData(
                schema: "server",
                table: "primary_server",
                columns: PrimaryServerColumns,
                values: FirstRow);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "primary_server",
                schema: "server");
        }
    }
}
