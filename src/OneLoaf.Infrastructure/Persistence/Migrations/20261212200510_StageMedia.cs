using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OneLoaf.Infrastructure.Persistence.Migrations
{
    /// <summary>Photos and videos of a recipe stage: table <c>recipe_stage_media</c> (the files live in object storage).</summary>
    public partial class StageMedia : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "recipe_stage_media",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    recipe_stage_id = table.Column<Guid>(type: "uuid", nullable: false),
                    storage_key = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    content_type = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    caption = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_recipe_stage_media", x => x.id);
                    table.CheckConstraint("ck_recipe_stage_media_content_type", "content_type LIKE 'image/%' OR content_type LIKE 'video/%'");
                    table.ForeignKey(
                        name: "fk_recipe_stage_media_recipe_stages_recipe_stage_id",
                        column: x => x.recipe_stage_id,
                        principalTable: "recipe_stages",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                },
                comment: "E2. Photos and videos of a recipe stage; files live in object storage, the row keeps the key.");

            migrationBuilder.CreateIndex(
                name: "ix_recipe_stage_media_recipe_stage_id",
                table: "recipe_stage_media",
                column: "recipe_stage_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "recipe_stage_media");
        }
    }
}
