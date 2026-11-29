using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FlowHub.Notifications.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class NoticeVisibility : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "RequiredPermission",
                schema: "notifications",
                table: "notices",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "RequiredPermission",
                schema: "notifications",
                table: "notices");
        }
    }
}
