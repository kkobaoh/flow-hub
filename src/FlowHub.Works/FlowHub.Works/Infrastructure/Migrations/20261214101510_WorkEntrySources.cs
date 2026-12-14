using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FlowHub.Works.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class WorkEntrySources : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameColumn(
                name: "EntryLoader",
                schema: "works",
                table: "works",
                newName: "EntrySource");

            // これまでのワークは、どれもローダーから入庫したもの（入庫のもとの種類は loader）
            migrationBuilder.AddColumn<string>(
                name: "EntrySourceKind",
                schema: "works",
                table: "works",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "loader");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "EntrySourceKind",
                schema: "works",
                table: "works");

            migrationBuilder.RenameColumn(
                name: "EntrySource",
                schema: "works",
                table: "works",
                newName: "EntryLoader");
        }
    }
}
