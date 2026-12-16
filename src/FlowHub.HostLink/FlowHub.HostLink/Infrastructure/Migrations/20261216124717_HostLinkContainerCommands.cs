using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FlowHub.HostLink.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class HostLinkContainerCommands : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "container_commands",
                schema: "hostlink",
                columns: table => new
                {
                    CommandId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    ContainerId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Kind = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    DestinationKind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    DestinationSerial = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    RequestedSourceKind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    RequestedSourceSerial = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Priority = table.Column<int>(type: "integer", nullable: true),
                    NeededBy = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    SourceKind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    SourceSerial = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    TransportId = table.Column<long>(type: "bigint", nullable: false),
                    AnswerWaiting = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Progress = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Waiting = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Ended = table.Column<bool>(type: "boolean", nullable: false),
                    AcceptedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_container_commands", x => x.CommandId);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "container_commands",
                schema: "hostlink");
        }
    }
}
