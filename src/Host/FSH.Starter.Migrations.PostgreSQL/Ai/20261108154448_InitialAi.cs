using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FSH.Starter.Migrations.PostgreSQL.Ai
{
    /// <inheritdoc />
    public partial class InitialAi : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "ai");

            migrationBuilder.CreateTable(
                name: "AiConversations",
                schema: "ai",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    SessionState = table.Column<byte[]>(type: "bytea", nullable: true),
                    SessionContinuationId = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    AgentFingerprint = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    ProviderEndpointHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedOnUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    TenantId = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AiConversations", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AiTokenUsages",
                schema: "ai",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    ConversationId = table.Column<Guid>(type: "uuid", nullable: true),
                    Model = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    InputTokens = table.Column<int>(type: "integer", nullable: false),
                    OutputTokens = table.Column<int>(type: "integer", nullable: false),
                    CachedReadTokens = table.Column<int>(type: "integer", nullable: false),
                    OccurredAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    TenantId = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AiTokenUsages", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AiMessages",
                schema: "ai",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ConversationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Role = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Content = table.Column<string>(type: "character varying(32768)", maxLength: 32768, nullable: false),
                    InputTokens = table.Column<int>(type: "integer", nullable: false),
                    OutputTokens = table.Column<int>(type: "integer", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    TenantId = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AiMessages", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AiMessages_AiConversations_ConversationId",
                        column: x => x.ConversationId,
                        principalSchema: "ai",
                        principalTable: "AiConversations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AiConversations_CreatedByUserId",
                schema: "ai",
                table: "AiConversations",
                column: "CreatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_AiConversations_IsDeleted",
                schema: "ai",
                table: "AiConversations",
                column: "IsDeleted");

            migrationBuilder.CreateIndex(
                name: "IX_AiConversations_Status",
                schema: "ai",
                table: "AiConversations",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_AiMessages_ConversationId",
                schema: "ai",
                table: "AiMessages",
                column: "ConversationId");

            migrationBuilder.CreateIndex(
                name: "IX_AiTokenUsages_ConversationId",
                schema: "ai",
                table: "AiTokenUsages",
                column: "ConversationId");

            migrationBuilder.CreateIndex(
                name: "IX_AiTokenUsages_Model_OccurredAtUtc",
                schema: "ai",
                table: "AiTokenUsages",
                columns: new[] { "Model", "OccurredAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_AiTokenUsages_UserId_OccurredAtUtc",
                schema: "ai",
                table: "AiTokenUsages",
                columns: new[] { "UserId", "OccurredAtUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AiMessages",
                schema: "ai");

            migrationBuilder.DropTable(
                name: "AiTokenUsages",
                schema: "ai");

            migrationBuilder.DropTable(
                name: "AiConversations",
                schema: "ai");
        }
    }
}
