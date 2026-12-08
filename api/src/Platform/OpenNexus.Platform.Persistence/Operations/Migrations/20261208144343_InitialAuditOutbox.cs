using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenNexus.Platform.Persistence.Operations.Migrations
{
    /// <inheritdoc />
    public partial class InitialAuditOutbox : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "audit");

            migrationBuilder.EnsureSchema(
                name: "messaging");

            migrationBuilder.CreateTable(
                name: "entries",
                schema: "audit",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: true),
                    EntityType = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    EntityId = table.Column<Guid>(type: "uuid", nullable: false),
                    Operation = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    OccurredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ActorIssuer = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    ActorSubject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    CorrelationId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ChangedProperties = table.Column<string[]>(type: "text[]", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_entries", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "outbox",
                schema: "messaging",
                columns: table => new
                {
                    EventId = table.Column<Guid>(type: "uuid", nullable: false),
                    State = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    AvailableAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    QueuedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastError = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_outbox", x => x.EventId);
                    table.ForeignKey(
                        name: "FK_outbox_entries_EventId",
                        column: x => x.EventId,
                        principalSchema: "audit",
                        principalTable: "entries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "receipts",
                schema: "messaging",
                columns: table => new
                {
                    EventId = table.Column<Guid>(type: "uuid", nullable: false),
                    ReceivedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_receipts", x => x.EventId);
                    table.ForeignKey(
                        name: "FK_receipts_outbox_EventId",
                        column: x => x.EventId,
                        principalSchema: "messaging",
                        principalTable: "outbox",
                        principalColumn: "EventId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_entries_ActorIssuer_ActorSubject_OccurredAt",
                schema: "audit",
                table: "entries",
                columns: new[] { "ActorIssuer", "ActorSubject", "OccurredAt" },
                filter: "\"TenantId\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_entries_TenantId_EntityType_EntityId_OccurredAt",
                schema: "audit",
                table: "entries",
                columns: new[] { "TenantId", "EntityType", "EntityId", "OccurredAt" });

            migrationBuilder.CreateIndex(
                name: "IX_entries_TenantId_OccurredAt_Id",
                schema: "audit",
                table: "entries",
                columns: new[] { "TenantId", "OccurredAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_outbox_State_AvailableAt_EventId",
                schema: "messaging",
                table: "outbox",
                columns: new[] { "State", "AvailableAt", "EventId" });
            migrationBuilder.Sql("""
                CREATE FUNCTION audit.reject_evidence_mutation() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    RAISE EXCEPTION 'Audit entries are append-only' USING ERRCODE = '55000';
                END;
                $$;
                CREATE TRIGGER entries_append_only BEFORE UPDATE OR DELETE ON audit.entries
                FOR EACH ROW EXECUTE FUNCTION audit.reject_evidence_mutation();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "receipts",
                schema: "messaging");

            migrationBuilder.DropTable(
                name: "outbox",
                schema: "messaging");

            migrationBuilder.DropTable(
                name: "entries",
                schema: "audit");
            migrationBuilder.Sql("DROP FUNCTION audit.reject_evidence_mutation();");
        }
    }
}
