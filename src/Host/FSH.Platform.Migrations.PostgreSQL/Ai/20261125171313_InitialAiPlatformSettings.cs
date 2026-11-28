using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FSH.Platform.Migrations.PostgreSQL.Ai
{
    /// <inheritdoc />
    public partial class InitialAiPlatformSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "ai_platform");

            migrationBuilder.CreateTable(
                name: "AiPlatformSettings",
                schema: "ai_platform",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    Value = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AiPlatformSettings", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AiPlatformSettings_Key",
                schema: "ai_platform",
                table: "AiPlatformSettings",
                column: "Key",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AiPlatformSettings",
                schema: "ai_platform");
        }
    }
}
