using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FSH.Starter.Migrations.PostgreSQL.Ai
{
    /// <inheritdoc />
    public partial class AddAiAgentSessionState : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Payload",
                schema: "ai",
                table: "AiMessages",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ToolCallId",
                schema: "ai",
                table: "AiMessages",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ToolName",
                schema: "ai",
                table: "AiMessages",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SessionPartitionKey",
                schema: "ai",
                table: "AiConversations",
                type: "character varying(512)",
                maxLength: 512,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_AiMessages_ConversationId_ToolCallId",
                schema: "ai",
                table: "AiMessages",
                columns: new[] { "ConversationId", "ToolCallId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_AiMessages_ConversationId_ToolCallId",
                schema: "ai",
                table: "AiMessages");

            migrationBuilder.DropColumn(
                name: "Payload",
                schema: "ai",
                table: "AiMessages");

            migrationBuilder.DropColumn(
                name: "ToolCallId",
                schema: "ai",
                table: "AiMessages");

            migrationBuilder.DropColumn(
                name: "ToolName",
                schema: "ai",
                table: "AiMessages");

            migrationBuilder.DropColumn(
                name: "SessionPartitionKey",
                schema: "ai",
                table: "AiConversations");
        }
    }
}
