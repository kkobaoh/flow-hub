using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FlowHub.HostLink.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class InitialHostLink : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "hostlink");

            migrationBuilder.CreateTable(
                name: "commands",
                schema: "hostlink",
                columns: table => new
                {
                    CommandId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    WorkId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    WorkNumber = table.Column<long>(type: "bigint", nullable: false),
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
                    table.PrimaryKey("PK_commands", x => x.CommandId);
                });

            migrationBuilder.CreateTable(
                name: "report_counters",
                schema: "hostlink",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false),
                    LastSequence = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_report_counters", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "reports",
                schema: "hostlink",
                columns: table => new
                {
                    Sequence = table.Column<long>(type: "bigint", nullable: false),
                    At = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Kind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    CommandId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    WorkId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Code = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    Waiting = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    BeforeKind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    BeforeSerial = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    AfterKind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    AfterSerial = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    ReportedWorkId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Detail = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_reports", x => x.Sequence);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "commands",
                schema: "hostlink");

            migrationBuilder.DropTable(
                name: "report_counters",
                schema: "hostlink");

            migrationBuilder.DropTable(
                name: "reports",
                schema: "hostlink");
        }
    }
}
