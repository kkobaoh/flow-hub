using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace FlowHub.Consumables.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class InitialConsumables : Migration
    {
        private static readonly string[] PlaceKey = ["DeviceSerialNumber", "Place"];
        private static readonly string[] ConsumableIdAndId = ["ConsumableId", "Id"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "consumables");

            migrationBuilder.CreateTable(
                name: "consumable_history",
                schema: "consumables",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ConsumableId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    AtUtcTicks = table.Column<long>(type: "bigint", nullable: false),
                    Kind = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Payload = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_consumable_history", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "consumables",
                schema: "consumables",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    VarietyId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Kind = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Condition = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Location = table.Column<string>(type: "text", nullable: false),
                    Check = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    ArrivalOrder = table.Column<long>(type: "bigint", nullable: true),
                    ArrivedAtUtcTicks = table.Column<long>(type: "bigint", nullable: true),
                    OriginStationSerialNumber = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    DiscardRequestedBy = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    ShipmentRequestedAtUtcTicks = table.Column<long>(type: "bigint", nullable: true),
                    DesignatedTo = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    ArrivedUnregistered = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_consumables", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "containers",
                schema: "consumables",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Kind = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Location = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Place = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    LoadedBy = table.Column<long>(type: "bigint", nullable: true),
                    LostReason = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    RegisteredAtUtcTicks = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_containers", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "devices",
                schema: "consumables",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    HasStockerSetting = table.Column<bool>(type: "boolean", nullable: false),
                    PlatePlaces = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_devices", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "discarded_consumables",
                schema: "consumables",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    VarietyId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Kind = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Condition = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    StationSerialNumber = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    AtUtcTicks = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_discarded_consumables", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "outstanding_replenishments",
                schema: "consumables",
                columns: table => new
                {
                    VarietyId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Count = table.Column<int>(type: "integer", nullable: false),
                    WaitingSince = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_outstanding_replenishments", x => x.VarietyId);
                });

            migrationBuilder.CreateTable(
                name: "plate_types",
                schema: "consumables",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Capacity = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_plate_types", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "process_types",
                schema: "consumables",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_process_types", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "settings",
                schema: "consumables",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false),
                    StationSelection = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    PlateCarrier = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_settings", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "stations",
                schema: "consumables",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_stations", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "device_slot_ranks",
                schema: "consumables",
                columns: table => new
                {
                    DeviceSerialNumber = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    StockerNumber = table.Column<int>(type: "integer", nullable: false),
                    SlotNumber = table.Column<int>(type: "integer", nullable: false),
                    Rank = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_device_slot_ranks", x => new { x.DeviceSerialNumber, x.StockerNumber, x.SlotNumber });
                    table.ForeignKey(
                        name: "FK_device_slot_ranks_devices_DeviceSerialNumber",
                        column: x => x.DeviceSerialNumber,
                        principalSchema: "consumables",
                        principalTable: "devices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "device_stockers",
                schema: "consumables",
                columns: table => new
                {
                    DeviceSerialNumber = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    StockerNumber = table.Column<int>(type: "integer", nullable: false),
                    SlotCount = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_device_stockers", x => new { x.DeviceSerialNumber, x.StockerNumber });
                    table.ForeignKey(
                        name: "FK_device_stockers_devices_DeviceSerialNumber",
                        column: x => x.DeviceSerialNumber,
                        principalSchema: "consumables",
                        principalTable: "devices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "placed_plates",
                schema: "consumables",
                columns: table => new
                {
                    DeviceSerialNumber = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Place = table.Column<int>(type: "integer", nullable: false),
                    PlateTypeId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_placed_plates", x => new { x.DeviceSerialNumber, x.Place });
                    table.ForeignKey(
                        name: "FK_placed_plates_devices_DeviceSerialNumber",
                        column: x => x.DeviceSerialNumber,
                        principalSchema: "consumables",
                        principalTable: "devices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "plate_needed_since",
                schema: "consumables",
                columns: table => new
                {
                    DeviceSerialNumber = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Place = table.Column<int>(type: "integer", nullable: false),
                    SinceUtcTicks = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_plate_needed_since", x => new { x.DeviceSerialNumber, x.Place });
                    table.ForeignKey(
                        name: "FK_plate_needed_since_devices_DeviceSerialNumber",
                        column: x => x.DeviceSerialNumber,
                        principalSchema: "consumables",
                        principalTable: "devices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "plate_place_settings",
                schema: "consumables",
                columns: table => new
                {
                    DeviceSerialNumber = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Place = table.Column<int>(type: "integer", nullable: false),
                    Priority = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_plate_place_settings", x => new { x.DeviceSerialNumber, x.Place });
                    table.ForeignKey(
                        name: "FK_plate_place_settings_devices_DeviceSerialNumber",
                        column: x => x.DeviceSerialNumber,
                        principalSchema: "consumables",
                        principalTable: "devices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "plate_places_to_check",
                schema: "consumables",
                columns: table => new
                {
                    DeviceSerialNumber = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Place = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_plate_places_to_check", x => new { x.DeviceSerialNumber, x.Place });
                    table.ForeignKey(
                        name: "FK_plate_places_to_check_devices_DeviceSerialNumber",
                        column: x => x.DeviceSerialNumber,
                        principalSchema: "consumables",
                        principalTable: "devices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "setup_errors",
                schema: "consumables",
                columns: table => new
                {
                    DeviceSerialNumber = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    VarietyId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_setup_errors", x => new { x.DeviceSerialNumber, x.VarietyId });
                    table.ForeignKey(
                        name: "FK_setup_errors_devices_DeviceSerialNumber",
                        column: x => x.DeviceSerialNumber,
                        principalSchema: "consumables",
                        principalTable: "devices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "kind_settings",
                schema: "consumables",
                columns: table => new
                {
                    KindId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    ProcessTypeId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    PlateTypeId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    CarrierType = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    CarrierCapacity = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_kind_settings", x => x.KindId);
                    table.ForeignKey(
                        name: "FK_kind_settings_plate_types_PlateTypeId",
                        column: x => x.PlateTypeId,
                        principalSchema: "consumables",
                        principalTable: "plate_types",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_kind_settings_process_types_ProcessTypeId",
                        column: x => x.ProcessTypeId,
                        principalSchema: "consumables",
                        principalTable: "process_types",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "empty_plates",
                schema: "consumables",
                columns: table => new
                {
                    StationSerialNumber = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    PlateTypeId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Count = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_empty_plates", x => new { x.StationSerialNumber, x.PlateTypeId });
                    table.ForeignKey(
                        name: "FK_empty_plates_plate_types_PlateTypeId",
                        column: x => x.PlateTypeId,
                        principalSchema: "consumables",
                        principalTable: "plate_types",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_empty_plates_stations_StationSerialNumber",
                        column: x => x.StationSerialNumber,
                        principalSchema: "consumables",
                        principalTable: "stations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "empty_plates_report_numbers",
                schema: "consumables",
                columns: table => new
                {
                    StationSerialNumber = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Last = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_empty_plates_report_numbers", x => x.StationSerialNumber);
                    table.ForeignKey(
                        name: "FK_empty_plates_report_numbers_stations_StationSerialNumber",
                        column: x => x.StationSerialNumber,
                        principalSchema: "consumables",
                        principalTable: "stations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "plate_requests",
                schema: "consumables",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false),
                    DeviceSerialNumber = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Place = table.Column<int>(type: "integer", nullable: false),
                    StationSerialNumber = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    PlateTypeId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Contents = table.Column<string>(type: "text", nullable: false),
                    Designated = table.Column<string>(type: "text", nullable: false),
                    RequestedAtUtcTicks = table.Column<long>(type: "bigint", nullable: false),
                    Stage = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Made = table.Column<string>(type: "text", nullable: false),
                    UnansweredNoticed = table.Column<bool>(type: "boolean", nullable: false),
                    Priority = table.Column<int>(type: "integer", nullable: true),
                    NeededByUtcTicks = table.Column<long>(type: "bigint", nullable: false),
                    TransportId = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_plate_requests", x => x.Id);
                    table.ForeignKey(
                        name: "FK_plate_requests_devices_DeviceSerialNumber",
                        column: x => x.DeviceSerialNumber,
                        principalSchema: "consumables",
                        principalTable: "devices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_plate_requests_stations_StationSerialNumber",
                        column: x => x.StationSerialNumber,
                        principalSchema: "consumables",
                        principalTable: "stations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "refused_stations",
                schema: "consumables",
                columns: table => new
                {
                    StationSerialNumber = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_refused_stations", x => x.StationSerialNumber);
                    table.ForeignKey(
                        name: "FK_refused_stations_stations_StationSerialNumber",
                        column: x => x.StationSerialNumber,
                        principalSchema: "consumables",
                        principalTable: "stations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "station_kinds",
                schema: "consumables",
                columns: table => new
                {
                    StationSerialNumber = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    KindId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_station_kinds", x => new { x.StationSerialNumber, x.KindId });
                    table.ForeignKey(
                        name: "FK_station_kinds_stations_StationSerialNumber",
                        column: x => x.StationSerialNumber,
                        principalSchema: "consumables",
                        principalTable: "stations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "plate_recoveries",
                schema: "consumables",
                columns: table => new
                {
                    DeviceSerialNumber = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Place = table.Column<int>(type: "integer", nullable: false),
                    DecidedAtUtcTicks = table.Column<long>(type: "bigint", nullable: false),
                    Reason = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_plate_recoveries", x => new { x.DeviceSerialNumber, x.Place });
                    table.ForeignKey(
                        name: "FK_plate_recoveries_placed_plates_DeviceSerialNumber_Place",
                        columns: x => new { x.DeviceSerialNumber, x.Place },
                        principalSchema: "consumables",
                        principalTable: "placed_plates",
                        principalColumns: PlaceKey,
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "varieties",
                schema: "consumables",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    KindId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_varieties", x => x.Id);
                    table.ForeignKey(
                        name: "FK_varieties_kind_settings_KindId",
                        column: x => x.KindId,
                        principalSchema: "consumables",
                        principalTable: "kind_settings",
                        principalColumn: "KindId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "expected_arrivals",
                schema: "consumables",
                columns: table => new
                {
                    ConsumableId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    VarietyId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_expected_arrivals", x => x.ConsumableId);
                    table.ForeignKey(
                        name: "FK_expected_arrivals_varieties_VarietyId",
                        column: x => x.VarietyId,
                        principalSchema: "consumables",
                        principalTable: "varieties",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "plate_place_counts",
                schema: "consumables",
                columns: table => new
                {
                    DeviceSerialNumber = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Place = table.Column<int>(type: "integer", nullable: false),
                    VarietyId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Count = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_plate_place_counts", x => new { x.DeviceSerialNumber, x.Place, x.VarietyId });
                    table.ForeignKey(
                        name: "FK_plate_place_counts_plate_place_settings_DeviceSerialNumber_~",
                        columns: x => new { x.DeviceSerialNumber, x.Place },
                        principalSchema: "consumables",
                        principalTable: "plate_place_settings",
                        principalColumns: PlaceKey,
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_plate_place_counts_varieties_VarietyId",
                        column: x => x.VarietyId,
                        principalSchema: "consumables",
                        principalTable: "varieties",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "stocker_settings",
                schema: "consumables",
                columns: table => new
                {
                    DeviceSerialNumber = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    VarietyId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Count = table.Column<int>(type: "integer", nullable: false),
                    Priority = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_stocker_settings", x => new { x.DeviceSerialNumber, x.VarietyId });
                    table.ForeignKey(
                        name: "FK_stocker_settings_devices_DeviceSerialNumber",
                        column: x => x.DeviceSerialNumber,
                        principalSchema: "consumables",
                        principalTable: "devices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_stocker_settings_varieties_VarietyId",
                        column: x => x.VarietyId,
                        principalSchema: "consumables",
                        principalTable: "varieties",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_consumable_history_AtUtcTicks",
                schema: "consumables",
                table: "consumable_history",
                column: "AtUtcTicks");

            migrationBuilder.CreateIndex(
                name: "IX_consumable_history_ConsumableId_Id",
                schema: "consumables",
                table: "consumable_history",
                columns: ConsumableIdAndId);

            migrationBuilder.CreateIndex(
                name: "IX_discarded_consumables_AtUtcTicks",
                schema: "consumables",
                table: "discarded_consumables",
                column: "AtUtcTicks");

            migrationBuilder.CreateIndex(
                name: "IX_empty_plates_PlateTypeId",
                schema: "consumables",
                table: "empty_plates",
                column: "PlateTypeId");

            migrationBuilder.CreateIndex(
                name: "IX_expected_arrivals_VarietyId",
                schema: "consumables",
                table: "expected_arrivals",
                column: "VarietyId");

            migrationBuilder.CreateIndex(
                name: "IX_kind_settings_PlateTypeId",
                schema: "consumables",
                table: "kind_settings",
                column: "PlateTypeId");

            migrationBuilder.CreateIndex(
                name: "IX_kind_settings_ProcessTypeId",
                schema: "consumables",
                table: "kind_settings",
                column: "ProcessTypeId");

            migrationBuilder.CreateIndex(
                name: "IX_plate_place_counts_VarietyId",
                schema: "consumables",
                table: "plate_place_counts",
                column: "VarietyId");

            migrationBuilder.CreateIndex(
                name: "IX_plate_requests_DeviceSerialNumber",
                schema: "consumables",
                table: "plate_requests",
                column: "DeviceSerialNumber");

            migrationBuilder.CreateIndex(
                name: "IX_plate_requests_StationSerialNumber",
                schema: "consumables",
                table: "plate_requests",
                column: "StationSerialNumber");

            migrationBuilder.CreateIndex(
                name: "IX_stocker_settings_VarietyId",
                schema: "consumables",
                table: "stocker_settings",
                column: "VarietyId");

            migrationBuilder.CreateIndex(
                name: "IX_varieties_KindId",
                schema: "consumables",
                table: "varieties",
                column: "KindId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "consumable_history",
                schema: "consumables");

            migrationBuilder.DropTable(
                name: "consumables",
                schema: "consumables");

            migrationBuilder.DropTable(
                name: "containers",
                schema: "consumables");

            migrationBuilder.DropTable(
                name: "device_slot_ranks",
                schema: "consumables");

            migrationBuilder.DropTable(
                name: "device_stockers",
                schema: "consumables");

            migrationBuilder.DropTable(
                name: "discarded_consumables",
                schema: "consumables");

            migrationBuilder.DropTable(
                name: "empty_plates",
                schema: "consumables");

            migrationBuilder.DropTable(
                name: "empty_plates_report_numbers",
                schema: "consumables");

            migrationBuilder.DropTable(
                name: "expected_arrivals",
                schema: "consumables");

            migrationBuilder.DropTable(
                name: "outstanding_replenishments",
                schema: "consumables");

            migrationBuilder.DropTable(
                name: "plate_needed_since",
                schema: "consumables");

            migrationBuilder.DropTable(
                name: "plate_place_counts",
                schema: "consumables");

            migrationBuilder.DropTable(
                name: "plate_places_to_check",
                schema: "consumables");

            migrationBuilder.DropTable(
                name: "plate_recoveries",
                schema: "consumables");

            migrationBuilder.DropTable(
                name: "plate_requests",
                schema: "consumables");

            migrationBuilder.DropTable(
                name: "refused_stations",
                schema: "consumables");

            migrationBuilder.DropTable(
                name: "settings",
                schema: "consumables");

            migrationBuilder.DropTable(
                name: "setup_errors",
                schema: "consumables");

            migrationBuilder.DropTable(
                name: "station_kinds",
                schema: "consumables");

            migrationBuilder.DropTable(
                name: "stocker_settings",
                schema: "consumables");

            migrationBuilder.DropTable(
                name: "plate_place_settings",
                schema: "consumables");

            migrationBuilder.DropTable(
                name: "placed_plates",
                schema: "consumables");

            migrationBuilder.DropTable(
                name: "stations",
                schema: "consumables");

            migrationBuilder.DropTable(
                name: "varieties",
                schema: "consumables");

            migrationBuilder.DropTable(
                name: "devices",
                schema: "consumables");

            migrationBuilder.DropTable(
                name: "kind_settings",
                schema: "consumables");

            migrationBuilder.DropTable(
                name: "plate_types",
                schema: "consumables");

            migrationBuilder.DropTable(
                name: "process_types",
                schema: "consumables");
        }
    }
}
