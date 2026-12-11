using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FlowHub.Works.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class WorkNumbers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "Number",
                schema: "works",
                table: "works",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.CreateTable(
                name: "work_numbers",
                schema: "works",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false),
                    Last = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_work_numbers", x => x.Id);
                });

            // もうあるワークに、入庫した順（同じなら ID の順）で 1 から番号を付け、最後に付けた番号を残す（重ならない番号の索引を作る前に）
            migrationBuilder.Sql(
                """
                UPDATE works.works AS w SET "Number" = n.rn
                FROM (SELECT "Id", row_number() OVER (ORDER BY "EnteredAtUtcTicks", "Id") AS rn FROM works.works) AS n
                WHERE w."Id" = n."Id";
                INSERT INTO works.work_numbers ("Id", "Last") SELECT 1, COALESCE(MAX("Number"), 0) FROM works.works;
                """);

            migrationBuilder.CreateIndex(
                name: "IX_works_Number",
                schema: "works",
                table: "works",
                column: "Number",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "work_numbers",
                schema: "works");

            migrationBuilder.DropIndex(
                name: "IX_works_Number",
                schema: "works",
                table: "works");

            migrationBuilder.DropColumn(
                name: "Number",
                schema: "works",
                table: "works");
        }
    }
}
