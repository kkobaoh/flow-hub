using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FlowHub.Dispatching.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class TransportNumbers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "transport_numbers",
                schema: "dispatching",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false),
                    NextNumber = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_transport_numbers", x => x.Id);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "transport_numbers",
                schema: "dispatching");
        }
    }
}
