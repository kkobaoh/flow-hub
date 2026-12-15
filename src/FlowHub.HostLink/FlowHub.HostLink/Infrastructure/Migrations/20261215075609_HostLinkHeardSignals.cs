using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FlowHub.HostLink.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class HostLinkHeardSignals : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "HeardSignals",
                schema: "hostlink",
                table: "heard_equipment",
                type: "character varying(40)",
                maxLength: 40,
                nullable: false,
                defaultValue: "");

            // 今ある行（知らせを受けたことのある相手）の、受けたことのある知らせの種類を、覚えている知らせから決める：
            // 「受け入れできる」だけを覚えていれば acceptance、知らせてきたワークだけを覚えていれば work。
            // 両方を覚えているときと、どちらも覚えていない（決められない）ときは、both（今までどおり、どちらの知らせも待つ）。
            migrationBuilder.Sql(
                """
                UPDATE hostlink.heard_equipment AS e
                SET "HeardSignals" = CASE
                    WHEN e."AcceptingSince" IS NOT NULL AND NOT EXISTS (
                        SELECT 1 FROM hostlink.signaled_works AS w WHERE w."Kind" = e."Kind" AND w."SerialNumber" = e."SerialNumber") THEN 'acceptance'
                    WHEN e."AcceptingSince" IS NULL AND EXISTS (
                        SELECT 1 FROM hostlink.signaled_works AS w WHERE w."Kind" = e."Kind" AND w."SerialNumber" = e."SerialNumber") THEN 'work'
                    ELSE 'both'
                END;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "HeardSignals",
                schema: "hostlink",
                table: "heard_equipment");
        }
    }
}
