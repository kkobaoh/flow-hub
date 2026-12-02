using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FlowHub.Consumables.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddDeviceSlotRanks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "device_slot_ranks",
                schema: "consumables",
                columns: table => new
                {
                    DeviceId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    StockerNumber = table.Column<int>(type: "integer", nullable: false),
                    SlotNumber = table.Column<int>(type: "integer", nullable: false),
                    Rank = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_device_slot_ranks", x => new { x.DeviceId, x.StockerNumber, x.SlotNumber });
                    table.ForeignKey(
                        name: "FK_device_slot_ranks_devices_DeviceId",
                        column: x => x.DeviceId,
                        principalSchema: "consumables",
                        principalTable: "devices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "device_slot_ranks",
                schema: "consumables");
        }
    }
}
