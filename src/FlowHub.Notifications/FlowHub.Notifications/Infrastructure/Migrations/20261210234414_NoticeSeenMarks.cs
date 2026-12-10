using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FlowHub.Notifications.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class NoticeSeenMarks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "seen_marks",
                schema: "notifications",
                columns: table => new
                {
                    Reader = table.Column<string>(type: "text", nullable: false),
                    UpTo = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_seen_marks", x => x.Reader);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "seen_marks",
                schema: "notifications");
        }
    }
}
