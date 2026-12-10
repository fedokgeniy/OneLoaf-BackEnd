using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OneLoaf.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Stages of a started batch follow the clock: start, end and the clock tick as database routines, and the index
    /// the tick uses. SQL: Sql/StageCountdown/*.sql.
    /// </summary>
    public partial class StageCountdown : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "ix_batch_stages_planned_end_max_at",
                table: "batch_stages",
                column: "planned_end_max_at",
                filter: "status = 'running'");

            migrationBuilder.SqlScripts("StageCountdown", "01_stage_countdown.sql");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.SqlScripts("StageCountdown", "02_down_stage_countdown.sql");

            migrationBuilder.DropIndex(
                name: "ix_batch_stages_planned_end_max_at",
                table: "batch_stages");
        }
    }
}
