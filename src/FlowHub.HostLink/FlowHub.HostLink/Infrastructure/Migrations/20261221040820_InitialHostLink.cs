using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace FlowHub.HostLink.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class InitialHostLink : Migration
    {
        private static readonly string[] DeviceAndLoadedAt = ["SerialNumber", "LoadedAtUtcTicks"];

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
                    TransportId = table.Column<long>(type: "bigint", nullable: true),
                    AnswerWaiting = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Progress = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Waiting = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Ended = table.Column<bool>(type: "boolean", nullable: false),
                    ProgressAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    AcceptedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_commands", x => x.CommandId);
                });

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
                    ProgressAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    AcceptedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_container_commands", x => x.CommandId);
                });

            migrationBuilder.CreateTable(
                name: "designations",
                schema: "hostlink",
                columns: table => new
                {
                    CommandId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    WorkId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Recipe = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Size = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Priority = table.Column<int>(type: "integer", nullable: true),
                    Answered = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Status = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    ReceivedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    StatusAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_designations", x => x.CommandId);
                });

            migrationBuilder.CreateTable(
                name: "heard_equipment",
                schema: "hostlink",
                columns: table => new
                {
                    Kind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    SerialNumber = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    AcceptingSince = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    HeardSignals = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_heard_equipment", x => new { x.Kind, x.SerialNumber });
                });

            migrationBuilder.CreateTable(
                name: "pickup_waits",
                schema: "hostlink",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    SerialNumber = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    FinishedAtUtcTicks = table.Column<long>(type: "bigint", nullable: false),
                    LoadedAtUtcTicks = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_pickup_waits", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "process_runs",
                schema: "hostlink",
                columns: table => new
                {
                    SerialNumber = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Position = table.Column<int>(type: "integer", nullable: false),
                    StartedAtUtcTicks = table.Column<long>(type: "bigint", nullable: false),
                    FinishedAtUtcTicks = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_process_runs", x => new { x.SerialNumber, x.Position });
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
                    Detail = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    Recipe = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Step = table.Column<int>(type: "integer", nullable: true),
                    TransportId = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_reports", x => x.Sequence);
                });

            migrationBuilder.CreateTable(
                name: "signaled_works",
                schema: "hostlink",
                columns: table => new
                {
                    Kind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    SerialNumber = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    WorkId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Position = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_signaled_works", x => new { x.Kind, x.SerialNumber, x.WorkId });
                });

            migrationBuilder.CreateTable(
                name: "work_mode_marks",
                schema: "hostlink",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false),
                    Code = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_work_mode_marks", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_pickup_waits_LoadedAtUtcTicks",
                schema: "hostlink",
                table: "pickup_waits",
                column: "LoadedAtUtcTicks");

            migrationBuilder.CreateIndex(
                name: "IX_pickup_waits_SerialNumber_LoadedAtUtcTicks",
                schema: "hostlink",
                table: "pickup_waits",
                columns: DeviceAndLoadedAt);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "commands",
                schema: "hostlink");

            migrationBuilder.DropTable(
                name: "container_commands",
                schema: "hostlink");

            migrationBuilder.DropTable(
                name: "designations",
                schema: "hostlink");

            migrationBuilder.DropTable(
                name: "heard_equipment",
                schema: "hostlink");

            migrationBuilder.DropTable(
                name: "pickup_waits",
                schema: "hostlink");

            migrationBuilder.DropTable(
                name: "process_runs",
                schema: "hostlink");

            migrationBuilder.DropTable(
                name: "report_counters",
                schema: "hostlink");

            migrationBuilder.DropTable(
                name: "reports",
                schema: "hostlink");

            migrationBuilder.DropTable(
                name: "signaled_works",
                schema: "hostlink");

            migrationBuilder.DropTable(
                name: "work_mode_marks",
                schema: "hostlink");
        }
    }
}
