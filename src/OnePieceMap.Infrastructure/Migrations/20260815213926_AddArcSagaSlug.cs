using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OnePieceMap.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddArcSagaSlug : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Slug",
                table: "Sagas",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "Slug",
                table: "Arcs",
                type: "text",
                nullable: false,
                defaultValue: "");

            // Backfill before indexing: every existing row lands on the default '' above,
            // and a unique index over multiple identical empty strings cannot be created.
            // Derives the same slug shape the application validates for — lowercase,
            // non-alphanumerics collapsed to single hyphens, no edges. Mirrors
            // 20260808112439_AddIslandSlug.cs.
            migrationBuilder.Sql("""
                UPDATE "Sagas"
                SET "Slug" = trim(both '-' from regexp_replace(lower("Name"), '[^a-z0-9]+', '-', 'g'))
                WHERE "Slug" = '';
                """);

            migrationBuilder.Sql("""
                UPDATE "Arcs"
                SET "Slug" = trim(both '-' from regexp_replace(lower("Name"), '[^a-z0-9]+', '-', 'g'))
                WHERE "Slug" = '';
                """);

            migrationBuilder.CreateIndex(
                name: "IX_Sagas_Slug",
                table: "Sagas",
                column: "Slug",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Arcs_Slug",
                table: "Arcs",
                column: "Slug",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Sagas_Slug",
                table: "Sagas");

            migrationBuilder.DropIndex(
                name: "IX_Arcs_Slug",
                table: "Arcs");

            migrationBuilder.DropColumn(
                name: "Slug",
                table: "Sagas");

            migrationBuilder.DropColumn(
                name: "Slug",
                table: "Arcs");
        }
    }
}
