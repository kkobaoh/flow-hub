using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FlowHub.Consumables.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ReplenishmentWaitingSince : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "WaitingSince",
                schema: "consumables",
                table: "outstanding_replenishments",
                type: "timestamp with time zone",
                nullable: false,
                defaultValueSql: "now()"); // 今ある待ちは、待ちはじめた時刻がわからないので、当てた時刻（再起動の時刻）から数える
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "WaitingSince",
                schema: "consumables",
                table: "outstanding_replenishments");
        }
    }
}
