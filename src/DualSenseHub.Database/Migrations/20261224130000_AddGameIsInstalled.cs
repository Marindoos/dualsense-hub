using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DualSenseHub.Database.Migrations
{
    /// <inheritdoc />
    public partial class AddGameIsInstalled : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsInstalled",
                table: "Games",
                type: "INTEGER",
                nullable: false,
                defaultValue: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "IsInstalled",
                table: "Games");
        }
    }
}
