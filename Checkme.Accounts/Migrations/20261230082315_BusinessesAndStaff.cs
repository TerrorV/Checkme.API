using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Checkme.Accounts.Migrations
{
    /// <inheritdoc />
    public partial class BusinessesAndStaff : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // What there was before: households, and invitations for members. The defaults stay on the columns, so that a
            // gateway of the version before can still add rows.
            migrationBuilder.AddColumn<string>(
                name: "kind",
                table: "parties",
                type: "TEXT",
                maxLength: 16,
                nullable: false,
                defaultValue: "Household");

            migrationBuilder.AddColumn<string>(
                name: "role",
                table: "invitations",
                type: "TEXT",
                maxLength: 16,
                nullable: false,
                defaultValue: "Member");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "kind",
                table: "parties");

            migrationBuilder.DropColumn(
                name: "role",
                table: "invitations");
        }
    }
}
