using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OneLoaf.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// The current price, the data quality checks and the stock movements of a batch use the date in the time zone
    /// of the kitchen. SQL: Sql/KitchenLocalDate/*.sql.
    /// </summary>
    public partial class KitchenLocalDate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.SqlScripts("KitchenLocalDate", "01_kitchen_local_date.sql");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.SqlScripts("KitchenLocalDate", "02_down_kitchen_local_date.sql");
        }
    }
}
