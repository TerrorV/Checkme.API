using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Checkme.Accounts.Migrations
{
    /// <inheritdoc />
    public partial class Limits : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "free_photos",
                columns: table => new
                {
                    person = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    month = table.Column<int>(type: "INTEGER", nullable: false),
                    party_id = table.Column<Guid>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_free_photos", x => new { x.person, x.month });
                });

            migrationBuilder.CreateTable(
                name: "new_parties",
                columns: table => new
                {
                    party_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    person = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    made_at = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_new_parties", x => x.party_id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_new_parties_person_made_at",
                table: "new_parties",
                columns: new[] { "person", "made_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "free_photos");

            migrationBuilder.DropTable(
                name: "new_parties");
        }
    }
}
