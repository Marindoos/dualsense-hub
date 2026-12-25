using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DualSenseHub.Database.Migrations
{
    /// <inheritdoc />
    public partial class AddCatalogFreshnessWatermark : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "FreshnessWatermark",
                table: "CatalogVersions",
                type: "TEXT",
                nullable: true);

            migrationBuilder.Sql(
                """
                UPDATE "CatalogVersions"
                SET "FreshnessWatermark" = "UpdatedAt"
                WHERE "FreshnessWatermark" IS NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "FreshnessWatermark",
                table: "CatalogVersions");
        }
    }
}
