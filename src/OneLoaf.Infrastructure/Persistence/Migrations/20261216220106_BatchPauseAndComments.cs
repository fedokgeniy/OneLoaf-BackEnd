using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OneLoaf.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Pause of a batch (<c>batches.paused_at</c> and the routines that leave a paused batch alone) and the notes of the
    /// baker in the plan (table <c>batch_comments</c>). SQL: Sql/BatchPauseAndComments/*.sql.
    /// </summary>
    public partial class BatchPauseAndComments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "paused_at",
                table: "batches",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "batch_comments",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    batch_id = table.Column<Guid>(type: "uuid", nullable: false),
                    body = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_batch_comments", x => x.id);
                    table.CheckConstraint("ck_batch_comments_body_not_blank", "length(btrim(body)) > 0");
                    table.ForeignKey(
                        name: "fk_batch_comments_batches_batch_id",
                        column: x => x.batch_id,
                        principalTable: "batches",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                },
                comment: "E5. Notes of the baker in the plan of a batch, with the moment they were written.");

            migrationBuilder.AddCheckConstraint(
                name: "ck_batches_paused_in_progress",
                table: "batches",
                sql: "paused_at IS NULL OR status = 'in_progress'");

            migrationBuilder.CreateIndex(
                name: "ix_batch_comments_batch_id_created_at",
                table: "batch_comments",
                columns: new[] { "batch_id", "created_at" });

            migrationBuilder.SqlScripts("BatchPauseAndComments", "01_batch_pause.sql");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.SqlScripts("BatchPauseAndComments", "02_down_batch_pause.sql");

            migrationBuilder.DropTable(
                name: "batch_comments");

            migrationBuilder.DropCheckConstraint(
                name: "ck_batches_paused_in_progress",
                table: "batches");

            migrationBuilder.DropColumn(
                name: "paused_at",
                table: "batches");
        }
    }
}
