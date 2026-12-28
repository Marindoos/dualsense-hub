using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DualSenseHub.Database.Migrations
{
    /// <inheritdoc />
    public partial class AddModInstallScenarios : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ModInstallScenarios",
                columns: table => new
                {
                    ModId = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    ModVersion = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    ScenarioId = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    ScenarioJson = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ModInstallScenarios", x => new { x.ModId, x.ModVersion });
                    table.ForeignKey(
                        name: "FK_ModInstallScenarios_Mods_ModId",
                        column: x => x.ModId,
                        principalTable: "Mods",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ModInstallScenarios_ScenarioId",
                table: "ModInstallScenarios",
                column: "ScenarioId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ModInstallScenarios");
        }
    }
}
