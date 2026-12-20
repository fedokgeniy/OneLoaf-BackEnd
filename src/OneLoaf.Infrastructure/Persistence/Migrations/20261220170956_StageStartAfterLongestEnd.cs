using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OneLoaf.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// A stage is planned to start when the previous stages have taken their longest time, the moment the service
    /// ends them by itself; the ready window still runs from the shortest to the longest time of all stages.
    /// SQL: Sql/StageStartAfterLongestEnd/*.sql.
    /// </summary>
    public partial class StageStartAfterLongestEnd : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.SqlScripts("StageStartAfterLongestEnd", "01_stage_start.sql");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.SqlScripts("StageStartAfterLongestEnd", "02_down_stage_start.sql");
        }
    }
}
