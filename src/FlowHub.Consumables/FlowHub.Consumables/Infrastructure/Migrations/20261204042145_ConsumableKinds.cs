using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FlowHub.Consumables.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ConsumableKinds : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_varieties_process_types_ProcessTypeId",
                schema: "consumables",
                table: "varieties");

            migrationBuilder.RenameColumn(
                name: "ProcessTypeId",
                schema: "consumables",
                table: "varieties",
                newName: "KindId");

            migrationBuilder.RenameIndex(
                name: "IX_varieties_ProcessTypeId",
                schema: "consumables",
                table: "varieties",
                newName: "IX_varieties_KindId");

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

            // 今の品種は、すべてピーラーにする。ピーラーの加工の種類は「ピール」とし、キャリアの種類と個数は、
            // 品種のある加工の種類のうち ID の一番小さいもの（品種がなければ、加工の種類の ID の一番小さいもの）から写す。
            migrationBuilder.Sql("""
                INSERT INTO consumables.process_types ("Id", "CarrierType", "CarrierCapacity")
                SELECT 'ピール', '', 0 WHERE EXISTS (SELECT 1 FROM consumables.process_types)
                ON CONFLICT DO NOTHING;
                INSERT INTO consumables.kind_settings ("KindId", "ProcessTypeId", "PlateTypeId", "CarrierType", "CarrierCapacity")
                SELECT 'peeler', 'ピール', NULL, p."CarrierType", p."CarrierCapacity"
                FROM consumables.process_types p
                WHERE p."CarrierCapacity" > 0
                ORDER BY EXISTS (SELECT 1 FROM consumables.varieties v WHERE v."KindId" = p."Id") DESC, p."Id"
                LIMIT 1;
                UPDATE consumables.varieties SET "KindId" = 'peeler';
                """);

            migrationBuilder.DropColumn(
                name: "CarrierCapacity",
                schema: "consumables",
                table: "process_types");

            migrationBuilder.DropColumn(
                name: "CarrierType",
                schema: "consumables",
                table: "process_types");

            migrationBuilder.AddForeignKey(
                name: "FK_varieties_kind_settings_KindId",
                schema: "consumables",
                table: "varieties",
                column: "KindId",
                principalSchema: "consumables",
                principalTable: "kind_settings",
                principalColumn: "KindId",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_varieties_kind_settings_KindId",
                schema: "consumables",
                table: "varieties");

            migrationBuilder.AddColumn<int>(
                name: "CarrierCapacity",
                schema: "consumables",
                table: "process_types",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "CarrierType",
                schema: "consumables",
                table: "process_types",
                type: "character varying(100)",
                maxLength: 100,
                nullable: false,
                defaultValue: "");

            migrationBuilder.RenameColumn(
                name: "KindId",
                schema: "consumables",
                table: "varieties",
                newName: "ProcessTypeId");

            migrationBuilder.RenameIndex(
                name: "IX_varieties_KindId",
                schema: "consumables",
                table: "varieties",
                newName: "IX_varieties_ProcessTypeId");

            // 消耗品の種類の設定のキャリアを、その加工の種類に戻し、品種をその加工の種類に戻す。
            migrationBuilder.Sql("""
                UPDATE consumables.process_types p SET "CarrierType" = k."CarrierType", "CarrierCapacity" = k."CarrierCapacity"
                FROM consumables.kind_settings k WHERE k."ProcessTypeId" = p."Id" AND k."CarrierType" IS NOT NULL;
                UPDATE consumables.varieties v SET "ProcessTypeId" = k."ProcessTypeId"
                FROM consumables.kind_settings k WHERE k."KindId" = v."ProcessTypeId";
                """);

            migrationBuilder.DropTable(
                name: "kind_settings",
                schema: "consumables");

            migrationBuilder.DropTable(
                name: "plate_types",
                schema: "consumables");

            migrationBuilder.AddForeignKey(
                name: "FK_varieties_process_types_ProcessTypeId",
                schema: "consumables",
                table: "varieties",
                column: "ProcessTypeId",
                principalSchema: "consumables",
                principalTable: "process_types",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }
    }
}
