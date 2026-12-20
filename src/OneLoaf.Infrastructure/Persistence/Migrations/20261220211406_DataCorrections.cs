using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OneLoaf.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Corrections of the data layer: history records and feedings use the local date of the kitchen, a history record
    /// follows the ingredient scale of its batch, a feeding entered for an earlier time keeps the feeding reminder,
    /// deleting an account removes its equipment, skipping a stage is a procedure that can complete the batch, and the
    /// kneading figures of a batch apply its ingredient scale. SQL: Sql/DataCorrections/*.sql.
    /// </summary>
    public partial class DataCorrections : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.SqlScripts("DataCorrections", "01_corrections.sql");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.SqlScripts("DataCorrections", "02_down_corrections.sql");
        }
    }
}
