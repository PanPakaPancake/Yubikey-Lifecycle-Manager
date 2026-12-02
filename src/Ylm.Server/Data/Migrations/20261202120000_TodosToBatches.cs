using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ylm.Server.Data.Migrations
{
    /// <summary>
    /// Die ToDo-Liste entfällt: Anfragen aus dem Ticketsystem und aus Erinnerungen sind jetzt Stapel (registration_batches.IsRequest).
    /// Jedes offene ToDo wird ein Stapel mit dieser einen Person; Stapel und Person behalten die ID des ToDos, damit
    /// Ticketsysteme mit der alten API (GET/DELETE /api/v1/todos/{id}) weiterarbeiten können. Erledigte und zurückgezogene
    /// ToDos stehen weiter im Audit-Log. API-Rechte todos.* und Webhook-Ereignisse todo.* werden auf die Nachfolger umgestellt.
    /// </summary>
    public partial class TodosToBatches : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsRequest",
                table: "registration_batches",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "TicketId",
                table: "registration_batches",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TicketUrl",
                table: "registration_batches",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Note",
                table: "registration_batches",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "DueDate",
                table: "registration_batches",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ApiKeyId",
                table: "registration_batches",
                type: "uuid",
                nullable: true);

            migrationBuilder.RenameColumn(
                name: "TodoId",
                table: "reminder_states",
                newName: "BatchId");

            // Offene ToDos → je ein Stapel mit einer Person. Profil: das des ToDos, sonst Standardprofil des Tenants, sonst das globale.
            migrationBuilder.Sql("""
                INSERT INTO registration_batches
                    ("Id", "TenantId", "Name", "Source", "DefaultProfileId", "Status", "CreatedAt", "CreatedById", "CreatedByName", "CompletedAt",
                     "IsRequest", "TicketId", "TicketUrl", "Note", "DueDate", "ApiKeyId")
                SELECT t."Id", t."TenantId",
                       CASE WHEN t."TicketId" IS NOT NULL THEN 'Ticket ' || t."TicketId" ELSE 'ToDo: ' || COALESCE(t."UserDisplayName", t."UserPrincipalName") END,
                       t."Source",
                       COALESCE(
                           (SELECT p."Id" FROM registration_profiles p WHERE p."Id" = t."ProfileId"),
                           (SELECT p."Id" FROM registration_profiles p
                             WHERE p."TenantId" = t."TenantId" OR p."TenantId" IS NULL
                             ORDER BY p."IsDefault" DESC, (p."TenantId" IS NULL), p."CreatedAt" LIMIT 1),
                           '00000000-0000-0000-0000-000000000000'),
                       0, t."CreatedAt", NULL, t."CreatedByName", NULL,
                       TRUE, t."TicketId", t."TicketUrl", t."Note", t."DueDate", t."ApiKeyId"
                FROM registration_todos t
                WHERE t."Status" = 0;
                """);

            migrationBuilder.Sql("""
                INSERT INTO registration_batch_items
                    ("Id", "BatchId", "Position", "EntraUserId", "UserPrincipalName", "UserDisplayName", "Department", "ProfileId", "Status")
                SELECT t."Id", t."Id", 0, t."EntraUserId", t."UserPrincipalName", t."UserDisplayName", t."Department",
                       (SELECT p."Id" FROM registration_profiles p WHERE p."Id" = t."ProfileId"), 0
                FROM registration_todos t
                WHERE t."Status" = 0;
                """);

            // Erinnerungen verweisen auf den neuen Stapel (gleiche ID); erledigte ToDos gibt es nicht mehr.
            migrationBuilder.Sql("""
                UPDATE reminder_states SET "BatchId" = NULL
                WHERE "BatchId" IS NOT NULL AND NOT EXISTS (SELECT 1 FROM registration_batches b WHERE b."Id" = reminder_states."BatchId");
                """);

            // API-Rechte und Webhook-Ereignisse umbenennen.
            migrationBuilder.Sql("""
                UPDATE api_keys SET "Scopes" = array_replace(array_replace("Scopes", 'todos.read', 'batches.read'), 'todos.write', 'batches.write')
                WHERE "Scopes" && ARRAY['todos.read', 'todos.write'];
                """);
            migrationBuilder.Sql("""
                UPDATE webhooks SET "Events" = array_replace(array_replace(array_replace("Events",
                    'todo.created', 'batch.request_created'), 'todo.completed', 'batch.request_completed'), 'todo.cancelled', 'batch.request_cancelled')
                WHERE "Events" && ARRAY['todo.created', 'todo.completed', 'todo.cancelled'];
                """);

            migrationBuilder.DropTable(
                name: "registration_todos");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "registration_todos",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    EntraUserId = table.Column<string>(type: "text", nullable: false),
                    UserPrincipalName = table.Column<string>(type: "text", nullable: false),
                    UserDisplayName = table.Column<string>(type: "text", nullable: true),
                    Department = table.Column<string>(type: "text", nullable: true),
                    TicketId = table.Column<string>(type: "text", nullable: true),
                    TicketUrl = table.Column<string>(type: "text", nullable: true),
                    Note = table.Column<string>(type: "text", nullable: true),
                    ProfileId = table.Column<Guid>(type: "uuid", nullable: true),
                    DueDate = table.Column<DateOnly>(type: "date", nullable: true),
                    Source = table.Column<string>(type: "text", nullable: false),
                    ApiKeyId = table.Column<Guid>(type: "uuid", nullable: true),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedByName = table.Column<string>(type: "text", nullable: true),
                    CompletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CompletedByName = table.Column<string>(type: "text", nullable: true),
                    KeyId = table.Column<Guid>(type: "uuid", nullable: true),
                    CancelReason = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_registration_todos", x => x.Id);
                    table.ForeignKey(
                        name: "FK_registration_todos_tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_registration_todos_TenantId_EntraUserId",
                table: "registration_todos",
                columns: new[] { "TenantId", "EntraUserId" });

            migrationBuilder.CreateIndex(
                name: "IX_registration_todos_TenantId_Status",
                table: "registration_todos",
                columns: new[] { "TenantId", "Status" });

            migrationBuilder.Sql("""
                UPDATE api_keys SET "Scopes" = array_replace(array_replace("Scopes", 'batches.read', 'todos.read'), 'batches.write', 'todos.write');
                UPDATE webhooks SET "Events" = array_replace(array_replace(array_replace("Events",
                    'batch.request_created', 'todo.created'), 'batch.request_completed', 'todo.completed'), 'batch.request_cancelled', 'todo.cancelled');
                """);

            migrationBuilder.RenameColumn(
                name: "BatchId",
                table: "reminder_states",
                newName: "TodoId");

            migrationBuilder.DropColumn(name: "IsRequest", table: "registration_batches");
            migrationBuilder.DropColumn(name: "TicketId", table: "registration_batches");
            migrationBuilder.DropColumn(name: "TicketUrl", table: "registration_batches");
            migrationBuilder.DropColumn(name: "Note", table: "registration_batches");
            migrationBuilder.DropColumn(name: "DueDate", table: "registration_batches");
            migrationBuilder.DropColumn(name: "ApiKeyId", table: "registration_batches");
        }
    }
}
