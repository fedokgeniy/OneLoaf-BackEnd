using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OneLoaf.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// A paused batch refuses stage actions inside the database, and the time a stage stood paused
    /// (<c>batch_stages.paused_seconds</c>) is kept apart from its duration. SQL: Sql/BatchPauseAccounting/*.sql.
    /// </summary>
    public partial class BatchPauseAccounting : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "paused_seconds",
                table: "batch_stages",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddCheckConstraint(
                name: "ck_batch_stages_paused_seconds",
                table: "batch_stages",
                sql: "paused_seconds >= 0");

            migrationBuilder.SqlScripts("BatchPauseAccounting", "01_pause_accounting.sql");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.SqlScripts("BatchPauseAccounting", "02_down_pause_accounting.sql");

            migrationBuilder.DropCheckConstraint(
                name: "ck_batch_stages_paused_seconds",
                table: "batch_stages");

            migrationBuilder.DropColumn(
                name: "paused_seconds",
                table: "batch_stages");
        }
    }
}
