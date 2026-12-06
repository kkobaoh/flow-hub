using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace FlowHub.Consumables.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddConsumableHistory : Migration
    {
        private static readonly string[] ConsumableIdAndId = ["ConsumableId", "Id"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "consumable_history",
                schema: "consumables",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ConsumableId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    AtUtcTicks = table.Column<long>(type: "bigint", nullable: false),
                    Kind = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Payload = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_consumable_history", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_consumable_history_AtUtcTicks",
                schema: "consumables",
                table: "consumable_history",
                column: "AtUtcTicks");

            migrationBuilder.CreateIndex(
                name: "IX_consumable_history_ConsumableId_Id",
                schema: "consumables",
                table: "consumable_history",
                columns: ConsumableIdAndId);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "consumable_history",
                schema: "consumables");
        }
    }
}
