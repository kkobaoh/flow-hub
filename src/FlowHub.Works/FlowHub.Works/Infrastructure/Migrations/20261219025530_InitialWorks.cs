using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FlowHub.Works.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class InitialWorks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "works");

            migrationBuilder.CreateTable(
                name: "acceptance_signals",
                schema: "works",
                columns: table => new
                {
                    AcceptorKind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    SerialNumber = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    SinceUtcTicks = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_acceptance_signals", x => new { x.AcceptorKind, x.SerialNumber });
                });

            migrationBuilder.CreateTable(
                name: "device_work_settings",
                schema: "works",
                columns: table => new
                {
                    DeviceSerialNumber = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Input = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Output = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Capacity = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_device_work_settings", x => x.DeviceSerialNumber);
                });

            migrationBuilder.CreateTable(
                name: "frame_types",
                schema: "works",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_frame_types", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "loader_work_settings",
                schema: "works",
                columns: table => new
                {
                    LoaderSerialNumber = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Input = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Output = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Capacity = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_loader_work_settings", x => x.LoaderSerialNumber);
                });

            migrationBuilder.CreateTable(
                name: "recipes",
                schema: "works",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_recipes", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "temporary_numbers",
                schema: "works",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false),
                    Last = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_temporary_numbers", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "work_carriers",
                schema: "works",
                columns: table => new
                {
                    Form = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Carrier = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_work_carriers", x => x.Form);
                });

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

            migrationBuilder.CreateTable(
                name: "work_options",
                schema: "works",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false),
                    DesignationSource = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_work_options", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "work_sizes",
                schema: "works",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_work_sizes", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "works",
                schema: "works",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Number = table.Column<long>(type: "bigint", nullable: false),
                    Form = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    LocationKind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    LocationLoader = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    LocationDevice = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    DevicePhase = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    LocationTransport = table.Column<long>(type: "bigint", nullable: true),
                    LostReason = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    EntrySourceKind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    EntrySource = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    EnteredAtUtcTicks = table.Column<long>(type: "bigint", nullable: false),
                    WaitingSinceUtcTicks = table.Column<long>(type: "bigint", nullable: false),
                    RecipeId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Size = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    PriorityRank = table.Column<int>(type: "integer", nullable: true),
                    CompletedSteps = table.Column<int>(type: "integer", nullable: false),
                    Origin = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_works", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "recipe_step_devices",
                schema: "works",
                columns: table => new
                {
                    RecipeId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Step = table.Column<int>(type: "integer", nullable: false),
                    Position = table.Column<int>(type: "integer", nullable: false),
                    DeviceSerialNumber = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    DeviceData = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_recipe_step_devices", x => new { x.RecipeId, x.Step, x.Position });
                    table.ForeignKey(
                        name: "FK_recipe_step_devices_recipes_RecipeId",
                        column: x => x.RecipeId,
                        principalSchema: "works",
                        principalTable: "recipes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "work_previous_ids",
                schema: "works",
                columns: table => new
                {
                    WorkId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Position = table.Column<int>(type: "integer", nullable: false),
                    PreviousId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_work_previous_ids", x => new { x.WorkId, x.Position });
                    table.ForeignKey(
                        name: "FK_work_previous_ids_works_WorkId",
                        column: x => x.WorkId,
                        principalSchema: "works",
                        principalTable: "works",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "work_recipe_steps",
                schema: "works",
                columns: table => new
                {
                    WorkId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Step = table.Column<int>(type: "integer", nullable: false),
                    Position = table.Column<int>(type: "integer", nullable: false),
                    DeviceSerialNumber = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    DeviceData = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_work_recipe_steps", x => new { x.WorkId, x.Step, x.Position });
                    table.ForeignKey(
                        name: "FK_work_recipe_steps_works_WorkId",
                        column: x => x.WorkId,
                        principalSchema: "works",
                        principalTable: "works",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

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
                name: "acceptance_signals",
                schema: "works");

            migrationBuilder.DropTable(
                name: "device_work_settings",
                schema: "works");

            migrationBuilder.DropTable(
                name: "frame_types",
                schema: "works");

            migrationBuilder.DropTable(
                name: "loader_work_settings",
                schema: "works");

            migrationBuilder.DropTable(
                name: "recipe_step_devices",
                schema: "works");

            migrationBuilder.DropTable(
                name: "temporary_numbers",
                schema: "works");

            migrationBuilder.DropTable(
                name: "work_carriers",
                schema: "works");

            migrationBuilder.DropTable(
                name: "work_numbers",
                schema: "works");

            migrationBuilder.DropTable(
                name: "work_options",
                schema: "works");

            migrationBuilder.DropTable(
                name: "work_previous_ids",
                schema: "works");

            migrationBuilder.DropTable(
                name: "work_recipe_steps",
                schema: "works");

            migrationBuilder.DropTable(
                name: "work_sizes",
                schema: "works");

            migrationBuilder.DropTable(
                name: "recipes",
                schema: "works");

            migrationBuilder.DropTable(
                name: "works",
                schema: "works");
        }
    }
}
