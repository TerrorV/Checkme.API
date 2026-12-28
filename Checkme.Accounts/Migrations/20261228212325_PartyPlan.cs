using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Checkme.Accounts.Migrations
{
    /// <inheritdoc />
    public partial class PartyPlan : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "plan",
                table: "parties",
                type: "TEXT",
                maxLength: 16,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "plan",
                table: "parties");
        }
    }
}
