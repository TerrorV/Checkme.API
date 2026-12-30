using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Checkme.Accounts.Migrations
{
    /// <inheritdoc />
    public partial class ContentsDeleted : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "contents_deleted",
                table: "deleted_parties",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "contents_deleted",
                table: "deleted_parties");
        }
    }
}
