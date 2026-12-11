using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OneLoaf.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Ovens and dough mixers of a kitchen as separate rows, the time an oven needs to heat up, one batch stage per oven
    /// or mixer load and one equipment queue for all active batches of a kitchen. SQL: Sql/EquipmentQueue/*.sql.
    /// </summary>
    public partial class EquipmentQueue : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_reminders_kind",
                table: "reminders");

            migrationBuilder.AddColumn<decimal>(
                name: "dough_weight_g",
                table: "batch_stages",
                type: "numeric(10,1)",
                precision: 10,
                scale: 1,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "equipment_id",
                table: "batch_stages",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "load_count",
                table: "batch_stages",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "load_no",
                table: "batch_stages",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "loaves",
                table: "batch_stages",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "preheat_start_at",
                table: "batch_stages",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "step_no",
                table: "batch_stages",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "kitchen_equipment",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    owner_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    sort_order = table.Column<int>(type: "integer", nullable: false),
                    capacity_loaves = table.Column<int>(type: "integer", nullable: true),
                    power_kw = table.Column<decimal>(type: "numeric(6,2)", precision: 6, scale: 2, nullable: true),
                    preheat_minutes = table.Column<int>(type: "integer", nullable: true),
                    bowl_capacity_kg = table.Column<decimal>(type: "numeric(6,2)", precision: 6, scale: 2, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_kitchen_equipment", x => x.id);
                    table.CheckConstraint("ck_kitchen_equipment_bowl_capacity_kg", "bowl_capacity_kg > 0");
                    table.CheckConstraint("ck_kitchen_equipment_capacity_loaves", "capacity_loaves > 0");
                    table.CheckConstraint("ck_kitchen_equipment_kind", "kind IN ('oven', 'mixer')");
                    table.CheckConstraint("ck_kitchen_equipment_mixer", "kind <> 'mixer' OR (bowl_capacity_kg IS NOT NULL AND capacity_loaves IS NULL AND power_kw IS NULL AND preheat_minutes IS NULL)");
                    table.CheckConstraint("ck_kitchen_equipment_oven", "kind <> 'oven' OR bowl_capacity_kg IS NULL");
                    table.CheckConstraint("ck_kitchen_equipment_power_kw", "power_kw > 0");
                    table.CheckConstraint("ck_kitchen_equipment_preheat_minutes", "preheat_minutes BETWEEN 0 AND 600");
                    table.ForeignKey(
                        name: "fk_kitchen_equipment_users_owner_id",
                        column: x => x.owner_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                },
                comment: "E3, US-13. Ovens and dough mixers of a kitchen; the plan of a batch queues its loads on them.");

            migrationBuilder.AddCheckConstraint(
                name: "ck_reminders_kind",
                table: "reminders",
                sql: "kind IN ('starter_feeding', 'before_kneading', 'stage_start', 'oven_preheat')");

            migrationBuilder.CreateIndex(
                name: "ix_batch_stages_equipment_id",
                table: "batch_stages",
                column: "equipment_id");

            migrationBuilder.AddCheckConstraint(
                name: "ck_batch_stages_load",
                table: "batch_stages",
                sql: "num_nonnulls(load_no, load_count) IN (0, 2) AND load_no BETWEEN 1 AND load_count");

            migrationBuilder.AddCheckConstraint(
                name: "ck_batch_stages_load_amount",
                table: "batch_stages",
                sql: "num_nonnulls(loaves, dough_weight_g) <= 1 AND loaves > 0 AND dough_weight_g > 0");

            migrationBuilder.CreateIndex(
                name: "ix_kitchen_equipment_owner_id_kind_sort_order",
                table: "kitchen_equipment",
                columns: new[] { "owner_id", "kind", "sort_order" });

            migrationBuilder.AddForeignKey(
                name: "fk_batch_stages_kitchen_equipment_equipment_id",
                table: "batch_stages",
                column: "equipment_id",
                principalTable: "kitchen_equipment",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.SqlScripts("EquipmentQueue", "01_move_equipment.sql");

            migrationBuilder.DropCheckConstraint(
                name: "ck_kitchen_settings_mixer_bowl_capacity_kg",
                table: "kitchen_settings");

            migrationBuilder.DropCheckConstraint(
                name: "ck_kitchen_settings_oven_capacity_loaves",
                table: "kitchen_settings");

            migrationBuilder.DropCheckConstraint(
                name: "ck_kitchen_settings_oven_power_kw",
                table: "kitchen_settings");

            migrationBuilder.DropColumn(
                name: "mixer_bowl_capacity_kg",
                table: "kitchen_settings");

            migrationBuilder.DropColumn(
                name: "oven_capacity_loaves",
                table: "kitchen_settings");

            migrationBuilder.DropColumn(
                name: "oven_power_kw",
                table: "kitchen_settings");

            migrationBuilder.AlterTable(
                name: "kitchen_settings",
                comment: "E3, US-47-49. Cost parameters, currency and time zone, one row per user.",
                oldComment: "E3, US-13, US-47-49. Equipment and cost parameters, one row per user.");

            migrationBuilder.SqlScripts("EquipmentQueue", "02_equipment_queue.sql");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterTable(
                name: "kitchen_settings",
                comment: "E3, US-13, US-47-49. Equipment and cost parameters, one row per user.",
                oldComment: "E3, US-47-49. Cost parameters, currency and time zone, one row per user.");

            migrationBuilder.AddColumn<decimal>(
                name: "mixer_bowl_capacity_kg",
                table: "kitchen_settings",
                type: "numeric(6,2)",
                precision: 6,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "oven_capacity_loaves",
                table: "kitchen_settings",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "oven_power_kw",
                table: "kitchen_settings",
                type: "numeric(6,2)",
                precision: 6,
                scale: 2,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_kitchen_settings_mixer_bowl_capacity_kg",
                table: "kitchen_settings",
                sql: "mixer_bowl_capacity_kg > 0");

            migrationBuilder.AddCheckConstraint(
                name: "ck_kitchen_settings_oven_capacity_loaves",
                table: "kitchen_settings",
                sql: "oven_capacity_loaves > 0");

            migrationBuilder.AddCheckConstraint(
                name: "ck_kitchen_settings_oven_power_kw",
                table: "kitchen_settings",
                sql: "oven_power_kw > 0");

            migrationBuilder.SqlScripts("EquipmentQueue", "03_down_equipment_queue.sql");

            migrationBuilder.DropForeignKey(
                name: "fk_batch_stages_kitchen_equipment_equipment_id",
                table: "batch_stages");

            migrationBuilder.DropTable(
                name: "kitchen_equipment");

            migrationBuilder.DropCheckConstraint(
                name: "ck_reminders_kind",
                table: "reminders");

            migrationBuilder.DropIndex(
                name: "ix_batch_stages_equipment_id",
                table: "batch_stages");

            migrationBuilder.DropCheckConstraint(
                name: "ck_batch_stages_load",
                table: "batch_stages");

            migrationBuilder.DropCheckConstraint(
                name: "ck_batch_stages_load_amount",
                table: "batch_stages");

            migrationBuilder.DropColumn(
                name: "dough_weight_g",
                table: "batch_stages");

            migrationBuilder.DropColumn(
                name: "equipment_id",
                table: "batch_stages");

            migrationBuilder.DropColumn(
                name: "load_count",
                table: "batch_stages");

            migrationBuilder.DropColumn(
                name: "load_no",
                table: "batch_stages");

            migrationBuilder.DropColumn(
                name: "loaves",
                table: "batch_stages");

            migrationBuilder.DropColumn(
                name: "preheat_start_at",
                table: "batch_stages");

            migrationBuilder.DropColumn(
                name: "step_no",
                table: "batch_stages");

            migrationBuilder.AddCheckConstraint(
                name: "ck_reminders_kind",
                table: "reminders",
                sql: "kind IN ('starter_feeding', 'before_kneading', 'stage_start')");
        }
    }
}
