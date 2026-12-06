using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FlowHub.Consumables.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class PersistConsumables : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "consumables",
                schema: "consumables",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    VarietyId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Kind = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Condition = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Location = table.Column<string>(type: "text", nullable: false),
                    Check = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    ArrivalOrder = table.Column<long>(type: "bigint", nullable: true),
                    ArrivedAtUtcTicks = table.Column<long>(type: "bigint", nullable: true),
                    OriginStationId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    DiscardRequestedBy = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    ShippingRequested = table.Column<bool>(type: "boolean", nullable: false),
                    DesignatedTo = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    ArrivedUnregistered = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_consumables", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "outstanding_replenishments",
                schema: "consumables",
                columns: table => new
                {
                    VarietyId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Count = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_outstanding_replenishments", x => x.VarietyId);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "consumables",
                schema: "consumables");

            migrationBuilder.DropTable(
                name: "outstanding_replenishments",
                schema: "consumables");
        }
    }
}
