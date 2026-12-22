using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Checkme.DAL.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class StoreMap : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "entrance_x",
                table: "stores",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "entrance_y",
                table: "stores",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "map_columns",
                table: "stores",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "map_rows",
                table: "stores",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "box_height",
                table: "store_sections",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "box_width",
                table: "store_sections",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "box_x",
                table: "store_sections",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "box_y",
                table: "store_sections",
                type: "INTEGER",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "entrance_x",
                table: "stores");

            migrationBuilder.DropColumn(
                name: "entrance_y",
                table: "stores");

            migrationBuilder.DropColumn(
                name: "map_columns",
                table: "stores");

            migrationBuilder.DropColumn(
                name: "map_rows",
                table: "stores");

            migrationBuilder.DropColumn(
                name: "box_height",
                table: "store_sections");

            migrationBuilder.DropColumn(
                name: "box_width",
                table: "store_sections");

            migrationBuilder.DropColumn(
                name: "box_x",
                table: "store_sections");

            migrationBuilder.DropColumn(
                name: "box_y",
                table: "store_sections");
        }
    }
}
