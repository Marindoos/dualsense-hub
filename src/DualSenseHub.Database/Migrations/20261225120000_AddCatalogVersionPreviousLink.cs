using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DualSenseHub.Database.Migrations
{
    /// <inheritdoc />
    public partial class AddCatalogVersionPreviousLink : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // SQLite's ALTER TABLE ADD COLUMN REFERENCES works on the bundled SQLite (3.54), but it cannot be
            // retried after a crash: a second ALTER fails with "duplicate column name". EF's AddForeignKey also
            // triggers a table rebuild split across several implicit transactions, so a partially applied
            // migration could not be repaired by restarting DatabaseInitializer.
            // A single explicit, idempotent rebuild keeps all DDL and data changes in one transaction and can be
            // safely re-run if the migration history row was not written before a crash.
            migrationBuilder.Sql(
                """
                PRAGMA foreign_keys = 0;

                BEGIN IMMEDIATE;

                DROP TABLE IF EXISTS "ef_temp_CatalogVersions";

                CREATE TABLE "ef_temp_CatalogVersions" (
                    "Id" INTEGER NOT NULL CONSTRAINT "PK_CatalogVersions" PRIMARY KEY AUTOINCREMENT,
                    "DatabaseVersion" TEXT NOT NULL,
                    "SchemaVersion" INTEGER NOT NULL,
                    "UpdatedAt" TEXT NOT NULL,
                    "ImportedAt" TEXT NOT NULL,
                    "ContentHash" TEXT NOT NULL,
                    "PayloadJson" TEXT NOT NULL,
                    "IsCurrent" INTEGER NOT NULL,
                    "PreviousVersionId" INTEGER NULL,
                    CONSTRAINT "FK_CatalogVersions_CatalogVersions_PreviousVersionId"
                        FOREIGN KEY ("PreviousVersionId") REFERENCES "CatalogVersions" ("Id") ON DELETE RESTRICT
                );

                INSERT INTO "ef_temp_CatalogVersions" (
                    "Id",
                    "DatabaseVersion",
                    "SchemaVersion",
                    "UpdatedAt",
                    "ImportedAt",
                    "ContentHash",
                    "PayloadJson",
                    "IsCurrent",
                    "PreviousVersionId")
                SELECT
                    "Id",
                    "DatabaseVersion",
                    "SchemaVersion",
                    "UpdatedAt",
                    "ImportedAt",
                    "ContentHash",
                    "PayloadJson",
                    "IsCurrent",
                    (
                        SELECT previous."Id"
                        FROM "CatalogVersions" AS previous
                        WHERE previous."Id" < "CatalogVersions"."Id"
                        ORDER BY previous."Id" DESC
                        LIMIT 1
                    )
                FROM "CatalogVersions";

                DROP TABLE "CatalogVersions";

                ALTER TABLE "ef_temp_CatalogVersions" RENAME TO "CatalogVersions";

                CREATE UNIQUE INDEX IF NOT EXISTS "IX_CatalogVersions_DatabaseVersion"
                    ON "CatalogVersions" ("DatabaseVersion");

                CREATE INDEX IF NOT EXISTS "IX_CatalogVersions_IsCurrent"
                    ON "CatalogVersions" ("IsCurrent");

                CREATE INDEX IF NOT EXISTS "IX_CatalogVersions_PreviousVersionId"
                    ON "CatalogVersions" ("PreviousVersionId");

                COMMIT;

                PRAGMA foreign_keys = 1;
                """,
                suppressTransaction: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_CatalogVersions_CatalogVersions_PreviousVersionId",
                table: "CatalogVersions");

            migrationBuilder.DropIndex(
                name: "IX_CatalogVersions_PreviousVersionId",
                table: "CatalogVersions");

            migrationBuilder.DropColumn(
                name: "PreviousVersionId",
                table: "CatalogVersions");
        }
    }
}
