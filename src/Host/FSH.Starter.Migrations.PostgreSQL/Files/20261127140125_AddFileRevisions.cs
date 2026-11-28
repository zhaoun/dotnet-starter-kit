using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FSH.Starter.Migrations.PostgreSQL.Files
{
    /// <inheritdoc />
    public partial class AddFileRevisions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "CurrentRevisionId",
                schema: "files",
                table: "FileAssets",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "CurrentVersionNumber",
                schema: "files",
                table: "FileAssets",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "FileRevisions",
                schema: "files",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<string>(type: "text", nullable: false),
                    FileAssetId = table.Column<Guid>(type: "uuid", nullable: false),
                    VersionNumber = table.Column<int>(type: "integer", nullable: true),
                    OriginalFileName = table.Column<string>(type: "character varying(260)", maxLength: 260, nullable: false),
                    ContentType = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    SizeBytes = table.Column<long>(type: "bigint", nullable: false),
                    StorageKey = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    StagingStorageKey = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    ScanStatus = table.Column<int>(type: "integer", nullable: false),
                    Source = table.Column<int>(type: "integer", nullable: false),
                    RestoredFromRevisionId = table.Column<Guid>(type: "uuid", nullable: true),
                    Note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    CreatedByUserId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UploadDeadline = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ReservedBytes = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FileRevisions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_FileRevisions_FileAssets_FileAssetId",
                        column: x => x.FileAssetId,
                        principalSchema: "files",
                        principalTable: "FileAssets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FileRevisions_FileRevisions_RestoredFromRevisionId",
                        column: x => x.RestoredFromRevisionId,
                        principalSchema: "files",
                        principalTable: "FileRevisions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.CheckConstraint(
                        name: "CK_FileRevision_VersionNumber",
                        sql: "\"VersionNumber\" IS NULL OR \"VersionNumber\" > 0");
                    table.CheckConstraint(
                        name: "CK_FileRevision_SizeBytes",
                        sql: "\"SizeBytes\" > 0");
                    table.CheckConstraint(
                        name: "CK_FileRevision_ReservedBytes",
                        sql: "\"ReservedBytes\" >= 0");
                });

            migrationBuilder.CreateIndex(
                name: "IX_FileRevision_AssetHistory",
                schema: "files",
                table: "FileRevisions",
                columns: new[] { "FileAssetId", "CreatedAtUtc" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "IX_FileRevision_TenantStagingKey",
                schema: "files",
                table: "FileRevisions",
                columns: new[] { "TenantId", "StagingStorageKey" });

            migrationBuilder.CreateIndex(
                name: "IX_FileRevision_TenantStorageKey",
                schema: "files",
                table: "FileRevisions",
                columns: new[] { "TenantId", "StorageKey" });

            migrationBuilder.CreateIndex(
                name: "UX_FileRevision_AssetVersion",
                schema: "files",
                table: "FileRevisions",
                columns: new[] { "FileAssetId", "VersionNumber" },
                unique: true,
                filter: "\"VersionNumber\" IS NOT NULL");

            migrationBuilder.Sql(
                """
                INSERT INTO "files"."FileRevisions"
                    ("Id", "TenantId", "FileAssetId", "VersionNumber", "OriginalFileName", "ContentType",
                     "SizeBytes", "StorageKey", "StagingStorageKey", "Status", "ScanStatus", "Source",
                     "RestoredFromRevisionId", "Note", "CreatedByUserId", "CreatedAtUtc", "UploadDeadline", "ReservedBytes")
                SELECT gen_random_uuid(), "TenantId", "Id",
                       CASE WHEN "Status" = 0 THEN NULL ELSE 1 END,
                       "OriginalFileName", "ContentType", "SizeBytes",
                       CASE WHEN "Status" = 0 THEN NULL ELSE "StorageKey" END,
                       CASE WHEN "Status" = 0 THEN "StorageKey" ELSE NULL END,
                       "Status", "ScanStatus", 0, NULL, NULL, "CreatedByUserId", "CreatedAtUtc", "UploadDeadline", 0
                FROM "files"."FileAssets";
                """);

            migrationBuilder.Sql(
                """
                UPDATE "files"."FileAssets" AS asset
                SET "CurrentRevisionId" = revision."Id",
                    "CurrentVersionNumber" = 1
                FROM "files"."FileRevisions" AS revision
                WHERE revision."FileAssetId" = asset."Id"
                  AND revision."VersionNumber" = 1;
                """);

            migrationBuilder.CreateIndex(
                name: "IX_FileAsset_CurrentRevisionId",
                schema: "files",
                table: "FileAssets",
                column: "CurrentRevisionId");

            migrationBuilder.AddForeignKey(
                name: "FK_FileAssets_FileRevisions_CurrentRevisionId",
                schema: "files",
                table: "FileAssets",
                column: "CurrentRevisionId",
                principalSchema: "files",
                principalTable: "FileRevisions",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_FileAssets_FileRevisions_CurrentRevisionId",
                schema: "files",
                table: "FileAssets");

            migrationBuilder.DropIndex(
                name: "IX_FileAsset_CurrentRevisionId",
                schema: "files",
                table: "FileAssets");

            migrationBuilder.DropTable(
                name: "FileRevisions",
                schema: "files");

            migrationBuilder.DropColumn(
                name: "CurrentRevisionId",
                schema: "files",
                table: "FileAssets");

            migrationBuilder.DropColumn(
                name: "CurrentVersionNumber",
                schema: "files",
                table: "FileAssets");
        }
    }
}
