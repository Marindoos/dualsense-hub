using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DualSenseHub.Database.Migrations
{
    /// <inheritdoc />
    public partial class AddCompatibilityCatalog : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CatalogVersions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    DatabaseVersion = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    SchemaVersion = table.Column<int>(type: "INTEGER", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    ImportedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    ContentHash = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    PayloadJson = table.Column<string>(type: "TEXT", nullable: false),
                    IsCurrent = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CatalogVersions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CompatibilityEntries",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    SteamAppId = table.Column<int>(type: "INTEGER", nullable: false),
                    GameName = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false),
                    Category = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    SupportStatus = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    TrustStatus = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    Limitations = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CompatibilityEntries", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CompatibilityFeatures",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    CompatibilityEntryId = table.Column<int>(type: "INTEGER", nullable: false),
                    Feature = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    Value = table.Column<bool>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CompatibilityFeatures", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CompatibilityFeatures_CompatibilityEntries_CompatibilityEntryId",
                        column: x => x.CompatibilityEntryId,
                        principalTable: "CompatibilityEntries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "Mods",
                columns: table => new
                {
                    Id = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    CompatibilityEntryId = table.Column<int>(type: "INTEGER", nullable: false),
                    SteamAppId = table.Column<int>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false),
                    Description = table.Column<string>(type: "TEXT", nullable: true),
                    Category = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    SourceUrl = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: false),
                    DownloadUrl = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: true),
                    Version = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    SupportedGameVersions = table.Column<string>(type: "TEXT", maxLength: 512, nullable: true),
                    Author = table.Column<string>(type: "TEXT", nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    TrustStatus = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    InstallInstructions = table.Column<string>(type: "TEXT", nullable: true),
                    UninstallInstructions = table.Column<string>(type: "TEXT", nullable: true),
                    Limitations = table.Column<string>(type: "TEXT", nullable: true),
                    KnownConflicts = table.Column<string>(type: "TEXT", nullable: true),
                    ExpectedSha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Mods", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Mods_CompatibilityEntries_CompatibilityEntryId",
                        column: x => x.CompatibilityEntryId,
                        principalTable: "CompatibilityEntries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SourceEvidence",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    CompatibilityEntryId = table.Column<int>(type: "INTEGER", nullable: false),
                    Source = table.Column<string>(type: "TEXT", maxLength: 512, nullable: false),
                    Url = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: true),
                    Identifier = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                    RetrievedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SourceEvidence", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SourceEvidence_CompatibilityEntries_CompatibilityEntryId",
                        column: x => x.CompatibilityEntryId,
                        principalTable: "CompatibilityEntries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ModFeatures",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ModId = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    Feature = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    Value = table.Column<bool>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ModFeatures", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ModFeatures_Mods_ModId",
                        column: x => x.ModId,
                        principalTable: "Mods",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ModVersions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ModId = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    Version = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    DownloadUrl = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: true),
                    SupportedGameVersions = table.Column<string>(type: "TEXT", maxLength: 512, nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    ExpectedSha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ModVersions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ModVersions_Mods_ModId",
                        column: x => x.ModId,
                        principalTable: "Mods",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CatalogVersions_DatabaseVersion",
                table: "CatalogVersions",
                column: "DatabaseVersion",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CatalogVersions_IsCurrent",
                table: "CatalogVersions",
                column: "IsCurrent");

            migrationBuilder.CreateIndex(
                name: "IX_CompatibilityEntries_SteamAppId",
                table: "CompatibilityEntries",
                column: "SteamAppId");

            migrationBuilder.CreateIndex(
                name: "IX_CompatibilityFeatures_CompatibilityEntryId_Feature",
                table: "CompatibilityFeatures",
                columns: new[] { "CompatibilityEntryId", "Feature" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ModFeatures_ModId_Feature",
                table: "ModFeatures",
                columns: new[] { "ModId", "Feature" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Mods_CompatibilityEntryId",
                table: "Mods",
                column: "CompatibilityEntryId");

            migrationBuilder.CreateIndex(
                name: "IX_Mods_SteamAppId",
                table: "Mods",
                column: "SteamAppId");

            migrationBuilder.CreateIndex(
                name: "IX_ModVersions_ModId_Version",
                table: "ModVersions",
                columns: new[] { "ModId", "Version" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SourceEvidence_CompatibilityEntryId",
                table: "SourceEvidence",
                column: "CompatibilityEntryId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "CatalogVersions");
            migrationBuilder.DropTable(name: "CompatibilityFeatures");
            migrationBuilder.DropTable(name: "ModFeatures");
            migrationBuilder.DropTable(name: "ModVersions");
            migrationBuilder.DropTable(name: "SourceEvidence");
            migrationBuilder.DropTable(name: "Mods");
            migrationBuilder.DropTable(name: "CompatibilityEntries");
        }
    }
}
