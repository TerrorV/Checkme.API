using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Checkme.DAL.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class SectionAisle : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "aisle",
                table: "store_sections",
                type: "INTEGER",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "aisle",
                table: "store_sections");
        }
    }
}
