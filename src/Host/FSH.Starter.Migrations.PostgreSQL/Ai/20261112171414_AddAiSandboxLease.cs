using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FSH.Starter.Migrations.PostgreSQL.Ai
{
    /// <inheritdoc />
    public partial class AddAiSandboxLease : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AiSandboxInvocations",
                schema: "ai",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    LeaseId = table.Column<Guid>(type: "uuid", nullable: false),
                    ConversationId = table.Column<Guid>(type: "uuid", nullable: true),
                    ToolName = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Reason = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    StartedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    DurationMs = table.Column<long>(type: "bigint", nullable: false),
                    ArtifactBytes = table.Column<long>(type: "bigint", nullable: false),
                    Succeeded = table.Column<bool>(type: "boolean", nullable: false),
                    TenantId = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AiSandboxInvocations", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AiSandboxLeases",
                schema: "ai",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ConversationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Backend = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    SandboxId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    SandboxDomain = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    ProtectedEnvdToken = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true),
                    EnvdVersion = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ExpiresAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LastRenewedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastActivityAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    SuspendDueAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    SuspendedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ReleasedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    TenantId = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AiSandboxLeases", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AiSandboxInvocations_ConversationId",
                schema: "ai",
                table: "AiSandboxInvocations",
                column: "ConversationId");

            migrationBuilder.CreateIndex(
                name: "IX_AiSandboxInvocations_LeaseId",
                schema: "ai",
                table: "AiSandboxInvocations",
                column: "LeaseId");

            migrationBuilder.CreateIndex(
                name: "IX_AiSandboxInvocations_StartedAtUtc",
                schema: "ai",
                table: "AiSandboxInvocations",
                column: "StartedAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_AiSandboxLeases_ConversationId",
                schema: "ai",
                table: "AiSandboxLeases",
                columns: new[] { "ConversationId", "TenantId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AiSandboxLeases_Status_ExpiresAtUtc",
                schema: "ai",
                table: "AiSandboxLeases",
                columns: new[] { "Status", "ExpiresAtUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AiSandboxInvocations",
                schema: "ai");

            migrationBuilder.DropTable(
                name: "AiSandboxLeases",
                schema: "ai");
        }
    }
}
