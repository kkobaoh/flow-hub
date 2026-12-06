using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FlowHub.Consumables.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddStockerSettingPriority : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "Priority",
                schema: "consumables",
                table: "stocker_settings",
                type: "integer",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Priority",
                schema: "consumables",
                table: "stocker_settings");
        }
    }
}
